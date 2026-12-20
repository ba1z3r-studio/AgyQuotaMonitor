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

public partial class App : Application
{
    private const string MutexName = @"Local\AgyQuotaMonitor_SingleInstance";
    private const string ShowEventName = @"Local\AgyQuotaMonitor_ShowFlyout";

    private Mutex? _singleInstanceMutex;
    private EventWaitHandle? _showFlyoutEvent;
    private CancellationTokenSource? _ipcCts;
    private CancellationTokenSource? _updateCheckCts;

    private ThemeManager? _themeManager;
    private QuotaMonitorService? _monitorService;
    private AgyActivityWatcher? _activityWatcher;
    private FlyoutViewModel? _flyoutViewModel;
    private QuotaFlyoutWindow? _flyoutWindow;
    private TaskbarWidgetViewModel? _taskbarWidgetViewModel;
    private TaskbarWidgetWindow? _taskbarWidgetWindow;

    private Forms.NotifyIcon? _notifyIcon;
    private Drawing.Icon? _activeTrayIcon;
    private Forms.ToolStripMenuItem? _taskbarPillMenuItem;
    private Forms.ToolStripMenuItem? _startupMenuItem;
    private Forms.ToolStripMenuItem? _autoRefreshMenu;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        DispatcherUnhandledException += (_, args) => { args.Handled = true; };
        TaskScheduler.UnobservedTaskException += (_, args) => args.SetObserved();

        var isIsolated = e.Args.Any(a => string.Equals(a, "--isolated", StringComparison.OrdinalIgnoreCase));
        var showOnLaunch = e.Args.Any(a => string.Equals(a, "--show", StringComparison.OrdinalIgnoreCase));
        var isPinned = e.Args.Any(a => string.Equals(a, "--pinned", StringComparison.OrdinalIgnoreCase));
        var sessionTheme = ParseThemeArg(e.Args);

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
        _monitorService = new QuotaMonitorService(
            new AgyCliRunner(),
            settingsStore,
            isOnBattery: () => Forms.SystemInformation.PowerStatus.PowerLineStatus == Forms.PowerLineStatus.Offline,
            appVersion: "1.3.0");

        if (!isIsolated)
        {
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

            _activityWatcher = new AgyActivityWatcher();
            _activityWatcher.ActivityDetected += (_, _) => _ = _monitorService?.RefreshNowAsync();
            SyncActivityWatcher();

            SystemEvents.PowerModeChanged += OnPowerModeChanged;
        }

        _monitorService.StateChanged += (_, _) => Dispatcher.BeginInvoke(() =>
        {
            _flyoutViewModel?.SyncFromService();
            if (!isIsolated)
            {
                SyncTrayState();
                SyncActivityWatcher();
            }
        });

        _monitorService.LowQuotaAlertTriggered += (group, bucket) => Dispatcher.BeginInvoke(() =>
        {
            _notifyIcon?.ShowBalloonTip(
                5000,
                "Antigravity Quota Low",
                $"{group.Name} ({bucket.WindowLabel}) is at {bucket.RemainingPercent}% remaining.",
                Forms.ToolTipIcon.Warning);
        });

        _monitorService.CriticalQuotaAlertTriggered += (group, bucket) => Dispatcher.BeginInvoke(() =>
        {
            _notifyIcon?.ShowBalloonTip(
                6000,
                "Antigravity Quota Critical",
                $"{group.Name} ({bucket.WindowLabel}) dropped to {bucket.RemainingPercent}% remaining.",
                Forms.ToolTipIcon.Error);
        });

        _monitorService.QuotaResetAlertTriggered += (group, bucket) => Dispatcher.BeginInvoke(() =>
        {
            _notifyIcon?.ShowBalloonTip(
                4500,
                "Antigravity Quota Reset",
                $"{group.Name} ({bucket.WindowLabel}) has reset ({bucket.RemainingPercent}% available).",
                Forms.ToolTipIcon.Info);
        });

        _monitorService.Start();
        if (!isIsolated)
        {
            StartPassiveUpdateCheck();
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

    private void StartPassiveUpdateCheck()
    {
        if (_monitorService is null || !_monitorService.Settings.CheckForUpdates)
        {
            return;
        }

        _updateCheckCts = new CancellationTokenSource();
        var token = _updateCheckCts.Token;
        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(TimeSpan.FromSeconds(5), token).ConfigureAwait(false);
                var checker = new GitHubUpdateChecker();
                var update = await checker.CheckForUpdateAsync(new Version(1, 3, 0), token).ConfigureAwait(false);
                if (update is not null && !token.IsCancellationRequested)
                {
                    _ = Dispatcher.BeginInvoke(() => _flyoutViewModel?.SetAvailableUpdate(update));
                }
            }
            catch
            {
                // Passive check should never interrupt startup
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

        var newIcon = TrayIconRenderer.CreateQuotaIcon(
            _monitorService.CurrentSnapshot,
            _monitorService.IsRefreshing,
            !string.IsNullOrWhiteSpace(_monitorService.LastError),
            _monitorService.Settings.DisplayMode,
            _monitorService.Settings.TrayStyle);

        var previousIcon = _activeTrayIcon;
        _activeTrayIcon = newIcon;
        _notifyIcon.Icon = newIcon;
        previousIcon?.Dispose();

        _notifyIcon.Text = QuotaFormatter.FormatTrayTooltip(
            _monitorService.CurrentSnapshot,
            _monitorService.LastError,
            _monitorService.IsRefreshing,
            _monitorService.Settings.DisplayMode);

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
        _ = Task.Run(() =>
        {
            while (!token.IsCancellationRequested && _showFlyoutEvent is not null)
            {
                var signaled = _showFlyoutEvent.WaitOne(TimeSpan.FromMilliseconds(500));
                if (signaled && !token.IsCancellationRequested)
                {
                    Dispatcher.BeginInvoke(() => _flyoutWindow?.ShowFlyout());
                }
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

        _ipcCts?.Cancel();
        _ipcCts?.Dispose();

        _activityWatcher?.Dispose();
        _taskbarWidgetWindow?.ShutdownWidget();

        if (_notifyIcon is not null)
        {
            _notifyIcon.Visible = false;
            _notifyIcon.Dispose();
        }

        _activeTrayIcon?.Dispose();
        _monitorService?.Dispose();
        _themeManager?.Dispose();
        _showFlyoutEvent?.Dispose();
        _singleInstanceMutex?.Dispose();

        base.OnExit(e);
    }
}
