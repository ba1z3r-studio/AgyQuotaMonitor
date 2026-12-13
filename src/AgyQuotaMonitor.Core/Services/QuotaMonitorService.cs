using AgyQuotaMonitor.Core.Models;
using AgyQuotaMonitor.Core.Parsing;

namespace AgyQuotaMonitor.Core.Services;

public sealed class QuotaMonitorService : IDisposable
{
    private readonly IAgyCliRunner _cliRunner;
    private readonly SettingsStore _settingsStore;
    private readonly Func<DateTimeOffset> _clock;
    private readonly SemaphoreSlim _refreshLock = new(1, 1);
    private readonly HashSet<string> _notifiedAlertKeys = new(StringComparer.Ordinal);
    private readonly object _timerLock = new();

    private CancellationTokenSource? _loopCts;
    private Task? _loopTask;
    private bool _disposed;

    public QuotaMonitorService(
        IAgyCliRunner cliRunner,
        SettingsStore settingsStore,
        Func<DateTimeOffset>? clock = null)
    {
        _cliRunner = cliRunner;
        _settingsStore = settingsStore;
        _clock = clock ?? (() => DateTimeOffset.UtcNow);
        Settings = _settingsStore.LoadSettings();
        CurrentSnapshot = _settingsStore.LoadCachedSnapshot();
    }

    public event EventHandler? StateChanged;
    public event Action<QuotaGroup, QuotaBucket>? LowQuotaAlertTriggered;

    public AppSettings Settings { get; private set; }
    public QuotaSnapshot? CurrentSnapshot { get; private set; }
    public string? LastError { get; private set; }
    public bool IsRefreshing { get; private set; }

    public void Start()
    {
        ThrowIfDisposed();
        RestartTimerLoop();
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
            RestartTimerLoop();
        }

        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    public async Task RefreshNowAsync(CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();

        await _refreshLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            IsRefreshing = true;
            StateChanged?.Invoke(this, EventArgs.Empty);

            var cliResult = await _cliRunner.FetchUsageJsonAsync(Settings.CustomAgyPath, cancellationToken).ConfigureAwait(false);
            if (!cliResult.IsSuccess)
            {
                LastError = cliResult.ErrorMessage ?? "Failed to run agy usage.";
                return;
            }

            var parseResult = AgyUsageParser.Parse(cliResult.StandardOutput, _clock());
            if (!parseResult.IsSuccess || parseResult.Snapshot is null)
            {
                LastError = parseResult.ErrorMessage ?? "Unable to parse quota output.";
                return;
            }

            CurrentSnapshot = parseResult.Snapshot;
            LastError = null;
            _settingsStore.SaveCachedSnapshot(CurrentSnapshot);
            EvaluateLowQuotaAlerts(CurrentSnapshot);
        }
        finally
        {
            IsRefreshing = false;
            StateChanged?.Invoke(this, EventArgs.Empty);
            _refreshLock.Release();
        }
    }

    private void EvaluateLowQuotaAlerts(QuotaSnapshot snapshot)
    {
        var threshold = Settings.LowQuotaAlertPercent;
        if (threshold <= 0)
        {
            return;
        }

        foreach (var group in snapshot.Groups)
        {
            foreach (var bucket in group.Buckets)
            {
                var key = $"{bucket.Id}|{bucket.ResetTimeUtc?.ToUnixTimeSeconds() ?? 0}";
                if (bucket.RemainingPercent <= threshold)
                {
                    if (_notifiedAlertKeys.Add(key))
                    {
                        LowQuotaAlertTriggered?.Invoke(group, bucket);
                    }
                }
                else
                {
                    _notifiedAlertKeys.Remove(key);
                }
            }
        }
    }

    private void RestartTimerLoop()
    {
        lock (_timerLock)
        {
            _loopCts?.Cancel();
            _loopCts?.Dispose();
            _loopCts = null;

            if (_disposed || Settings.PollIntervalMinutes <= 0)
            {
                return;
            }

            var cts = new CancellationTokenSource();
            _loopCts = cts;
            var interval = TimeSpan.FromMinutes(Settings.PollIntervalMinutes);
            _loopTask = Task.Run(() => RunPollingLoopAsync(interval, cts.Token), cts.Token);
        }
    }

    private async Task RunPollingLoopAsync(TimeSpan interval, CancellationToken ct)
    {
        using var timer = new PeriodicTimer(interval);
        try
        {
            while (await timer.WaitForNextTickAsync(ct).ConfigureAwait(false))
            {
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
        }
        _refreshLock.Dispose();
    }
}
