using AgyQuotaMonitor.Core.Models;
using AgyQuotaMonitor.Core.Parsing;

namespace AgyQuotaMonitor.Core.Services;

public sealed class QuotaMonitorService : IDisposable
{
    private static readonly TimeSpan ResetBoundaryGrace = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan MaxResetScheduleHorizon = TimeSpan.FromHours(24);
    private static readonly TimeSpan DisposeWaitTimeout = TimeSpan.FromMilliseconds(250);
    private static readonly TimeSpan DefaultCliInstallWatchInterval = TimeSpan.FromSeconds(5);

    private readonly IAgyCliRunner _cliRunner;
    private readonly SettingsStore _settingsStore;
    private readonly StatusJsonExporter _statusExporter;
    private readonly INetworkConnectivityChecker? _connectivityChecker;
    private readonly EventHandler<bool>? _connectivityChangedHandler;
    private readonly Func<DateTimeOffset> _clock;
    private readonly Func<bool> _isOnBattery;
    private readonly Func<bool>? _isDesktopAppInstalled;
    private readonly Func<string?, bool>? _isCliInstalled;
    private readonly TimeSpan _cliInstallWatchInterval;
    private readonly Action<string, Exception>? _onError;
    private readonly string _appVersion;

    private readonly SemaphoreSlim _refreshLock = new(1, 1);
    private readonly CancellationTokenSource _disposeCts = new();
    private readonly object _stateLock = new();
    private readonly object _timerLock = new();
    private readonly Dictionary<string, DateTimeOffset?> _notifiedLowAlerts = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, DateTimeOffset?> _notifiedCriticalAlerts = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _previouslyLowBucketIds = new(StringComparer.OrdinalIgnoreCase);

    private AppSettings _settings;
    private QuotaSnapshot? _currentSnapshot;
    private string? _lastError;
    private QuotaErrorInfo? _lastErrorInfo;
    private int _consecutiveFailureCount;
    private bool _isRefreshing;
    private TimeSpan? _activePollDelay;
    private CancellationTokenSource? _loopCts;
    private Timer? _resetBoundaryTimer;
    private Timer? _cliInstallWatchTimer;
    private TimeSpan _adaptiveWait;
    private int _disposed;

    public QuotaMonitorService(
        IAgyCliRunner cliRunner,
        SettingsStore settingsStore,
        Func<DateTimeOffset>? clock = null,
        QuotaHistoryStore? historyStore = null,
        StatusJsonExporter? statusExporter = null,
        Func<bool>? isOnBattery = null,
        string? appVersion = null,
        Action<string, Exception>? onError = null,
        INetworkConnectivityChecker? connectivityChecker = null,
        Func<bool>? isDesktopAppInstalled = null,
        Func<string?, bool>? isCliInstalled = null,
        TimeSpan? cliInstallWatchInterval = null)
    {
        _cliRunner = cliRunner;
        _settingsStore = settingsStore;
        _connectivityChecker = connectivityChecker;
        _clock = clock ?? (() => DateTimeOffset.UtcNow);
        HistoryStore = historyStore ?? new QuotaHistoryStore();
        _statusExporter = statusExporter ?? new StatusJsonExporter();
        _isOnBattery = isOnBattery ?? (() => false);
        _isDesktopAppInstalled = isDesktopAppInstalled;
        _isCliInstalled = isCliInstalled;
        _cliInstallWatchInterval = cliInstallWatchInterval.HasValue && cliInstallWatchInterval.Value > TimeSpan.Zero
            ? cliInstallWatchInterval.Value
            : DefaultCliInstallWatchInterval;
        _onError = onError;
        _appVersion = string.IsNullOrWhiteSpace(appVersion)
            ? typeof(QuotaMonitorService).Assembly.GetName().Version?.ToString(3) ?? "0.0.0"
            : appVersion;

        _settings = _settingsStore.LoadSettings();
        _currentSnapshot = _settingsStore.LoadCachedSnapshot();
        _adaptiveWait = _isOnBattery() ? AdaptiveCadencePolicy.BatteryDefaultInterval : AdaptiveCadencePolicy.DefaultInterval;

        if (_connectivityChecker is not null)
        {
            _connectivityChangedHandler = OnConnectivityChanged;
            _connectivityChecker.ConnectivityChanged += _connectivityChangedHandler;
        }
    }

