using System;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Threading;
using AgyQuotaMonitor.App.Interop;
using AgyQuotaMonitor.App.ViewModels;
using AgyQuotaMonitor.Core.Layout;
using AgyQuotaMonitor.Core.Models;
using Microsoft.Win32;

namespace AgyQuotaMonitor.App.Views;

internal partial class TaskbarWidgetWindow : Window
{
    private readonly TaskbarWidgetViewModel _viewModel;
    private readonly Action<Rect?> _onToggleFlyout;
    private readonly Action _onRefreshNow;
    private readonly Action<TaskbarWidgetPosition> _onSetPosition;
    private readonly Action _onHideWidget;
    private readonly Action _onExitApp;
    private readonly DispatcherTimer _placementTimer;

    private TaskbarWidgetPosition _position = TaskbarWidgetPosition.NearTray;
    private bool _isEnabledBySetting = true;
    private bool _isShuttingDown;
    private TaskbarPlacementResult? _lastAppliedPlacement;
    private bool _forceZOrderRefresh = true;
    private IntPtr _hwnd;
    private IntPtr _foregroundHook;
    private TaskbarInterop.WinEventDelegate? _foregroundDelegate;

    public TaskbarWidgetWindow(
        TaskbarWidgetViewModel viewModel,
        Action<Rect?> onToggleFlyout,
        Action onRefreshNow,
        Action<TaskbarWidgetPosition> onSetPosition,
        Action onHideWidget,
        Action onExitApp)
    {
        InitializeComponent();
        _viewModel = viewModel;
        _onToggleFlyout = onToggleFlyout;
        _onRefreshNow = onRefreshNow;
        _onSetPosition = onSetPosition;
        _onHideWidget = onHideWidget;
        _onExitApp = onExitApp;
        DataContext = _viewModel;

        _placementTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromMilliseconds(1500)
        };
        _placementTimer.Tick += (_, _) => UpdatePlacement();

