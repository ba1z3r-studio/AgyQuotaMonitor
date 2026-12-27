using System;
using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;
using AgyQuotaMonitor.App.Interop;
using AgyQuotaMonitor.App.Theme;
using AgyQuotaMonitor.App.ViewModels;

namespace AgyQuotaMonitor.App.Views;

internal partial class QuotaFlyoutWindow : Window
{
    private readonly FlyoutViewModel _viewModel;
    private readonly ThemeManager _themeManager;
    private readonly DispatcherTimer _countdownTimer;
    private readonly bool _autoHideOnDeactivate;
    private Rect? _anchorDipRect;

    public QuotaFlyoutWindow(FlyoutViewModel viewModel, ThemeManager themeManager, bool autoHideOnDeactivate = true)
    {
        InitializeComponent();
        _viewModel = viewModel;
        _themeManager = themeManager;
        _autoHideOnDeactivate = autoHideOnDeactivate;
        DataContext = _viewModel;

        _countdownTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromSeconds(30)
        };
        _countdownTimer.Tick += (_, _) => _viewModel.TickCountdowns();

        SourceInitialized += (_, _) =>
        {
            DwmWindowHelper.ApplyWindowChrome(this, _themeManager.IsDarkActive);
            PositionNearTaskbar();
        };

        SizeChanged += (_, _) =>
        {
            if (IsVisible)
            {
                PositionNearTaskbar();
            }
        };

        Deactivated += (_, _) =>
        {
            if (_autoHideOnDeactivate)
            {
                LastDeactivatedUtc = DateTimeOffset.UtcNow;
                HideFlyout();
            }
        };

        PreviewKeyDown += OnPreviewKeyDown;
        _themeManager.ThemeApplied += OnThemeApplied;
    }

    public bool AllowClose { get; set; }

    public DateTimeOffset LastDeactivatedUtc { get; private set; } = DateTimeOffset.MinValue;

    public void ShowFlyout(Rect? anchorDipRect = null)
    {
        _anchorDipRect = anchorDipRect;
        _viewModel.TickCountdowns();
        _viewModel.OnFlyoutOpened();
        if (!IsVisible)
        {
            Show();
        }

        UpdateLayout();
        PositionNearTaskbar();
        Activate();
        _countdownTimer.Start();
    }

    public void HideFlyout()
    {
        _countdownTimer.Stop();
        if (IsVisible)
        {
            Hide();
        }
    }

    private void PositionNearTaskbar()
    {
        var width = ActualWidth > 0 ? ActualWidth : Width;
        var height = ActualHeight > 0 ? ActualHeight : 320;
        const double margin = 12.0;

        var workArea = SystemParameters.WorkArea;
        var isTopTaskbar = false;

        var env = TaskbarInterop.CaptureLayout();
        if (env.TaskbarAvailable && !env.MonitorRect.IsEmpty)
        {
            var anchorDpi = env.DpiScale > 0 ? env.DpiScale : 1.0;
            var monRect = env.MonitorRect;
            var tbRect = env.TaskbarRect;
            var centerPt = _anchorDipRect.HasValue
                ? new System.Drawing.Point(
                    (int)Math.Round((_anchorDipRect.Value.Left + (_anchorDipRect.Value.Width / 2.0)) * anchorDpi),
                    (int)Math.Round((_anchorDipRect.Value.Top + (_anchorDipRect.Value.Height / 2.0)) * anchorDpi))
                : new System.Drawing.Point(
                    monRect.Left + (monRect.Width / 2),
                    monRect.Top + (monRect.Height / 2));

            var screen = System.Windows.Forms.Screen.FromPoint(centerPt);
            var wa = screen.WorkingArea;
            var targetDpi = TaskbarInterop.GetDpiScaleForPoint(
                wa.Left + (wa.Width / 2),
                wa.Top + (wa.Height / 2),
                anchorDpi);

            workArea = new Rect(
                wa.Left / targetDpi,
                wa.Top / targetDpi,
                wa.Width / targetDpi,
                wa.Height / targetDpi);

            isTopTaskbar = tbRect.Top <= monRect.Top + 4 && tbRect.Bottom < monRect.Top + (monRect.Height / 2);
        }

        var left = _anchorDipRect.HasValue
            ? _anchorDipRect.Value.Left + ((_anchorDipRect.Value.Width - width) / 2.0)
            : workArea.Right - width - margin;

        var top = isTopTaskbar
            ? workArea.Top + margin
            : workArea.Bottom - height - margin;

        var maxLeft = Math.Max(workArea.Left + margin, workArea.Right - width - margin);
        var maxTop = Math.Max(workArea.Top + margin, workArea.Bottom - height - margin);
        Left = Math.Clamp(left, workArea.Left + margin, maxLeft);
        Top = Math.Clamp(top, workArea.Top + margin, maxTop);
    }

    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            if (_viewModel.IsSettingsOpen)
            {
                _viewModel.IsSettingsOpen = false;
            }
            else
            {
                HideFlyout();
            }
            e.Handled = true;
            return;
        }

        if (e.Key == Key.F5 || (e.Key == Key.R && (Keyboard.Modifiers & ModifierKeys.Control) == ModifierKeys.Control))
        {
            if (_viewModel.RefreshNowCommand.CanExecute(null))
            {
                _viewModel.RefreshNowCommand.Execute(null);
            }
            e.Handled = true;
        }
    }

    private void OnThemeApplied(object? sender, bool isDark)
    {
        DwmWindowHelper.ApplyWindowChrome(this, isDark);
    }

    protected override void OnClosing(System.ComponentModel.CancelEventArgs e)
    {
        if (!AllowClose)
        {
            e.Cancel = true;
            HideFlyout();
            return;
        }

        base.OnClosing(e);
    }

    protected override void OnClosed(EventArgs e)
    {
        _countdownTimer.Stop();
        _themeManager.ThemeApplied -= OnThemeApplied;
        base.OnClosed(e);
    }
}
