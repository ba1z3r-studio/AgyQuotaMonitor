using AgyQuotaMonitor.Core.Models;
using AgyQuotaMonitor.Core.Parsing;

namespace AgyQuotaMonitor.Core.Services;

public sealed class QuotaMonitorService : IDisposable
{
    private static readonly TimeSpan ResetBoundaryGrace = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan MaxResetScheduleHorizon = TimeSpan.FromHours(24);

    private readonly IAgyCliRunner _cliRunner;
    private readonly SettingsStore _settingsStore;
    private readonly StatusJsonExporter _statusExporter;
    private readonly Func<DateTimeOffset> _clock;
    private readonly Func<bool> _isOnBattery;
    private readonly string _appVersion;

    private readonly SemaphoreSlim _refreshLock = new(1, 1);
    private readonly HashSet<string> _notifiedLowAlertKeys = new(StringComparer.Ordinal);
    private readonly HashSet<string> _notifiedCriticalAlertKeys = new(StringComparer.Ordinal);
    private readonly HashSet<string> _previouslyLowBucketIds = new(StringComparer.OrdinalIgnoreCase);
    private readonly object _timerLock = new();

    private CancellationTokenSource? _loopCts;
    private Task? _loopTask;
    private Timer? _resetBoundaryTimer;
    private TimeSpan _adaptiveWait;
    private bool _disposed;

    public QuotaMonitorService(
        IAgyCliRunner cliRunner,
        SettingsStore settingsStore,
        Func<DateTimeOffset>? clock = null,
        QuotaHistoryStore? historyStore = null,
        StatusJsonExporter? statusExporter = null,
        Func<bool>? isOnBattery = null,
        string appVersion = "1.3.0")
    {
        _cliRunner = cliRunner;
        _settingsStore = settingsStore;
        _clock = clock ?? (() => DateTimeOffset.UtcNow);
        HistoryStore = historyStore ?? new QuotaHistoryStore();
        _statusExporter = statusExporter ?? new StatusJsonExporter();
        _isOnBattery = isOnBattery ?? (() => false);
        _appVersion = appVersion;

        Settings = _settingsStore.LoadSettings();
        CurrentSnapshot = _settingsStore.LoadCachedSnapshot();
        _adaptiveWait = _isOnBattery() ? AdaptiveCadencePolicy.BatteryDefaultInterval : AdaptiveCadencePolicy.DefaultInterval;
    }

    public event EventHandler? StateChanged;
    public event Action<QuotaGroup, QuotaBucket>? LowQuotaAlertTriggered;
    public event Action<QuotaGroup, QuotaBucket>? CriticalQuotaAlertTriggered;
    public event Action<QuotaGroup, QuotaBucket>? QuotaResetAlertTriggered;

    public QuotaHistoryStore HistoryStore { get; }
    public AppSettings Settings { get; private set; }
    public QuotaSnapshot? CurrentSnapshot { get; private set; }
    public string? LastError { get; private set; }
    public bool IsRefreshing { get; private set; }
    public TimeSpan? ActivePollDelay { get; private set; }

    public void Start()
    {
        ThrowIfDisposed();
        RestartTimerLoop();
        if (CurrentSnapshot is not null)
        {
            ScheduleResetBoundaryRefresh(CurrentSnapshot);
        }
        _ = RefreshNowAsync();
    }

    public void UpdateSettings(AppSettings updated)
    {
        ThrowIfDisposed();
        var normalized = updated.Normalize();
        var intervalChanged = normalized.PollIntervalMinutes != Settings.PollIntervalMinutes;
        Settings = normalized;
        _settingsStore.SaveSettings(normalized);

        if (intervalChanged)
        {
            _adaptiveWait = _isOnBattery() ? AdaptiveCadencePolicy.BatteryDefaultInterval : AdaptiveCadencePolicy.DefaultInterval;
            RestartTimerLoop();
        }

        if (Settings.ExportStatusJson && CurrentSnapshot is not null)
        {
            _statusExporter.Export(CurrentSnapshot, HistoryStore, _appVersion, !string.IsNullOrWhiteSpace(LastError), LastError, _clock());
        }

        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    public Task RefreshIfStaleAsync(TimeSpan maxAge, CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        if (IsRefreshing)
        {
            return Task.CompletedTask;
        }

        if (CurrentSnapshot is not null && (_clock() - CurrentSnapshot.CapturedAtUtc) <= maxAge)
        {
            return Task.CompletedTask;
        }

        return RefreshNowAsync(cancellationToken);
    }

    public async Task RefreshNowAsync(CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();

        await _refreshLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            IsRefreshing = true;
            StateChanged?.Invoke(this, EventArgs.Empty);

            var now = _clock();
            var cliResult = await _cliRunner.FetchUsageJsonAsync(Settings.CustomAgyPath, cancellationToken).ConfigureAwait(false);
            if (!cliResult.IsSuccess)
            {
                LastError = cliResult.ErrorMessage ?? "Failed to run agy usage.";
                if (Settings.ExportStatusJson)
                {
                    _statusExporter.Export(CurrentSnapshot, HistoryStore, _appVersion, CurrentSnapshot is not null, LastError, now);
                }
                return;
            }

            var parseResult = AgyUsageParser.Parse(cliResult.StandardOutput, now);
            if (!parseResult.IsSuccess || parseResult.Snapshot is null)
            {
                LastError = parseResult.ErrorMessage ?? "Unable to parse quota output.";
                if (Settings.ExportStatusJson)
                {
                    _statusExporter.Export(CurrentSnapshot, HistoryStore, _appVersion, CurrentSnapshot is not null, LastError, now);
                }
                return;
            }

            var previousSnapshot = CurrentSnapshot;
            CurrentSnapshot = parseResult.Snapshot;
            LastError = null;
            _settingsStore.SaveCachedSnapshot(CurrentSnapshot);
            HistoryStore.RecordSnapshot(CurrentSnapshot);

            if (Settings.PollIntervalMinutes == AppSettings.SmartPollInterval)
            {
                _adaptiveWait = AdaptiveCadencePolicy.ComputeNextDelay(
                    previousSnapshot,
                    CurrentSnapshot,
                    _adaptiveWait,
                    _isOnBattery());
                ActivePollDelay = _adaptiveWait;
            }

            EvaluateAlerts(CurrentSnapshot);
            ScheduleResetBoundaryRefresh(CurrentSnapshot);

            if (Settings.ExportStatusJson)
            {
                _statusExporter.Export(CurrentSnapshot, HistoryStore, _appVersion, isStale: false, error: null, now);
            }
        }
        finally
        {
            IsRefreshing = false;
            StateChanged?.Invoke(this, EventArgs.Empty);
            _refreshLock.Release();
        }
    }

