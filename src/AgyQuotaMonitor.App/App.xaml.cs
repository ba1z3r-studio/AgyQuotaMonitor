using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using AgyQuotaMonitor.App.Interop;
using AgyQuotaMonitor.App.Rendering;
using AgyQuotaMonitor.App.Theme;
using AgyQuotaMonitor.App.ViewModels;
using AgyQuotaMonitor.App.Views;
using AgyQuotaMonitor.Core.Formatting;
using AgyQuotaMonitor.Core.Models;
using AgyQuotaMonitor.Core.Services;
using Microsoft.Win32;
using Drawing = System.Drawing;
using Forms = System.Windows.Forms;

namespace AgyQuotaMonitor.App;

[System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1001:Types that own disposable fields should be disposable", Justification = "WPF Application releases owned resources in OnExit.")]
public partial class App : Application
{
    private const string MutexName = @"Local\AgyQuotaMonitor_SingleInstance";
    private const string ShowEventName = @"Local\AgyQuotaMonitor_ShowFlyout";

    private Mutex? _singleInstanceMutex;
    private EventWaitHandle? _showFlyoutEvent;
    private CancellationTokenSource? _ipcCts;
    private Task? _ipcTask;
    private CancellationTokenSource? _updateCheckCts;
    private bool _isIsolated;

    private ThemeManager? _themeManager;
    private SystemNetworkConnectivityChecker? _connectivityChecker;
    private QuotaMonitorService? _monitorService;
    private AgyActivityWatcher? _activityWatcher;
    private EventHandler? _stateChangedHandler;
    private Action<QuotaGroup, QuotaBucket>? _lowAlertHandler;
    private Action<QuotaGroup, QuotaBucket>? _criticalAlertHandler;
    private Action<QuotaGroup, QuotaBucket>? _resetAlertHandler;
    private EventHandler? _activityDetectedHandler;
    private FlyoutViewModel? _flyoutViewModel;
    private QuotaFlyoutWindow? _flyoutWindow;
    private TaskbarWidgetViewModel? _taskbarWidgetViewModel;
    private TaskbarWidgetWindow? _taskbarWidgetWindow;

    private Forms.NotifyIcon? _notifyIcon;
    private Forms.ContextMenuStrip? _trayContextMenu;
    private Drawing.Icon? _activeTrayIcon;
    private TrayIconRenderKey? _lastTrayIconKey;
    private Forms.ToolStripMenuItem? _taskbarPillMenuItem;
    private Forms.ToolStripMenuItem? _startupMenuItem;
    private Forms.ToolStripMenuItem? _autoRefreshMenu;

    private readonly record struct TrayIconRenderKey(
        int? DisplayPercent,
        QuotaHealthStatus? Health,
        bool IsLoading,
        bool HasError,
        QuotaErrorKind ErrorKind,
        bool HasSnapshot,
        UsageDisplayMode DisplayMode,
        TrayIconStyle Style);

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        DispatcherUnhandledException += (_, args) =>
        {
            DiagnosticLogger.LogException("DispatcherUnhandledException", args.Exception);
            args.Handled = true;
        };
        TaskScheduler.UnobservedTaskException += (_, args) =>
        {
            DiagnosticLogger.LogException("UnobservedTaskException", args.Exception);
            args.SetObserved();
        };

        SessionEnding += (_, _) => Shutdown(0);

        var isIsolated = e.Args.Any(a => string.Equals(a, "--isolated", StringComparison.OrdinalIgnoreCase));
        var showOnLaunch = e.Args.Any(a => string.Equals(a, "--show", StringComparison.OrdinalIgnoreCase));
        var isPinned = e.Args.Any(a => string.Equals(a, "--pinned", StringComparison.OrdinalIgnoreCase));
        var sessionTheme = ParseThemeArg(e.Args);
        _isIsolated = isIsolated;
        if (isIsolated && !showOnLaunch)
        {
            // Prevent headless unexitable preview process under OnExplicitShutdown.
            showOnLaunch = true;
        }

        if (!isIsolated)
        {
            _singleInstanceMutex = new Mutex(initiallyOwned: true, MutexName, out var createdNew);
            if (!createdNew)
            {
                TrySignalExistingInstance();
                Shutdown(0);
                return;
            }

            _showFlyoutEvent = new EventWaitHandle(initialState: false, EventResetMode.AutoReset, ShowEventName);
            StartShowEventListener();
        }

        string? settingsDir = null;
        if (isIsolated)
        {
            settingsDir = Path.Combine(Path.GetTempPath(), "AgyQuotaMonitor-Preview");
            Directory.CreateDirectory(settingsDir);
            DiagnosticLogger.ConfigureDirectory(settingsDir);
            var realCache = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "AgyQuotaMonitor",
                "cache.json");
            var previewCache = Path.Combine(settingsDir, "cache.json");
            if (File.Exists(realCache))
            {
                try
                {
                    File.Copy(realCache, previewCache, overwrite: true);
                }
                catch
                {
                    // Preview can proceed without cached snapshot
                }
            }
        }

        var settingsStore = new SettingsStore(settingsDir);
        _connectivityChecker = new SystemNetworkConnectivityChecker();
        _monitorService = new QuotaMonitorService(
            new AgyCliRunner(),
            settingsStore,
            isOnBattery: () => Forms.SystemInformation.PowerStatus.PowerLineStatus == Forms.PowerLineStatus.Offline,
            appVersion: AppVersionInfo.DisplayVersion,
            onError: (src, ex) => DiagnosticLogger.LogException(src, ex),
            connectivityChecker: _connectivityChecker,
            isDesktopAppInstalled: AgyCliRunner.IsAntigravityDesktopAppInstalled,
            isCliInstalled: customPath => AgyCliRunner.ResolveExecutablePath(customPath) is not null);

        if (!isIsolated)
        {
            StartupManager.RefreshPathIfMoved();
            var registryStartupEnabled = StartupManager.IsEnabled();
            if (_monitorService.Settings.LaunchAtStartup != registryStartupEnabled)
            {
                _monitorService.UpdateSettings(_monitorService.Settings with { LaunchAtStartup = registryStartupEnabled });
            }
        }

        _themeManager = new ThemeManager();
        _themeManager.ApplyTheme(sessionTheme ?? _monitorService.Settings.Theme);

        _flyoutViewModel = new FlyoutViewModel(
            _monitorService,
            _themeManager,
            () =>
            {
                if (isIsolated)
                {
                    Shutdown(0);
                }
                else
                {
                    _flyoutWindow?.HideFlyout();
                }
            },
            () => Shutdown(0),
            hasSessionThemeOverride: sessionTheme.HasValue);

        _flyoutWindow = new QuotaFlyoutWindow(_flyoutViewModel, _themeManager, autoHideOnDeactivate: !isPinned);

        if (!isIsolated)
        {
            _taskbarWidgetViewModel = new TaskbarWidgetViewModel();
            _taskbarWidgetWindow = new TaskbarWidgetWindow(
                _taskbarWidgetViewModel,
                anchorRect => ToggleFlyout(anchorRect),
                anchorRect => _flyoutWindow?.ShowFlyout(anchorRect),
                () => _ = _monitorService?.RefreshNowAsync(),
                pos =>
                {
                    if (_monitorService is not null)
                    {
                        _monitorService.UpdateSettings(_monitorService.Settings with { TaskbarWidgetPosition = pos });
                    }
                },
                () =>
                {
                    if (_monitorService is not null)
                    {
                        _monitorService.UpdateSettings(_monitorService.Settings with { ShowTaskbarWidget = false });
                    }
                },
                () => Shutdown(0));

            InitializeTrayIcon();
            SyncTrayState();

            _themeManager.ThemeApplied += OnThemeApplied;

            _activityWatcher = new AgyActivityWatcher();
            _activityDetectedHandler = (_, _) => _ = _monitorService?.RefreshNowAsync();
            _activityWatcher.ActivityDetected += _activityDetectedHandler;
            SyncActivityWatcher();

            SystemEvents.PowerModeChanged += OnPowerModeChanged;
        }

        _stateChangedHandler = (_, _) => Dispatcher.BeginInvoke(() =>
        {
            _flyoutViewModel?.SyncFromService();
            if (!_isIsolated)
            {
                SyncTrayState();
                SyncActivityWatcher();
                SyncUpdateChecker();
            }
        });
        _monitorService.StateChanged += _stateChangedHandler;

        _lowAlertHandler = (group, bucket) => Dispatcher.BeginInvoke(() =>
        {
            _notifyIcon?.ShowBalloonTip(
                5000,
                "Antigravity Quota Low",
                $"{group.Name} ({bucket.WindowLabel}) is at {bucket.RemainingPercent}% remaining.",
                Forms.ToolTipIcon.Warning);
        });
        _monitorService.LowQuotaAlertTriggered += _lowAlertHandler;

        _criticalAlertHandler = (group, bucket) => Dispatcher.BeginInvoke(() =>
        {
            _notifyIcon?.ShowBalloonTip(
                6000,
                "Antigravity Quota Critical",
                $"{group.Name} ({bucket.WindowLabel}) dropped to {bucket.RemainingPercent}% remaining.",
                Forms.ToolTipIcon.Error);
        });
        _monitorService.CriticalQuotaAlertTriggered += _criticalAlertHandler;

        _resetAlertHandler = (group, bucket) => Dispatcher.BeginInvoke(() =>
        {
            _notifyIcon?.ShowBalloonTip(
                4500,
                "Antigravity Quota Reset",
                $"{group.Name} ({bucket.WindowLabel}) has reset ({bucket.RemainingPercent}% available).",
                Forms.ToolTipIcon.Info);
        });
        _monitorService.QuotaResetAlertTriggered += _resetAlertHandler;

        _monitorService.Start();
        if (!isIsolated)
        {
            SyncUpdateChecker();
        }

        if (showOnLaunch)
        {
            _flyoutWindow.ShowFlyout();
        }
    }

    private void SyncActivityWatcher()
    {
        if (_activityWatcher is null || _monitorService is null)
        {
            return;
        }

        if (_monitorService.Settings.WatchCliActivity)
        {
            _activityWatcher.Start();
        }
        else
        {
            _activityWatcher.Stop();
        }
    }

    private void OnPowerModeChanged(object sender, PowerModeChangedEventArgs e)
    {
        if (e.Mode == PowerModes.Resume)
        {
            _ = _monitorService?.RefreshNowAsync();
        }
    }

    private void OnThemeApplied(object? sender, bool isDark)
    {
        if (_trayContextMenu is null)
        {
            return;
        }

        Dispatcher.BeginInvoke(() =>
        {
            if (_trayContextMenu is not null)
            {
                TrayMenuRenderer.ApplyTheme(_trayContextMenu, isDark);
            }
        });
    }

    private void SyncUpdateChecker()
    {
        if (_monitorService is null)
        {
            return;
        }

        if (!_monitorService.Settings.CheckForUpdates)
        {
            _updateCheckCts?.Cancel();
            _updateCheckCts?.Dispose();
            _updateCheckCts = null;
            return;
        }

        if (_updateCheckCts is not null)
        {
            return;
        }

        _updateCheckCts = new CancellationTokenSource();
        var token = _updateCheckCts.Token;
        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(TimeSpan.FromSeconds(10), token).ConfigureAwait(false);
                var quickRetriesRemaining = 3;

                while (!token.IsCancellationRequested)
                {
                    if (_connectivityChecker is not null && !_connectivityChecker.IsNetworkAvailable())
                    {
                        await Task.Delay(TimeSpan.FromMinutes(2), token).ConfigureAwait(false);
                        continue;
                    }

                    var update = await GitHubUpdateChecker.CheckForUpdateAsync(AppVersionInfo.CurrentVersion, token).ConfigureAwait(false);
                    if (update is not null && !token.IsCancellationRequested)
                    {
                        _ = Dispatcher.BeginInvoke(() => _flyoutViewModel?.SetAvailableUpdate(update));
                        await Task.Delay(TimeSpan.FromHours(6), token).ConfigureAwait(false);
                        continue;
                    }

                    if (quickRetriesRemaining > 0)
                    {
                        quickRetriesRemaining--;
                        await Task.Delay(TimeSpan.FromMinutes(2), token).ConfigureAwait(false);
                    }
                    else
                    {
                        await Task.Delay(TimeSpan.FromHours(6), token).ConfigureAwait(false);
                    }
                }
            }
            catch (OperationCanceledException)
            {
                // Expected when disabled or shutting down
            }
            catch (Exception ex)
            {
                DiagnosticLogger.LogException("UpdateChecker", ex);
            }
        }, token);
    }

    private void InitializeTrayIcon()
    {
        var contextMenu = new Forms.ContextMenuStrip();

        var showItem = new Forms.ToolStripMenuItem("Show Quota");
        showItem.Click += (_, _) => _flyoutWindow?.ShowFlyout();

        var refreshItem = new Forms.ToolStripMenuItem("Refresh Now");
        refreshItem.Click += (_, _) => _ = _monitorService?.RefreshNowAsync();

        _autoRefreshMenu = new Forms.ToolStripMenuItem("Auto-Refresh");
        foreach (var minutes in AppSettings.ValidPollIntervals)
        {
            var label = minutes switch
            {
                AppSettings.SmartPollInterval => "Smart (Auto)",
                0 => "Manual",
                _ => $"{minutes} min"
            };
            var item = new Forms.ToolStripMenuItem(label) { Tag = minutes };
            item.Click += (_, _) =>
            {
                if (_monitorService is not null)
                {
                    _monitorService.UpdateSettings(_monitorService.Settings with { PollIntervalMinutes = minutes });
                }
            };
            _autoRefreshMenu.DropDownItems.Add(item);
        }

        _startupMenuItem = new Forms.ToolStripMenuItem("Start with Windows");
        _startupMenuItem.Click += (_, _) =>
        {
            if (_monitorService is not null)
            {
                var next = !_monitorService.Settings.LaunchAtStartup;
                var ok = StartupManager.SetEnabled(next);
                var actual = ok ? next : StartupManager.IsEnabled();
                _monitorService.UpdateSettings(_monitorService.Settings with { LaunchAtStartup = actual });
            }
        };

        _taskbarPillMenuItem = new Forms.ToolStripMenuItem("Show Taskbar Pill");
        _taskbarPillMenuItem.Click += (_, _) =>
        {
            if (_monitorService is not null)
            {
                var next = !_monitorService.Settings.ShowTaskbarWidget;
                _monitorService.UpdateSettings(_monitorService.Settings with { ShowTaskbarWidget = next });
            }
        };

        var exitItem = new Forms.ToolStripMenuItem("Exit");
        exitItem.Click += (_, _) => Shutdown(0);

        contextMenu.Items.Add(showItem);
        contextMenu.Items.Add(refreshItem);
        contextMenu.Items.Add(_taskbarPillMenuItem);
        contextMenu.Items.Add(_autoRefreshMenu);
        contextMenu.Items.Add(_startupMenuItem);
        contextMenu.Items.Add(new Forms.ToolStripSeparator());
        contextMenu.Items.Add(exitItem);

        _trayContextMenu = contextMenu;
        TrayMenuRenderer.ApplyTheme(_trayContextMenu, _themeManager?.IsDarkActive ?? true);

        _notifyIcon = new Forms.NotifyIcon
        {
            Visible = true,
            ContextMenuStrip = contextMenu,
            Text = "Antigravity Quota"
        };

        _notifyIcon.MouseClick += (_, args) =>
        {
            if (args.Button == Forms.MouseButtons.Left)
            {
                ToggleFlyout();
            }
        };
    }

    private void ToggleFlyout(Rect? anchorDipRect = null)
    {
        if (_flyoutWindow is null)
        {
            return;
        }

        if (_flyoutWindow.IsVisible)
        {
            _flyoutWindow.HideFlyout();
            return;
        }

        // Prevent immediate reopen when clicking the tray icon caused Deactivated milliseconds earlier
        if ((DateTimeOffset.UtcNow - _flyoutWindow.LastDeactivatedUtc).TotalMilliseconds < 250)
        {
            return;
        }

        _flyoutWindow.ShowFlyout(anchorDipRect);
    }

    private void SyncTrayState()
    {
        if (_notifyIcon is null || _monitorService is null)
        {
            return;
        }

        var snapshot = _monitorService.CurrentSnapshot;
        var errorInfo = _monitorService.LastErrorInfo;
        var errorKind = errorInfo?.Kind ?? QuotaErrorKind.None;
        var hasError = errorKind != QuotaErrorKind.None || !string.IsNullOrWhiteSpace(_monitorService.LastError);
        var isRefreshing = _monitorService.IsRefreshing;
        var displayMode = _monitorService.Settings.DisplayMode;
        var trayStyle = _monitorService.Settings.TrayStyle;
        var lowestBucket = snapshot?.GetLowestFiveHourBucket();
        var renderKey = new TrayIconRenderKey(
            lowestBucket is null
                ? null
                : (displayMode == UsageDisplayMode.Used ? lowestBucket.UsedPercent : lowestBucket.RemainingPercent),
            lowestBucket?.HealthStatus,
            isRefreshing,
            hasError,
            errorKind,
            snapshot is not null,
            displayMode,
            trayStyle);

        if (_lastTrayIconKey != renderKey)
        {
            var newIcon = TrayIconRenderer.CreateQuotaIcon(
                snapshot,
                isRefreshing,
                hasError,
                displayMode,
                trayStyle,
                errorKind);

            var previousIcon = _activeTrayIcon;
            _activeTrayIcon = newIcon;
            _notifyIcon.Icon = newIcon;
            previousIcon?.Dispose();
            _lastTrayIconKey = renderKey;
        }

        _notifyIcon.Text = QuotaFormatter.FormatTrayTooltip(
            _monitorService.CurrentSnapshot,
            _monitorService.LastError,
            _monitorService.IsRefreshing,
            _monitorService.Settings.DisplayMode,
            errorInfo);

        if (_startupMenuItem is not null)
        {
            _startupMenuItem.Checked = _monitorService.Settings.LaunchAtStartup;
        }

        if (_taskbarPillMenuItem is not null)
        {
            _taskbarPillMenuItem.Checked = _monitorService.Settings.ShowTaskbarWidget;
        }

        _taskbarWidgetViewModel?.SyncFromService(_monitorService);
        _taskbarWidgetWindow?.ApplySettings(
            _monitorService.Settings.ShowTaskbarWidget,
            _monitorService.Settings.TaskbarWidgetPosition);

        if (_autoRefreshMenu is not null)
        {
            foreach (Forms.ToolStripMenuItem item in _autoRefreshMenu.DropDownItems)
            {
                if (item.Tag is int m)
                {
                    item.Checked = m == _monitorService.Settings.PollIntervalMinutes;
                }
            }
        }
    }

    private void StartShowEventListener()
    {
        _ipcCts = new CancellationTokenSource();
        var token = _ipcCts.Token;
        var showEvent = _showFlyoutEvent;
        if (showEvent is null)
        {
            return;
        }

        _ipcTask = Task.Run(() =>
        {
            try
            {
                WaitHandle[] handles = [showEvent, token.WaitHandle];
                while (!token.IsCancellationRequested)
                {
                    var index = WaitHandle.WaitAny(handles);
                    if (index == 0 && !token.IsCancellationRequested)
                    {
                        Dispatcher.BeginInvoke(() => _flyoutWindow?.ShowFlyout());
                    }
                    else
                    {
                        break;
                    }
                }
            }
            catch (ObjectDisposedException)
            {
                // Expected during shutdown
            }
        }, token);
    }

    private static void TrySignalExistingInstance()
    {
        try
        {
            using var existingEvent = EventWaitHandle.OpenExisting(ShowEventName);
            existingEvent.Set();
        }
        catch
        {
            // Ignore if primary instance is shutting down
        }
    }

    private static ThemePreference? ParseThemeArg(string[] args)
    {
        foreach (var arg in args)
        {
            if (string.Equals(arg, "--theme=light", StringComparison.OrdinalIgnoreCase))
            {
                return ThemePreference.Light;
            }
            if (string.Equals(arg, "--theme=dark", StringComparison.OrdinalIgnoreCase))
            {
                return ThemePreference.Dark;
            }
        }

        return null;
    }

    protected override void OnExit(ExitEventArgs e)
    {
        SystemEvents.PowerModeChanged -= OnPowerModeChanged;

        _updateCheckCts?.Cancel();
        _updateCheckCts?.Dispose();
        _updateCheckCts = null;

        if (_ipcCts is not null)
        {
            _ipcCts.Cancel();
            try
            {
                _ipcTask?.Wait(TimeSpan.FromSeconds(1));
            }
            catch
            {
                // Best-effort wait during shutdown
            }
            _ipcCts.Dispose();
            _ipcCts = null;
        }
        _ipcTask = null;

        if (_activityWatcher is not null)
        {
            if (_activityDetectedHandler is not null)
            {
                _activityWatcher.ActivityDetected -= _activityDetectedHandler;
                _activityDetectedHandler = null;
            }
            _activityWatcher.Dispose();
            _activityWatcher = null;
        }

        if (_monitorService is not null)
        {
            if (_stateChangedHandler is not null)
            {
                _monitorService.StateChanged -= _stateChangedHandler;
                _stateChangedHandler = null;
            }
            if (_lowAlertHandler is not null)
            {
                _monitorService.LowQuotaAlertTriggered -= _lowAlertHandler;
                _lowAlertHandler = null;
            }
            if (_criticalAlertHandler is not null)
            {
                _monitorService.CriticalQuotaAlertTriggered -= _criticalAlertHandler;
                _criticalAlertHandler = null;
            }
            if (_resetAlertHandler is not null)
            {
                _monitorService.QuotaResetAlertTriggered -= _resetAlertHandler;
                _resetAlertHandler = null;
            }
            _monitorService.Dispose();
            _monitorService = null;
        }

        _connectivityChecker?.Dispose();
        _connectivityChecker = null;

        if (_flyoutWindow is not null)
        {
            _flyoutWindow.AllowClose = true;
            try
            {
                _flyoutWindow.Close();
            }
            catch
            {
                // Ignore if already closed
            }
            _flyoutWindow = null;
        }

        _taskbarWidgetWindow?.ShutdownWidget();
        _taskbarWidgetWindow = null;

        if (_notifyIcon is not null)
        {
            _notifyIcon.Visible = false;
            _notifyIcon.Dispose();
            _notifyIcon = null;
        }

        _trayContextMenu?.Dispose();
        _trayContextMenu = null;

        _activeTrayIcon?.Dispose();
        _activeTrayIcon = null;

        if (_themeManager is not null)
        {
            _themeManager.ThemeApplied -= OnThemeApplied;
            _themeManager.Dispose();
            _themeManager = null;
        }

        _showFlyoutEvent?.Dispose();
        _showFlyoutEvent = null;

        _singleInstanceMutex?.Dispose();
        _singleInstanceMutex = null;

        base.OnExit(e);
    }
}
