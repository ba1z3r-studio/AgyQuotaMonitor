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
    private readonly object _lock = new();

    private FileSystemWatcher? _watcher;
    private Timer? _debounceTimer;
    private DateTimeOffset _lastTriggeredUtc = DateTimeOffset.MinValue;
    private bool _disposed;

    public AgyActivityWatcher(
        string? watchDirectory = null,
        TimeSpan? debounceDelay = null,
        TimeSpan? minCooldown = null)
    {
        _watchDirectory = string.IsNullOrWhiteSpace(watchDirectory)
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".gemini", "antigravity-cli")
            : watchDirectory;
        _debounceDelay = debounceDelay ?? TimeSpan.FromSeconds(8);
        _minCooldown = minCooldown ?? TimeSpan.FromSeconds(20);
    }

    public event EventHandler? ActivityDetected;

    public bool IsWatching { get; private set; }

    public void Start()
    {
        lock (_lock)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (IsWatching || !Directory.Exists(_watchDirectory))
            {
                return;
            }

            try
            {
                var watcher = new FileSystemWatcher(_watchDirectory)
                {
                    IncludeSubdirectories = true,
                    NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.Size | NotifyFilters.FileName,
                    EnableRaisingEvents = true
                };

                watcher.Changed += OnFsEvent;
                watcher.Created += OnFsEvent;
                watcher.Renamed += OnFsEvent;

                _watcher = watcher;
                IsWatching = true;
            }
            catch
            {
                IsWatching = false;
            }
        }
    }

    public void Stop()
    {
        lock (_lock)
        {
            IsWatching = false;
            _debounceTimer?.Dispose();
            _debounceTimer = null;

            if (_watcher is not null)
            {
                _watcher.EnableRaisingEvents = false;
                _watcher.Changed -= OnFsEvent;
                _watcher.Created -= OnFsEvent;
                _watcher.Renamed -= OnFsEvent;
                _watcher.Dispose();
                _watcher = null;
            }
        }
    }

    private void OnFsEvent(object sender, FileSystemEventArgs e)
    {
        if (!IsRelevantActivityPath(e.FullPath))
        {
            return;
        }

        lock (_lock)
        {
            if (_disposed || !IsWatching)
            {
                return;
            }

            _debounceTimer ??= new Timer(OnDebounceElapsed, null, Timeout.Infinite, Timeout.Infinite);
            _debounceTimer.Change(_debounceDelay, Timeout.InfiniteTimeSpan);
        }
    }

    private void OnDebounceElapsed(object? state)
    {
        lock (_lock)
        {
            if (_disposed || !IsWatching)
            {
                return;
            }

            var now = DateTimeOffset.UtcNow;
            if (now - _lastTriggeredUtc < _minCooldown)
            {
                return;
            }

            _lastTriggeredUtc = now;
        }

        ActivityDetected?.Invoke(this, EventArgs.Empty);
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
        }

        Stop();
    }
}