    private void EvaluateAlerts(QuotaSnapshot snapshot)
    {
        var lowThreshold = Settings.LowQuotaAlertPercent;
        var criticalThreshold = Settings.CriticalQuotaAlertPercent;
        var trackLowThreshold = Math.Max(lowThreshold, 20);

        foreach (var group in snapshot.Groups)
        {
            foreach (var bucket in group.Buckets)
            {
                var windowKey = $"{bucket.Id}|{bucket.ResetTimeUtc?.ToUnixTimeSeconds() ?? 0}";

                if (criticalThreshold > 0 && bucket.RemainingPercent <= criticalThreshold)
                {
                    if (_notifiedCriticalAlertKeys.Add(windowKey))
                    {
                        CriticalQuotaAlertTriggered?.Invoke(group, bucket);
                    }
                }
                else
                {
                    _notifiedCriticalAlertKeys.Remove(windowKey);
                }

                if (lowThreshold > 0 && bucket.RemainingPercent <= lowThreshold)
                {
                    if (_notifiedLowAlertKeys.Add(windowKey))
                    {
                        LowQuotaAlertTriggered?.Invoke(group, bucket);
                    }
                }
                else
                {
                    _notifiedLowAlertKeys.Remove(windowKey);
                }

                if (bucket.RemainingPercent <= trackLowThreshold)
                {
                    _previouslyLowBucketIds.Add(bucket.Id);
                }
                else if (bucket.RemainingPercent >= 95 && _previouslyLowBucketIds.Remove(bucket.Id) && Settings.NotifyOnQuotaReset)
                {
                    QuotaResetAlertTriggered?.Invoke(group, bucket);
                }
            }
        }
    }

    private void ScheduleResetBoundaryRefresh(QuotaSnapshot snapshot)
    {
        lock (_timerLock)
        {
            if (_disposed)
            {
                return;
            }

            var now = _clock();
            DateTimeOffset? earliestReset = null;

            foreach (var group in snapshot.Groups)
            {
                foreach (var bucket in group.Buckets)
                {
                    if (bucket.RemainingPercent >= 100 || !bucket.ResetTimeUtc.HasValue)
                    {
                        continue;
                    }

                    var reset = bucket.ResetTimeUtc.Value;
                    if (reset > now && reset - now <= MaxResetScheduleHorizon)
                    {
                        if (!earliestReset.HasValue || reset < earliestReset.Value)
                        {
                            earliestReset = reset;
                        }
                    }
                }
            }

            if (!earliestReset.HasValue)
            {
                _resetBoundaryTimer?.Change(Timeout.Infinite, Timeout.Infinite);
                return;
            }

            var due = (earliestReset.Value - now) + ResetBoundaryGrace;
            if (due < TimeSpan.FromSeconds(5))
            {
                due = TimeSpan.FromSeconds(5);
            }

            _resetBoundaryTimer ??= new Timer(_ =>
            {
                if (!_disposed)
                {
                    _ = RefreshNowAsync();
                }
            }, null, Timeout.Infinite, Timeout.Infinite);

            _resetBoundaryTimer.Change(due, Timeout.InfiniteTimeSpan);
        }
    }

    private void RestartTimerLoop()
    {
        lock (_timerLock)
        {
            _loopCts?.Cancel();
            _loopCts?.Dispose();
            _loopCts = null;

            if (_disposed || Settings.PollIntervalMinutes == 0)
            {
                ActivePollDelay = null;
                return;
            }

            var cts = new CancellationTokenSource();
            _loopCts = cts;
            ActivePollDelay = Settings.PollIntervalMinutes == AppSettings.SmartPollInterval
                ? _adaptiveWait
                : TimeSpan.FromMinutes(Settings.PollIntervalMinutes);
            _loopTask = Task.Run(() => RunPollingLoopAsync(cts.Token), cts.Token);
        }
    }

    private async Task RunPollingLoopAsync(CancellationToken ct)
    {
        try
        {
            while (!ct.IsCancellationRequested)
            {
                var delay = Settings.PollIntervalMinutes == AppSettings.SmartPollInterval
                    ? _adaptiveWait
                    : TimeSpan.FromMinutes(Math.Max(1, Settings.PollIntervalMinutes));

                ActivePollDelay = delay;
                await Task.Delay(delay, ct).ConfigureAwait(false);
                await RefreshNowAsync(ct).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
            // Expected on settings change or shutdown
        }
    }

    private void ThrowIfDisposed()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        lock (_timerLock)
        {
            _loopCts?.Cancel();
            _loopCts?.Dispose();
            _loopCts = null;
            _resetBoundaryTimer?.Dispose();
            _resetBoundaryTimer = null;
        }
        _refreshLock.Dispose();
    }
}
