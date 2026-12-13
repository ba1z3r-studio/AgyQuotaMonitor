using System;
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

    private ThemeManager? _themeManager;
    private QuotaMonitorService? _monitorService;
    private FlyoutViewModel? _flyoutViewModel;
    private QuotaFlyoutWindow? _flyoutWindow;

    private Forms.NotifyIcon? _notifyIcon;
    private Drawing.Icon? _activeTrayIcon;
    private Forms.ToolStripMenuItem? _startupMenuItem;
    private Forms.ToolStripMenuItem? _autoRefreshMenu;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        _singleInstanceMutex = new Mutex(initiallyOwned: true, MutexName, out var createdNew);
        if (!createdNew)
        {
            TrySignalExistingInstance();
            Shutdown(0);
            return;
        }

        _showFlyoutEvent = new EventWaitHandle(initialState: false, EventResetMode.AutoReset, ShowEventName);
        StartShowEventListener();

        var showOnLaunch = e.Args.Any(a => string.Equals(a, "--show", StringComparison.OrdinalIgnoreCase));
        var isPinned = e.Args.Any(a => string.Equals(a, "--pinned", StringComparison.OrdinalIgnoreCase));
        var sessionTheme = ParseThemeArg(e.Args);

        var settingsStore = new SettingsStore();
        _monitorService = new QuotaMonitorService(new AgyCliRunner(), settingsStore);
        var registryStartupEnabled = StartupManager.IsEnabled();
        if (_monitorService.Settings.LaunchAtStartup != registryStartupEnabled)
        {
            _monitorService.UpdateSettings(_monitorService.Settings with { LaunchAtStartup = registryStartupEnabled });
        }
        _themeManager = new ThemeManager();
        _themeManager.ApplyTheme(sessionTheme ?? _monitorService.Settings.Theme);

        _flyoutViewModel = new FlyoutViewModel(
            _monitorService,
            _themeManager,
            () => _flyoutWindow?.HideFlyout(),
            () => Shutdown(0),
            hasSessionThemeOverride: sessionTheme.HasValue);

        _flyoutWindow = new QuotaFlyoutWindow(_flyoutViewModel, _themeManager, autoHideOnDeactivate: !isPinned);

        InitializeTrayIcon();
        SyncTrayState();

        _monitorService.StateChanged += (_, _) => Dispatcher.BeginInvoke(() =>
        {
            _flyoutViewModel?.SyncFromService();
            SyncTrayState();
        });

        _monitorService.LowQuotaAlertTriggered += (group, bucket) => Dispatcher.BeginInvoke(() =>
        {
            _notifyIcon?.ShowBalloonTip(
                5000,
                "Antigravity Quota Low",
                $"{group.Name} ({bucket.WindowLabel}) is at {bucket.RemainingPercent}% remaining.",
                Forms.ToolTipIcon.Warning);
        });

        _monitorService.Start();

        if (showOnLaunch)
        {
            _flyoutWindow.ShowFlyout();
        }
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
            var label = minutes == 0 ? "Manual" : $"{minutes} min";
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

        var exitItem = new Forms.ToolStripMenuItem("Exit");
        exitItem.Click += (_, _) => Shutdown(0);

        contextMenu.Items.Add(showItem);
        contextMenu.Items.Add(refreshItem);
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

    private void ToggleFlyout()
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

        _flyoutWindow.ShowFlyout();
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
            !string.IsNullOrWhiteSpace(_monitorService.LastError));

        var previousIcon = _activeTrayIcon;
        _activeTrayIcon = newIcon;
        _notifyIcon.Icon = newIcon;
        previousIcon?.Dispose();

        _notifyIcon.Text = QuotaFormatter.FormatTrayTooltip(
            _monitorService.CurrentSnapshot,
            _monitorService.LastError,
            _monitorService.IsRefreshing);

        if (_startupMenuItem is not null)
        {
            _startupMenuItem.Checked = _monitorService.Settings.LaunchAtStartup;
        }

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
        _ipcCts?.Cancel();
        _ipcCts?.Dispose();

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