    public event EventHandler? StateChanged;
    public event Action<QuotaGroup, QuotaBucket>? LowQuotaAlertTriggered;
    public event Action<QuotaGroup, QuotaBucket>? CriticalQuotaAlertTriggered;
    public event Action<QuotaGroup, QuotaBucket>? QuotaResetAlertTriggered;

    public QuotaHistoryStore HistoryStore { get; }

    public AppSettings Settings
    {
        get { lock (_stateLock) return _settings; }
    }

    public QuotaSnapshot? CurrentSnapshot
    {
        get { lock (_stateLock) return _currentSnapshot; }
    }

    public string? LastError
    {
        get { lock (_stateLock) return _lastError; }
    }

    public QuotaErrorInfo? LastErrorInfo
    {
        get { lock (_stateLock) return _lastErrorInfo; }
    }

    public int ConsecutiveFailureCount
    {
        get { lock (_stateLock) return _consecutiveFailureCount; }
    }

    public bool IsOffline
    {
        get { lock (_stateLock) return _lastErrorInfo?.Kind == QuotaErrorKind.Offline; }
    }

    public bool IsRefreshing
    {
        get { lock (_stateLock) return _isRefreshing; }
    }

    public TimeSpan? ActivePollDelay
    {
        get { lock (_stateLock) return _activePollDelay; }
    }

    private bool IsDisposed => Volatile.Read(ref _disposed) != 0;

    public void Start()
    {
        ThrowIfDisposed();
        RestartTimerLoop();
        var cached = CurrentSnapshot;
        if (cached is not null)
        {
            ScheduleResetBoundaryRefresh(cached);
        }
        TriggerBackgroundRefresh();
    }

    public void UpdateSettings(AppSettings updated)
    {
        ThrowIfDisposed();
        var normalized = updated.Normalize();
        _settingsStore.SaveSettings(normalized);

        bool intervalChanged;
        QuotaSnapshot? snapshot;
        string? lastError;
        QuotaErrorInfo? lastErrorInfo;

        lock (_stateLock)
        {
            intervalChanged = normalized.PollIntervalMinutes != _settings.PollIntervalMinutes;
            _settings = normalized;
            if (intervalChanged)
            {
                _adaptiveWait = _isOnBattery() ? AdaptiveCadencePolicy.BatteryDefaultInterval : AdaptiveCadencePolicy.DefaultInterval;
            }
            snapshot = _currentSnapshot;
            lastError = _lastError;
            lastErrorInfo = _lastErrorInfo;
        }

        if (intervalChanged)
        {
            RestartTimerLoop();
        }

        if (normalized.ExportStatusJson && snapshot is not null)
        {
            _statusExporter.Export(snapshot, HistoryStore, _appVersion, !string.IsNullOrWhiteSpace(lastError), lastError, _clock(), lastErrorInfo);
        }

        RaiseStateChanged();
    }

    public Task RefreshIfStaleAsync(TimeSpan maxAge, CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        QuotaSnapshot? snapshot;
        bool refreshing;
        QuotaErrorInfo? lastErrorInfo;
        lock (_stateLock)
        {
            snapshot = _currentSnapshot;
            refreshing = _isRefreshing;
            lastErrorInfo = _lastErrorInfo;
        }

        if (refreshing)
        {
            return Task.CompletedTask;
        }

        var shouldRetryError = lastErrorInfo is not null && lastErrorInfo.Kind != QuotaErrorKind.RateLimited;
        if (snapshot is not null && !shouldRetryError && (_clock() - snapshot.CapturedAtUtc) <= maxAge)
        {
            return Task.CompletedTask;
        }

        return RefreshNowAsync(cancellationToken);
    }