        SourceInitialized += OnSourceInitialized;
        SizeChanged += (_, _) =>
        {
            if (!_isShuttingDown && _isEnabledBySetting)
            {
                UpdatePlacement();
            }
        };
    }

    public void ApplySettings(bool isEnabled, TaskbarWidgetPosition position)
    {
        _isEnabledBySetting = isEnabled;
        _position = position;
        _forceZOrderRefresh = true;

        if (_isShuttingDown)
        {
            return;
        }

        if (!isEnabled)
        {
            _placementTimer.Stop();
            _lastAppliedPlacement = null;
            if (IsVisible)
            {
                Hide();
            }
            return;
        }

        if (!IsVisible)
        {
            // Ensure HWND is created so SourceInitialized & UpdateLayout work
            Show();
        }

        UpdateLayout();
        if (!_placementTimer.IsEnabled)
        {
            _placementTimer.Start();
        }
        UpdatePlacement();
    }

    public void ShutdownWidget()
    {
        _isShuttingDown = true;
        _placementTimer.Stop();

        SystemEvents.DisplaySettingsChanged -= OnSystemLayoutChanged;
        SystemEvents.UserPreferenceChanged -= OnUserPreferenceChanged;

        if (_foregroundHook != IntPtr.Zero)
        {
            TaskbarInterop.UnhookWinEventSafe(_foregroundHook);
            _foregroundHook = IntPtr.Zero;
        }

        _foregroundDelegate = null;

        try
        {
            Close();
        }
        catch
        {
            // Ignore errors during application exit
        }
    }

    private void OnSourceInitialized(object? sender, EventArgs e)
    {
        _hwnd = new WindowInteropHelper(this).Handle;
        TaskbarInterop.ApplyToolWindowNoActivateStyle(_hwnd);

        _foregroundDelegate = (_, _, _, _, _, _, _) =>
        {
            if (!_isShuttingDown && _isEnabledBySetting)
            {
                _forceZOrderRefresh = true;
                _ = Dispatcher.BeginInvoke(UpdatePlacement);
            }
        };
        _foregroundHook = TaskbarInterop.HookForegroundChanges(_foregroundDelegate);

        SystemEvents.DisplaySettingsChanged += OnSystemLayoutChanged;
        SystemEvents.UserPreferenceChanged += OnUserPreferenceChanged;

        if (_isEnabledBySetting)
        {
            _placementTimer.Start();
            UpdatePlacement();
        }
    }

    private void OnSystemLayoutChanged(object? sender, EventArgs e)
    {
        if (!_isShuttingDown && _isEnabledBySetting)
        {
            _forceZOrderRefresh = true;
            _ = Dispatcher.BeginInvoke(UpdatePlacement);
        }
    }

    private void OnUserPreferenceChanged(object sender, UserPreferenceChangedEventArgs e)
    {
        if (!_isShuttingDown && _isEnabledBySetting)
        {
            _forceZOrderRefresh = true;
            _ = Dispatcher.BeginInvoke(UpdatePlacement);
        }
    }

    private void UpdatePlacement()
    {
        if (_isShuttingDown || !_isEnabledBySetting)
        {
            return;
        }

        var env = TaskbarInterop.CaptureLayout();
        if (!env.TaskbarAvailable)
        {
            if (IsVisible)
            {
                Hide();
            }
            return;
        }

        var widthDip = Math.Max(ActualWidth, 128.0);
        var heightDip = Math.Max(ActualHeight, 36.0);
        var widthPx = Math.Max(80, (int)Math.Ceiling(widthDip * env.DpiScale));
        var heightPx = Math.Max(24, (int)Math.Ceiling(heightDip * env.DpiScale));
        var gapPx = Math.Max(4, (int)Math.Round(8.0 * env.DpiScale));

        var placement = TaskbarWidgetPlacement.Compute(new TaskbarLayoutInput(
            env.TaskbarRect,
            env.TrayNotifyRect,
            env.MonitorRect,
            widthPx,
            heightPx,
            gapPx,
            _position,
            env.IsFullscreenAppActive));

        if (!placement.ShouldShow)
        {
            _lastAppliedPlacement = null;
            if (IsVisible)
            {
                Hide();
            }
            return;
        }

        var becameVisible = false;
        if (!IsVisible)
        {
            Show();
            becameVisible = true;
        }

        if (_hwnd == IntPtr.Zero)
        {
            _hwnd = new WindowInteropHelper(this).Handle;
            TaskbarInterop.ApplyToolWindowNoActivateStyle(_hwnd);
        }

        if (!becameVisible && !_forceZOrderRefresh && _lastAppliedPlacement == placement)
        {
            return;
        }

        TaskbarInterop.PositionTopmostNoActivate(
            _hwnd,
            placement.LeftPx,
            placement.TopPx,
            placement.WidthPx,
            placement.HeightPx);

        _lastAppliedPlacement = placement;
        _forceZOrderRefresh = false;
    }

    private void OnPillMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        var anchorRect = GetCurrentAnchorDipRect();
        _onToggleFlyout(anchorRect);
        e.Handled = true;
    }

    private Rect? GetCurrentAnchorDipRect()
    {
        if (!IsVisible || ActualWidth <= 0 || ActualHeight <= 0)
        {
            return null;
        }

        return new Rect(Left, Top, ActualWidth, ActualHeight);
    }

    private void OnShowQuotaClick(object sender, RoutedEventArgs e) => _onToggleFlyout(GetCurrentAnchorDipRect());
    private void OnRefreshNowClick(object sender, RoutedEventArgs e) => _onRefreshNow();
    private void OnDockNearTrayClick(object sender, RoutedEventArgs e) => _onSetPosition(TaskbarWidgetPosition.NearTray);
    private void OnDockLeftClick(object sender, RoutedEventArgs e) => _onSetPosition(TaskbarWidgetPosition.Left);
    private void OnHideWidgetClick(object sender, RoutedEventArgs e) => _onHideWidget();
    private void OnExitClick(object sender, RoutedEventArgs e) => _onExitApp();
}
