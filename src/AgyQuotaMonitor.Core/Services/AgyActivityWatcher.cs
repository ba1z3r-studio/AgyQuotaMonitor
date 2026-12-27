namespace AgyQuotaMonitor.Core.Services;

/// <summary>
/// Passively watches local Antigravity CLI activity directories for filesystem modification
/// timestamps so quota refreshes can run shortly after an agent turn completes.
/// Never reads file contents, credentials, or tokens.
/// </summary>
public sealed class AgyActivityWatcher : IDisposable
{
    private readonly string _watchDirectory;
    private readonly TimeSpan _debounceDelay;
    private readonly TimeSpan _minCooldown;
    private readonly Func<DateTimeOffset> _clock;
    private readonly object _lock = new();

    private FileSystemWatcher? _watcher;
    private Timer? _debounceTimer;
    private DateTimeOffset _lastTriggeredUtc = DateTimeOffset.MinValue;
    private volatile bool _isWatching;
    private bool _disposed;

    public AgyActivityWatcher(
        string? watchDirectory = null,
        TimeSpan? debounceDelay = null,
        TimeSpan? minCooldown = null,
        Func<DateTimeOffset>? clock = null)
    {
        _watchDirectory = string.IsNullOrWhiteSpace(watchDirectory)
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".gemini", "antigravity-cli")
            : watchDirectory;
        _debounceDelay = debounceDelay ?? TimeSpan.FromSeconds(8);
        _minCooldown = minCooldown ?? TimeSpan.FromSeconds(20);
        _clock = clock ?? (() => DateTimeOffset.UtcNow);
    }

    public event EventHandler? ActivityDetected;

    public bool IsWatching => _isWatching;

    public void Start()
    {
        lock (_lock)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_isWatching || !Directory.Exists(_watchDirectory))
            {
                return;
            }

            StartWatcherLocked();
        }
    }

    public void Stop()
    {
        lock (_lock)
        {
            _isWatching = false;
            _debounceTimer?.Dispose();
            _debounceTimer = null;
            DisposeWatcherLocked();
        }
    }

    private void StartWatcherLocked()
    {
        FileSystemWatcher? watcher = null;
        try
        {
            watcher = new FileSystemWatcher(_watchDirectory)
            {
                IncludeSubdirectories = true,
                InternalBufferSize = 65536,
                NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.Size | NotifyFilters.FileName,
                EnableRaisingEvents = false
            };

            watcher.Changed += OnFsEvent;
            watcher.Created += OnFsEvent;
            watcher.Renamed += OnFsEvent;
            watcher.Error += OnFsError;
            watcher.EnableRaisingEvents = true;

            _watcher = watcher;
            _isWatching = true;
        }
        catch
        {
            if (watcher is not null)
            {
                DetachAndDisposeWatcher(watcher);
            }
            _isWatching = false;
        }
    }

    private void DisposeWatcherLocked()
    {
        if (_watcher is not null)
        {
            var watcher = _watcher;
            _watcher = null;
            DetachAndDisposeWatcher(watcher);
        }
    }

    private void DetachAndDisposeWatcher(FileSystemWatcher watcher)
    {
        try
        {
            watcher.EnableRaisingEvents = false;
        }
        catch
        {
            // Ignore errors disabling raising events during teardown
        }

        watcher.Changed -= OnFsEvent;
        watcher.Created -= OnFsEvent;
        watcher.Renamed -= OnFsEvent;
        watcher.Error -= OnFsError;
        watcher.Dispose();
    }

    private void OnFsEvent(object sender, FileSystemEventArgs e)
    {
        NotifyActivityPath(e.FullPath);
    }

    internal void NotifyActivityPath(string? fullPath)
    {
        if (!IsRelevantActivityPath(fullPath))
        {
            return;
        }

        lock (_lock)
        {
            if (_disposed || !_isWatching)
            {
                return;
            }

            ArmDebounceLocked();
        }
    }

    private void OnFsError(object sender, ErrorEventArgs e)
    {
        HandleFsError(e.GetException());
    }

    internal void HandleFsError(Exception? exception)
    {
        var shouldRestart = exception is InternalBufferOverflowException or IOException;

        lock (_lock)
        {
            if (_disposed || !_isWatching)
            {
                return;
            }

            if (shouldRestart)
            {
                DisposeWatcherLocked();
                _isWatching = false;
                if (Directory.Exists(_watchDirectory))
                {
                    StartWatcherLocked();
                }
            }

            if (!_disposed && _isWatching)
            {
                ArmDebounceLocked();
            }
        }
    }

    private void ArmDebounceLocked()
    {
        _debounceTimer ??= new Timer(OnDebounceElapsed, null, Timeout.Infinite, Timeout.Infinite);
        _debounceTimer.Change(_debounceDelay, Timeout.InfiniteTimeSpan);
    }

    private void OnDebounceElapsed(object? state)
    {
        TriggerIfDue();
    }

    internal bool TriggerIfDue()
    {
        lock (_lock)
        {
            if (_disposed || !_isWatching)
            {
                return false;
            }

            var now = _clock();
            var elapsed = now - _lastTriggeredUtc;
            if (elapsed < _minCooldown)
            {
                var remaining = _minCooldown - elapsed;
                _debounceTimer?.Change(remaining + TimeSpan.FromMilliseconds(50), Timeout.InfiniteTimeSpan);
                return false;
            }

            _lastTriggeredUtc = now;
        }

        ActivityDetected?.Invoke(this, EventArgs.Empty);
        return true;
    }

    internal static bool IsRelevantActivityPath(string? fullPath)
    {
        if (string.IsNullOrWhiteSpace(fullPath))
        {
            return false;
        }

        var normalized = fullPath.Replace('/', '\\');
        var fileName = Path.GetFileName(normalized);

        if (string.Equals(fileName, "history.jsonl", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        return normalized.Contains(@"\conversations\", StringComparison.OrdinalIgnoreCase)
            || normalized.Contains(@"\brain\", StringComparison.OrdinalIgnoreCase);
    }

    public void Dispose()
    {
        lock (_lock)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            _isWatching = false;
            _debounceTimer?.Dispose();
            _debounceTimer = null;
            DisposeWatcherLocked();
        }
    }
}