    public async Task RefreshNowAsync(CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();

        CancellationTokenSource linkedCts;
        try
        {
            linkedCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _disposeCts.Token);
        }
        catch (ObjectDisposedException)
        {
            return;
        }

        using (linkedCts)
        {
            var token = linkedCts.Token;
            var lockTaken = false;
            try
            {
                await _refreshLock.WaitAsync(token).ConfigureAwait(false);
                lockTaken = true;
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (ObjectDisposedException)
            {
                return;
            }

            List<(QuotaGroup Group, QuotaBucket Bucket)> lowAlerts = [];
            List<(QuotaGroup Group, QuotaBucket Bucket)> criticalAlerts = [];
            List<(QuotaGroup Group, QuotaBucket Bucket)> resetAlerts = [];

            try
            {
                if (IsDisposed)
                {
                    return;
                }

                AppSettings settingsSnapshot;
                lock (_stateLock)
                {
                    _isRefreshing = true;
                    settingsSnapshot = _settings;
                }
                RaiseStateChanged();

                var now = _clock();
                if (_connectivityChecker is not null && !_connectivityChecker.IsNetworkAvailable())
                {
                    RecordFailure(QuotaErrorClassifier.CreateOffline(), now);
                    return;
                }

                var cliResult = await _cliRunner.FetchUsageJsonAsync(settingsSnapshot.CustomAgyPath, token).ConfigureAwait(false);
                if (IsDisposed || token.IsCancellationRequested)
                {
                    return;
                }

                if (!cliResult.IsSuccess)
                {
                    var isOnline = _connectivityChecker?.IsNetworkAvailable() ?? true;
                    var desktopAppDetected = _isDesktopAppInstalled?.Invoke() ?? false;
                    var errInfo = QuotaErrorClassifier.ClassifyCliFailure(cliResult, isOnline, desktopAppDetected);
                    RecordFailure(errInfo, now);
                    return;
                }

                var parseResult = AgyUsageParser.Parse(cliResult.StandardOutput, now);
                if (!parseResult.IsSuccess || parseResult.Snapshot is null)
                {
                    var isOnline = _connectivityChecker?.IsNetworkAvailable() ?? true;
                    var errInfo = QuotaErrorClassifier.ClassifyParseFailure(parseResult, cliResult, isOnline);
                    RecordFailure(errInfo, now);
                    return;
                }

                QuotaSnapshot newSnapshot = parseResult.Snapshot;
                AppSettings latestSettings;
                lock (_stateLock)
                {
                    var previousSnapshot = _currentSnapshot;
                    _currentSnapshot = newSnapshot;
                    _lastError = null;
                    _lastErrorInfo = null;
                    _consecutiveFailureCount = 0;
                    latestSettings = _settings;

                    if (latestSettings.PollIntervalMinutes == AppSettings.SmartPollInterval)
                    {
                        _adaptiveWait = AdaptiveCadencePolicy.ComputeNextDelay(
                            previousSnapshot,
                            newSnapshot,
                            _adaptiveWait,
                            _isOnBattery());
                        _activePollDelay = _adaptiveWait;
                    }

                    EvaluateAlertsLocked(newSnapshot, latestSettings, lowAlerts, criticalAlerts, resetAlerts);
                }

                StopCliInstallWatch();
                _settingsStore.SaveCachedSnapshot(newSnapshot);
                HistoryStore.RecordSnapshot(newSnapshot);
                ScheduleResetBoundaryRefresh(newSnapshot);

                if (latestSettings.ExportStatusJson)
                {
                    _statusExporter.Export(newSnapshot, HistoryStore, _appVersion, isStale: false, error: null, now, errorInfo: null);
                }
            }
            catch (OperationCanceledException)
            {
                // Expected during shutdown or caller cancellation
            }
            finally
            {
                lock (_stateLock)
                {
                    _isRefreshing = false;
                }

                if (lockTaken)
                {
                    try
                    {
                        _refreshLock.Release();
                    }
                    catch (ObjectDisposedException)
                    {
                        // Service was disposed concurrently
                    }
                }

                RaiseStateChanged();
            }

            if (!IsDisposed)
            {
                foreach (var (group, bucket) in criticalAlerts)
                {
                    RaiseAlertSafe(CriticalQuotaAlertTriggered, group, bucket);
                }
                foreach (var (group, bucket) in lowAlerts)
                {
                    RaiseAlertSafe(LowQuotaAlertTriggered, group, bucket);
                }
                foreach (var (group, bucket) in resetAlerts)
                {
                    RaiseAlertSafe(QuotaResetAlertTriggered, group, bucket);
                }
            }
        }
    }

    private void RecordFailure(QuotaErrorInfo errInfo, DateTimeOffset now)
    {
        QuotaSnapshot? cachedSnap;
        AppSettings curSettings;
        lock (_stateLock)
        {
            _lastErrorInfo = errInfo;
            _lastError = errInfo.Summary;
            _consecutiveFailureCount++;
            cachedSnap = _currentSnapshot;
            curSettings = _settings;

            if (curSettings.PollIntervalMinutes == AppSettings.SmartPollInterval)
            {
                _adaptiveWait = AdaptiveCadencePolicy.ComputeErrorBackoff(
                    errInfo.Kind,
                    _consecutiveFailureCount,
                    _isOnBattery());
                _activePollDelay = _adaptiveWait;
            }
        }

        if (errInfo.Kind == QuotaErrorKind.CliNotInstalled)
        {
            StartCliInstallWatch();
        }
        else
        {
            StopCliInstallWatch();
        }

        if (curSettings.ExportStatusJson)
        {
            _statusExporter.Export(cachedSnap, HistoryStore, _appVersion, cachedSnap is not null, errInfo.Summary, now, errInfo);
        }
    }

    private void StartCliInstallWatch()
    {
        if (_isCliInstalled is null)
        {
            return;
        }

        lock (_timerLock)
        {
            if (IsDisposed)
            {
                return;
            }

            _cliInstallWatchTimer ??= new Timer(_ => CheckForInstalledCli(), null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
            _cliInstallWatchTimer.Change(_cliInstallWatchInterval, _cliInstallWatchInterval);
        }
    }

    private void StopCliInstallWatch()
    {
        lock (_timerLock)
        {
            _cliInstallWatchTimer?.Change(Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
        }
    }

    private void CheckForInstalledCli()
    {
        if (IsDisposed || _isCliInstalled is null)
        {
            return;
        }

        var installed = false;
        try
        {
            installed = _isCliInstalled(Settings.CustomAgyPath);
        }
        catch
        {
            // Keep watching until next tick
        }

        if (!installed)
        {
            return;
        }

        StopCliInstallWatch();
        TriggerBackgroundRefresh();
    }

    private void OnConnectivityChanged(object? sender, bool isOnline)
    {
        if (IsDisposed)
        {
            return;
        }

        if (isOnline)
        {
            lock (_stateLock)
            {
                if (_lastErrorInfo?.Kind == QuotaErrorKind.Offline || _consecutiveFailureCount > 0)
                {
                    _consecutiveFailureCount = 0;
                    if (_settings.PollIntervalMinutes == AppSettings.SmartPollInterval)
                    {
                        _adaptiveWait = _isOnBattery()
                            ? AdaptiveCadencePolicy.BatteryDefaultInterval
                            : AdaptiveCadencePolicy.DefaultInterval;
                        _activePollDelay = _adaptiveWait;
                    }
                }
            }

            TriggerBackgroundRefresh();
            return;
        }

        QuotaErrorInfo offlineInfo;
        QuotaSnapshot? cachedSnap;
        AppSettings curSettings;
        lock (_stateLock)
        {
            if (_isRefreshing)
            {
                return;
            }

            offlineInfo = QuotaErrorClassifier.CreateOffline();
            _lastErrorInfo = offlineInfo;
            _lastError = offlineInfo.Summary;
            cachedSnap = _currentSnapshot;
            curSettings = _settings;

            if (curSettings.PollIntervalMinutes == AppSettings.SmartPollInterval)
            {
                _adaptiveWait = AdaptiveCadencePolicy.ComputeErrorBackoff(
                    QuotaErrorKind.Offline,
                    Math.Max(1, _consecutiveFailureCount),
                    _isOnBattery());
                _activePollDelay = _adaptiveWait;
            }
        }

        if (curSettings.ExportStatusJson)
        {
            _statusExporter.Export(cachedSnap, HistoryStore, _appVersion, cachedSnap is not null, offlineInfo.Summary, _clock(), offlineInfo);
        }

        RaiseStateChanged();
    }

    private void TriggerBackgroundRefresh()
    {
        if (IsDisposed)
        {
            return;
        }

        _ = Task.Run(async () =>
        {
            try
            {
                await RefreshNowAsync().ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                // Expected during shutdown
            }
            catch (ObjectDisposedException)
            {
                // Expected during shutdown
            }
        });
    }

    private void RaiseStateChanged()
    {
        if (IsDisposed)
        {
            return;
        }

        try
        {
            StateChanged?.Invoke(this, EventArgs.Empty);
        }
        catch (Exception ex)
        {
            _onError?.Invoke("QuotaMonitorService.StateChanged", ex);
        }
    }

    private void RaiseAlertSafe(Action<QuotaGroup, QuotaBucket>? handler, QuotaGroup group, QuotaBucket bucket)
    {
        if (handler is null || IsDisposed)
        {
            return;
        }

        try
        {
            handler(group, bucket);
        }
        catch (Exception ex)
        {
            _onError?.Invoke("QuotaMonitorService.Alert", ex);
        }
    }

    private void EvaluateAlertsLocked(
        QuotaSnapshot snapshot,
        AppSettings settings,
        List<(QuotaGroup Group, QuotaBucket Bucket)> lowAlerts,
        List<(QuotaGroup Group, QuotaBucket Bucket)> criticalAlerts,
        List<(QuotaGroup Group, QuotaBucket Bucket)> resetAlerts)
    {
        var lowThreshold = settings.LowQuotaAlertPercent;
        var criticalThreshold = settings.CriticalQuotaAlertPercent;
        var trackLowThreshold = Math.Max(lowThreshold, 20);
        var seenBucketIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var group in snapshot.Groups)
        {
            foreach (var bucket in group.Buckets)
            {
                seenBucketIds.Add(bucket.Id);

                if (criticalThreshold > 0 && bucket.RemainingPercent <= criticalThreshold)
                {
                    var alreadyNotified = _notifiedCriticalAlerts.TryGetValue(bucket.Id, out var prevReset) &&
                                          AdaptiveCadencePolicy.IsSameWindow(prevReset, bucket.ResetTimeUtc);
                    if (!alreadyNotified)
                    {
                        _notifiedCriticalAlerts[bucket.Id] = bucket.ResetTimeUtc;
                        criticalAlerts.Add((group, bucket));
                    }
                }
                else
                {
                    _notifiedCriticalAlerts.Remove(bucket.Id);
                }

                if (lowThreshold > 0 && bucket.RemainingPercent <= lowThreshold)
                {
                    var alreadyNotified = _notifiedLowAlerts.TryGetValue(bucket.Id, out var prevReset) &&
                                          AdaptiveCadencePolicy.IsSameWindow(prevReset, bucket.ResetTimeUtc);
                    if (!alreadyNotified)
                    {
                        _notifiedLowAlerts[bucket.Id] = bucket.ResetTimeUtc;
                        lowAlerts.Add((group, bucket));
                    }
                }
                else
                {
                    _notifiedLowAlerts.Remove(bucket.Id);
                }

                if (bucket.RemainingPercent <= trackLowThreshold)
                {
                    _previouslyLowBucketIds.Add(bucket.Id);
                }
                else if (bucket.RemainingPercent >= 95 && _previouslyLowBucketIds.Remove(bucket.Id) && settings.NotifyOnQuotaReset)
                {
                    resetAlerts.Add((group, bucket));
                }
            }
        }

        // Prune buckets no longer present in the snapshot to keep alert state bounded.
        foreach (var id in _notifiedCriticalAlerts.Keys.Where(k => !seenBucketIds.Contains(k)).ToList())
        {
            _notifiedCriticalAlerts.Remove(id);
        }
        foreach (var id in _notifiedLowAlerts.Keys.Where(k => !seenBucketIds.Contains(k)).ToList())
        {
            _notifiedLowAlerts.Remove(id);
        }
        _previouslyLowBucketIds.RemoveWhere(id => !seenBucketIds.Contains(id));
    }

    private void ScheduleResetBoundaryRefresh(QuotaSnapshot snapshot)
    {
        lock (_timerLock)
        {
            if (IsDisposed)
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

            _resetBoundaryTimer ??= new Timer(_ => TriggerBackgroundRefresh(), null, Timeout.Infinite, Timeout.Infinite);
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

            int pollMinutes;
            TimeSpan adaptiveWait;
            lock (_stateLock)
            {
                pollMinutes = _settings.PollIntervalMinutes;
                adaptiveWait = _adaptiveWait;
            }

            if (IsDisposed || pollMinutes == 0)
            {
                lock (_stateLock)
                {
                    _activePollDelay = null;
                }
                return;
            }

            var cts = new CancellationTokenSource();
            _loopCts = cts;
            lock (_stateLock)
            {
                _activePollDelay = pollMinutes == AppSettings.SmartPollInterval
                    ? adaptiveWait
                    : TimeSpan.FromMinutes(pollMinutes);
            }
            _ = Task.Run(() => RunPollingLoopAsync(cts.Token), cts.Token);
        }
    }

    private async Task RunPollingLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested && !IsDisposed)
        {
            try
            {
                TimeSpan delay;
                lock (_stateLock)
                {
                    delay = _settings.PollIntervalMinutes == AppSettings.SmartPollInterval
                        ? _adaptiveWait
                        : TimeSpan.FromMinutes(Math.Max(1, _settings.PollIntervalMinutes));
                    _activePollDelay = delay;
                }

                await Task.Delay(delay, ct).ConfigureAwait(false);
                if (IsDisposed || ct.IsCancellationRequested)
                {
                    break;
                }

                await RefreshNowAsync(ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                // Expected on settings change or shutdown
                break;
            }
            catch (ObjectDisposedException)
            {
                // Expected during shutdown
                break;
            }
            catch (Exception ex)
            {
                _onError?.Invoke("QuotaMonitorService.PollingLoop", ex);
                try
                {
                    await Task.Delay(TimeSpan.FromSeconds(30), ct).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
            }
        }
    }

    private void ThrowIfDisposed()
    {
        ObjectDisposedException.ThrowIf(IsDisposed, this);
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        if (_connectivityChecker is not null && _connectivityChangedHandler is not null)
        {
            _connectivityChecker.ConnectivityChanged -= _connectivityChangedHandler;
        }

        try
        {
            _disposeCts.Cancel();
        }
        catch (ObjectDisposedException)
        {
            // Already disposed
        }

        lock (_timerLock)
        {
            _loopCts?.Cancel();
            _loopCts?.Dispose();
            _loopCts = null;
            _resetBoundaryTimer?.Dispose();
            _resetBoundaryTimer = null;
            _cliInstallWatchTimer?.Dispose();
            _cliInstallWatchTimer = null;
        }

        var acquired = false;
        try
        {
            acquired = _refreshLock.Wait(DisposeWaitTimeout);
        }
        catch (ObjectDisposedException)
        {
            // Already disposed
        }

        _disposeCts.Dispose();
        if (acquired)
        {
            _refreshLock.Release();
            _refreshLock.Dispose();
        }
    }
}
