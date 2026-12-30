using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Windows;
using AgyQuotaMonitor.App.Interop;
using AgyQuotaMonitor.App.Theme;
using AgyQuotaMonitor.Core.Formatting;
using AgyQuotaMonitor.Core.Models;
using AgyQuotaMonitor.Core.Services;

namespace AgyQuotaMonitor.App.ViewModels;

internal sealed class FlyoutViewModel : INotifyPropertyChanged
{
    private readonly QuotaMonitorService _monitor;
    private readonly ThemeManager _themeManager;
    private readonly Action _hideFlyout;
    private readonly Action _exitApplication;
    private readonly bool _hasSessionThemeOverride;

    private bool _isSettingsOpen;
    private bool _hasData;
    private bool _isInitialLoading;
    private bool _isRefreshing;
    private bool _isEmpty;
    private bool _hasError;
    private bool _isStale;
    private QuotaErrorKind _errorKind = QuotaErrorKind.None;
    private QuotaErrorActionKind _errorAction = QuotaErrorActionKind.None;
    private string _errorTitle = string.Empty;
    private string _errorMessage = string.Empty;
    private string _errorGuidance = string.Empty;
    private string _errorTechnicalDetails = string.Empty;
    private bool _isWarningBanner;
    private string _updatedAgoText = "Checking...";
    private string _autoRefreshStatusText = "Auto: Smart";
    private DateTimeOffset? _lastCapturedAtUtc;
    private QuotaSnapshot? _lastRenderedSnapshot;
    private UsageDisplayMode _lastRenderedDisplayMode;
    private AppUpdateInfo? _availableUpdate;

    public FlyoutViewModel(
        QuotaMonitorService monitor,
        ThemeManager themeManager,
        Action hideFlyout,
        Action exitApplication,
        bool hasSessionThemeOverride)
    {
        _monitor = monitor;
        _themeManager = themeManager;
        _hideFlyout = hideFlyout;
        _exitApplication = exitApplication;
        _hasSessionThemeOverride = hasSessionThemeOverride;

        RefreshNowCommand = new RelayCommand(() => _ = _monitor.RefreshNowAsync(), () => !IsRefreshing);
        ToggleSettingsCommand = new RelayCommand(() => IsSettingsOpen = !IsSettingsOpen);
        CloseCommand = new RelayCommand(_hideFlyout);
        CopyErrorCommand = new RelayCommand(CopyErrorToClipboard, () => HasError);
        ErrorActionCommand = new RelayCommand(ExecuteErrorAction, () => HasErrorAction);
        SecondaryErrorActionCommand = new RelayCommand(ExecuteSecondaryErrorAction, () => HasSecondaryErrorAction);
        QuitCommand = new RelayCommand(_exitApplication);
        OpenUpdateUrlCommand = new RelayCommand(OpenUpdateUrl, () => HasAvailableUpdate);

        SetThemeCommand = new RelayCommand(param =>
        {
            if (param is string s && Enum.TryParse<ThemePreference>(s, out var pref))
            {
                SelectedTheme = pref;
            }
        });
        SetPollIntervalCommand = new RelayCommand(param =>
        {
            if (param is string s && int.TryParse(s, out var mins))
            {
                SelectedPollInterval = mins;
            }
        });
        SetAlertThresholdCommand = new RelayCommand(param =>
        {
            if (param is string s && int.TryParse(s, out var pct))
            {
                SelectedAlertThreshold = pct;
            }
        });
        SetCriticalThresholdCommand = new RelayCommand(param =>
        {
            if (param is string s && int.TryParse(s, out var pct))
            {
                SelectedCriticalThreshold = pct;
            }
        });
        SetDisplayModeCommand = new RelayCommand(param =>
        {
            if (param is string s && Enum.TryParse<UsageDisplayMode>(s, out var mode))
            {
                SelectedDisplayMode = mode;
            }
        });
        SetTrayStyleCommand = new RelayCommand(param =>
        {
            if (param is string s && Enum.TryParse<TrayIconStyle>(s, out var style))
            {
                SelectedTrayStyle = style;
            }
        });
        SetTaskbarWidgetPositionCommand = new RelayCommand(param =>
        {
            if (param is string s && Enum.TryParse<TaskbarWidgetPosition>(s, out var pos))
            {
                SelectedTaskbarWidgetPosition = pos;
            }
        });

        SyncFromService();
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public ObservableCollection<QuotaGroupViewModel> Groups { get; } = [];

    public RelayCommand RefreshNowCommand { get; }
    public RelayCommand ToggleSettingsCommand { get; }
    public RelayCommand CloseCommand { get; }
    public RelayCommand CopyErrorCommand { get; }
    public RelayCommand ErrorActionCommand { get; }
    public RelayCommand SecondaryErrorActionCommand { get; }
    public RelayCommand QuitCommand { get; }
    public RelayCommand OpenUpdateUrlCommand { get; }
    public RelayCommand SetThemeCommand { get; }
    public RelayCommand SetPollIntervalCommand { get; }
    public RelayCommand SetAlertThresholdCommand { get; }
    public RelayCommand SetCriticalThresholdCommand { get; }
    public RelayCommand SetDisplayModeCommand { get; }
    public RelayCommand SetTrayStyleCommand { get; }
    public RelayCommand SetTaskbarWidgetPositionCommand { get; }

    public static string HeaderSubtitle => "Active agy account";

    public bool HasData
    {
        get => _hasData;
        private set => SetField(ref _hasData, value);
    }

    public bool IsInitialLoading
    {
        get => _isInitialLoading;
        private set => SetField(ref _isInitialLoading, value);
    }

    public bool IsRefreshing
    {
        get => _isRefreshing;
        private set
        {
            if (SetField(ref _isRefreshing, value))
            {
                RefreshNowCommand.RaiseCanExecuteChanged();
            }
        }
    }

    public bool IsEmpty
    {
        get => _isEmpty;
        private set => SetField(ref _isEmpty, value);
    }

    public bool HasError
    {
        get => _hasError;
        private set
        {
            if (SetField(ref _hasError, value))
            {
                CopyErrorCommand.RaiseCanExecuteChanged();
            }
        }
    }

    public bool IsStale
    {
        get => _isStale;
        private set => SetField(ref _isStale, value);
    }

    public QuotaErrorKind ErrorKind
    {
        get => _errorKind;
        private set => SetField(ref _errorKind, value);
    }

    public string ErrorTitle
    {
        get => _errorTitle;
        private set => SetField(ref _errorTitle, value);
    }

    public string ErrorMessage
    {
        get => _errorMessage;
        private set => SetField(ref _errorMessage, value);
    }

    public string ErrorGuidance
    {
        get => _errorGuidance;
        private set
        {
            if (SetField(ref _errorGuidance, value))
            {
                OnPropertyChanged(nameof(HasErrorGuidance));
            }
        }
    }

    public bool HasErrorGuidance => !string.IsNullOrWhiteSpace(_errorGuidance);

    public string ErrorTechnicalDetails
    {
        get => _errorTechnicalDetails;
        private set => SetField(ref _errorTechnicalDetails, value);
    }

    public bool IsWarningBanner
    {
        get => _isWarningBanner;
        private set => SetField(ref _isWarningBanner, value);
    }

    public bool HasErrorAction => _errorAction != QuotaErrorActionKind.None;

    public string ErrorActionLabel => _errorAction switch
    {
        QuotaErrorActionKind.InstallCli => "Install CLI",
        QuotaErrorActionKind.SignInHelp => "Open 'agy login'",
        _ => string.Empty
    };

    public bool HasSecondaryErrorAction =>
        _errorAction is QuotaErrorActionKind.InstallCli or QuotaErrorActionKind.SignInHelp;

    public string SecondaryErrorActionLabel => _errorAction switch
    {
        QuotaErrorActionKind.InstallCli => "Copy Install Cmd",
        QuotaErrorActionKind.SignInHelp => "Copy 'agy login'",
        _ => string.Empty
    };

    public string UpdatedAgoText
    {
        get => _updatedAgoText;
        private set => SetField(ref _updatedAgoText, value);
    }

    public string AutoRefreshStatusText
    {
        get => _autoRefreshStatusText;
        private set => SetField(ref _autoRefreshStatusText, value);
    }

    public bool IsSettingsOpen
    {
        get => _isSettingsOpen;
        set => SetField(ref _isSettingsOpen, value);
    }

    public bool HasAvailableUpdate => _availableUpdate is not null;
    public string UpdateButtonLabel => _availableUpdate is null ? string.Empty : $"Update v{_availableUpdate.LatestVersion}";

    public int SelectedPollInterval
    {
        get => _monitor.Settings.PollIntervalMinutes;
        set
        {
            if (_monitor.Settings.PollIntervalMinutes != value)
            {
                _monitor.UpdateSettings(_monitor.Settings with { PollIntervalMinutes = value });
                NotifyPollIntervalChanged();
            }
        }
    }

    public bool IsPollSmart => SelectedPollInterval == AppSettings.SmartPollInterval;
    public bool IsPollManual => SelectedPollInterval == 0;
    public bool IsPoll1 => SelectedPollInterval == 1;
    public bool IsPoll5 => SelectedPollInterval == 5;
    public bool IsPoll10 => SelectedPollInterval == 10;
    public bool IsPoll15 => SelectedPollInterval == 15;
    public bool IsPoll30 => SelectedPollInterval == 30;

    public int SelectedAlertThreshold
    {
        get => _monitor.Settings.LowQuotaAlertPercent;
        set
        {
            if (_monitor.Settings.LowQuotaAlertPercent != value)
            {
                _monitor.UpdateSettings(_monitor.Settings with { LowQuotaAlertPercent = value });
                OnPropertyChanged();
                OnPropertyChanged(nameof(IsAlertOff));
                OnPropertyChanged(nameof(IsAlert20));
                OnPropertyChanged(nameof(IsAlert10));
            }
        }
    }

    public bool IsAlertOff => SelectedAlertThreshold == 0;
    public bool IsAlert20 => SelectedAlertThreshold == 20;
    public bool IsAlert10 => SelectedAlertThreshold == 10;

    public int SelectedCriticalThreshold
    {
        get => _monitor.Settings.CriticalQuotaAlertPercent;
        set
        {
            if (_monitor.Settings.CriticalQuotaAlertPercent != value)
            {
                _monitor.UpdateSettings(_monitor.Settings with { CriticalQuotaAlertPercent = value });
                OnPropertyChanged();
                OnPropertyChanged(nameof(IsCriticalOff));
                OnPropertyChanged(nameof(IsCritical10));
                OnPropertyChanged(nameof(IsCritical5));
            }
        }
    }

    public bool IsCriticalOff => SelectedCriticalThreshold == 0;
    public bool IsCritical10 => SelectedCriticalThreshold == 10;
    public bool IsCritical5 => SelectedCriticalThreshold == 5;

    public bool NotifyOnQuotaReset
    {
        get => _monitor.Settings.NotifyOnQuotaReset;
        set
        {
            if (_monitor.Settings.NotifyOnQuotaReset != value)
            {
                _monitor.UpdateSettings(_monitor.Settings with { NotifyOnQuotaReset = value });
                OnPropertyChanged();
            }
        }
    }

    public UsageDisplayMode SelectedDisplayMode
    {
        get => _monitor.Settings.DisplayMode;
        set
        {
            if (_monitor.Settings.DisplayMode != value)
            {
                _monitor.UpdateSettings(_monitor.Settings with { DisplayMode = value });
                OnPropertyChanged();
                OnPropertyChanged(nameof(IsDisplayRemaining));
                OnPropertyChanged(nameof(IsDisplayUsed));
            }
        }
    }

    public bool IsDisplayRemaining => SelectedDisplayMode == UsageDisplayMode.Remaining;
    public bool IsDisplayUsed => SelectedDisplayMode == UsageDisplayMode.Used;

    public TrayIconStyle SelectedTrayStyle
    {
        get => _monitor.Settings.TrayStyle;
        set
        {
            if (_monitor.Settings.TrayStyle != value)
            {
                _monitor.UpdateSettings(_monitor.Settings with { TrayStyle = value });
                OnPropertyChanged();
                OnPropertyChanged(nameof(IsTrayBadge));
                OnPropertyChanged(nameof(IsTrayGauge));
            }
        }
    }

    public bool IsTrayBadge => SelectedTrayStyle == TrayIconStyle.Badge;
    public bool IsTrayGauge => SelectedTrayStyle == TrayIconStyle.Gauge;

    public bool ShowTaskbarWidget
    {
        get => _monitor.Settings.ShowTaskbarWidget;
        set
        {
            if (_monitor.Settings.ShowTaskbarWidget != value)
            {
                _monitor.UpdateSettings(_monitor.Settings with { ShowTaskbarWidget = value });
                OnPropertyChanged();
            }
        }
    }

    public TaskbarWidgetPosition SelectedTaskbarWidgetPosition
    {
        get => _monitor.Settings.TaskbarWidgetPosition;
        set
        {
            if (_monitor.Settings.TaskbarWidgetPosition != value)
            {
                _monitor.UpdateSettings(_monitor.Settings with { TaskbarWidgetPosition = value });
                OnPropertyChanged();
                OnPropertyChanged(nameof(IsTaskbarWidgetNearTray));
                OnPropertyChanged(nameof(IsTaskbarWidgetLeft));
            }
        }
    }

    public bool IsTaskbarWidgetNearTray => SelectedTaskbarWidgetPosition == TaskbarWidgetPosition.NearTray;
    public bool IsTaskbarWidgetLeft => SelectedTaskbarWidgetPosition == TaskbarWidgetPosition.Left;

    public bool WatchCliActivity
    {
        get => _monitor.Settings.WatchCliActivity;
        set
        {
            if (_monitor.Settings.WatchCliActivity != value)
            {
                _monitor.UpdateSettings(_monitor.Settings with { WatchCliActivity = value });
                OnPropertyChanged();
            }
        }
    }

    public bool ExportStatusJson
    {
        get => _monitor.Settings.ExportStatusJson;
        set
        {
            if (_monitor.Settings.ExportStatusJson != value)
            {
                _monitor.UpdateSettings(_monitor.Settings with { ExportStatusJson = value });
                OnPropertyChanged();
            }
        }
    }

    public bool CheckForUpdates
    {
        get => _monitor.Settings.CheckForUpdates;
        set
        {
            if (_monitor.Settings.CheckForUpdates != value)
            {
                _monitor.UpdateSettings(_monitor.Settings with { CheckForUpdates = value });
                OnPropertyChanged();
            }
        }
    }

    public ThemePreference SelectedTheme
    {
        get => _monitor.Settings.Theme;
        set
        {
            if (_monitor.Settings.Theme != value || _hasSessionThemeOverride)
            {
                _monitor.UpdateSettings(_monitor.Settings with { Theme = value });
                _themeManager.ApplyTheme(value);
                OnPropertyChanged();
                OnPropertyChanged(nameof(IsThemeSystem));
                OnPropertyChanged(nameof(IsThemeLight));
                OnPropertyChanged(nameof(IsThemeDark));
            }
        }
    }

    public bool IsThemeSystem => SelectedTheme == ThemePreference.System;
    public bool IsThemeLight => SelectedTheme == ThemePreference.Light;
    public bool IsThemeDark => SelectedTheme == ThemePreference.Dark;

    public bool LaunchAtStartup
    {
        get => _monitor.Settings.LaunchAtStartup;
        set
        {
            if (_monitor.Settings.LaunchAtStartup != value)
            {
                var ok = StartupManager.SetEnabled(value);
                var actual = ok ? value : StartupManager.IsEnabled();
                _monitor.UpdateSettings(_monitor.Settings with { LaunchAtStartup = actual });
                OnPropertyChanged();
            }
        }
    }

    public void SetAvailableUpdate(AppUpdateInfo? updateInfo)
    {
        _availableUpdate = updateInfo;
        OnPropertyChanged(nameof(HasAvailableUpdate));
        OnPropertyChanged(nameof(UpdateButtonLabel));
        OpenUpdateUrlCommand.RaiseCanExecuteChanged();
    }

    public void OnFlyoutOpened()
    {
        _ = _monitor.RefreshIfStaleAsync(TimeSpan.FromSeconds(30));
    }

    public void SyncFromService()
    {
        var now = DateTimeOffset.UtcNow;
        var snapshot = _monitor.CurrentSnapshot;
        var error = _monitor.LastError;
        var errorInfo = _monitor.LastErrorInfo;

        IsRefreshing = _monitor.IsRefreshing;
        HasError = (errorInfo is not null && errorInfo.Kind != QuotaErrorKind.None) || !string.IsNullOrWhiteSpace(error);
        if (errorInfo is not null && errorInfo.Kind != QuotaErrorKind.None)
        {
            ErrorKind = errorInfo.Kind;
            ErrorTitle = errorInfo.Title;
            ErrorMessage = errorInfo.Summary;
            ErrorGuidance = errorInfo.Guidance;
            ErrorTechnicalDetails = errorInfo.TechnicalDetails;
            IsWarningBanner = errorInfo.IsWarningSeverity;
            SetErrorAction(errorInfo.RecommendedAction);
        }
        else if (!string.IsNullOrWhiteSpace(error))
        {
            ErrorKind = QuotaErrorKind.Unknown;
            ErrorTitle = "Unable to check quota";
            ErrorMessage = error;
            ErrorGuidance = string.Empty;
            ErrorTechnicalDetails = error;
            IsWarningBanner = false;
            SetErrorAction(QuotaErrorActionKind.None);
        }
        else
        {
            ErrorKind = QuotaErrorKind.None;
            ErrorTitle = string.Empty;
            ErrorMessage = string.Empty;
            ErrorGuidance = string.Empty;
            ErrorTechnicalDetails = string.Empty;
            IsWarningBanner = false;
            SetErrorAction(QuotaErrorActionKind.None);
        }

        var displayMode = _monitor.Settings.DisplayMode;
        if (snapshot is not null)
        {
            _lastCapturedAtUtc = snapshot.CapturedAtUtc;
            if (!ReferenceEquals(snapshot, _lastRenderedSnapshot) || displayMode != _lastRenderedDisplayMode)
            {
                Groups.Clear();
                foreach (var group in snapshot.Groups)
                {
                    Groups.Add(new QuotaGroupViewModel(
                        group,
                        now,
                        displayMode,
                        _monitor.HistoryStore.GetBucketHistory));
                }

                _lastRenderedSnapshot = snapshot;
                _lastRenderedDisplayMode = displayMode;
            }

            HasData = Groups.Count > 0;
            IsEmpty = Groups.Count == 0;
            IsInitialLoading = false;
            IsStale = HasError;
            UpdatedAgoText = IsRefreshing
                ? "Refreshing..."
                : $"Updated {QuotaFormatter.FormatRelativeAge(snapshot.CapturedAtUtc, now)}";
        }
        else
        {
            _lastCapturedAtUtc = null;
            _lastRenderedSnapshot = null;
            _lastRenderedDisplayMode = displayMode;
            Groups.Clear();
            HasData = false;
            IsStale = false;
            IsInitialLoading = IsRefreshing && !HasError;
            IsEmpty = !IsRefreshing && !HasError;
            UpdatedAgoText = IsRefreshing ? "Checking..." : "Not updated";
        }

        AutoRefreshStatusText = ErrorKind == QuotaErrorKind.Offline && _monitor.Settings.PollIntervalMinutes != 0
            ? "Waiting for network"
            : _monitor.Settings.PollIntervalMinutes switch
            {
                AppSettings.SmartPollInterval => $"Auto: Smart ({Math.Max(1, (int)Math.Round((_monitor.ActivePollDelay ?? TimeSpan.FromMinutes(5)).TotalMinutes))}m)",
                <= 0 => "Auto: Off",
                var m => $"Auto: {m}m"
            };

        NotifyPollIntervalChanged();
        OnPropertyChanged(nameof(SelectedAlertThreshold));
        OnPropertyChanged(nameof(IsAlertOff));
        OnPropertyChanged(nameof(IsAlert20));
        OnPropertyChanged(nameof(IsAlert10));
        OnPropertyChanged(nameof(SelectedCriticalThreshold));
        OnPropertyChanged(nameof(IsCriticalOff));
        OnPropertyChanged(nameof(IsCritical10));
        OnPropertyChanged(nameof(IsCritical5));
        OnPropertyChanged(nameof(NotifyOnQuotaReset));
        OnPropertyChanged(nameof(SelectedDisplayMode));
        OnPropertyChanged(nameof(IsDisplayRemaining));
        OnPropertyChanged(nameof(IsDisplayUsed));
        OnPropertyChanged(nameof(SelectedTrayStyle));
        OnPropertyChanged(nameof(IsTrayBadge));
        OnPropertyChanged(nameof(IsTrayGauge));
        OnPropertyChanged(nameof(ShowTaskbarWidget));
        OnPropertyChanged(nameof(SelectedTaskbarWidgetPosition));
        OnPropertyChanged(nameof(IsTaskbarWidgetNearTray));
        OnPropertyChanged(nameof(IsTaskbarWidgetLeft));
        OnPropertyChanged(nameof(WatchCliActivity));
        OnPropertyChanged(nameof(ExportStatusJson));
        OnPropertyChanged(nameof(CheckForUpdates));
        OnPropertyChanged(nameof(SelectedTheme));
        OnPropertyChanged(nameof(IsThemeSystem));
        OnPropertyChanged(nameof(IsThemeLight));
        OnPropertyChanged(nameof(IsThemeDark));
        OnPropertyChanged(nameof(LaunchAtStartup));
    }

    public void TickCountdowns()
    {
        var now = DateTimeOffset.UtcNow;
        if (!IsRefreshing && _lastCapturedAtUtc.HasValue)
        {
            UpdatedAgoText = $"Updated {QuotaFormatter.FormatRelativeAge(_lastCapturedAtUtc.Value, now)}";
        }

        foreach (var group in Groups)
        {
            group.RefreshCountdowns(now);
        }
    }

    private void NotifyPollIntervalChanged()
    {
        OnPropertyChanged(nameof(SelectedPollInterval));
        OnPropertyChanged(nameof(IsPollSmart));
        OnPropertyChanged(nameof(IsPollManual));
        OnPropertyChanged(nameof(IsPoll1));
        OnPropertyChanged(nameof(IsPoll5));
        OnPropertyChanged(nameof(IsPoll10));
        OnPropertyChanged(nameof(IsPoll15));
        OnPropertyChanged(nameof(IsPoll30));
    }

    private void OpenUpdateUrl()
    {
        if (_availableUpdate is null)
        {
            return;
        }

        try
        {
            Process.Start(new ProcessStartInfo(_availableUpdate.ReleaseUrl) { UseShellExecute = true });
        }
        catch
        {
            // Ignore shell launch errors
        }
    }

    private void SetErrorAction(QuotaErrorActionKind action)
    {
        if (_errorAction == action)
        {
            return;
        }

        _errorAction = action;
        OnPropertyChanged(nameof(HasErrorAction));
        OnPropertyChanged(nameof(ErrorActionLabel));
        OnPropertyChanged(nameof(HasSecondaryErrorAction));
        OnPropertyChanged(nameof(SecondaryErrorActionLabel));
        ErrorActionCommand.RaiseCanExecuteChanged();
        SecondaryErrorActionCommand.RaiseCanExecuteChanged();
    }

    private void ExecuteErrorAction()
    {
        switch (_errorAction)
        {
            case QuotaErrorActionKind.InstallCli:
                try
                {
                    Process.Start(new ProcessStartInfo(AgyCliRunner.OfficialInstallUrl) { UseShellExecute = true });
                }
                catch
                {
                    // Ignore shell launch errors
                }
                break;

            case QuotaErrorActionKind.SignInHelp:
                var exePath = AgyCliRunner.ResolveExecutablePath(_monitor.Settings.CustomAgyPath);
                if (exePath is not null)
                {
                    try
                    {
                        Process.Start(new ProcessStartInfo(exePath, "login") { UseShellExecute = true });
                        return;
                    }
                    catch
                    {
                        // Fall back to copying command below
                    }
                }

                try
                {
                    Clipboard.SetText("agy login");
                }
                catch
                {
                    // Ignore clipboard lock contention
                }
                break;
        }
    }

    private void ExecuteSecondaryErrorAction()
    {
        var text = _errorAction switch
        {
            QuotaErrorActionKind.InstallCli => AgyCliRunner.OfficialWindowsInstallCommand,
            QuotaErrorActionKind.SignInHelp => "agy login",
            _ => string.Empty
        };

        if (string.IsNullOrEmpty(text))
        {
            return;
        }

        try
        {
            Clipboard.SetText(text);
        }
        catch
        {
            // Ignore clipboard lock contention
        }
    }

    private void CopyErrorToClipboard()
    {
        if (string.IsNullOrWhiteSpace(ErrorMessage) && string.IsNullOrWhiteSpace(ErrorTechnicalDetails))
        {
            return;
        }

        var text = !string.IsNullOrWhiteSpace(ErrorTechnicalDetails) &&
                   !string.Equals(ErrorTechnicalDetails, ErrorMessage, StringComparison.Ordinal)
            ? $"{ErrorTitle}: {ErrorMessage}\n{ErrorTechnicalDetails}"
            : ErrorMessage;

        try
        {
            Clipboard.SetText(text);
        }
        catch
        {
            // Ignore clipboard lock contention
        }
    }

    private bool SetField<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value))
        {
            return false;
        }

        field = value;
        OnPropertyChanged(name);
        return true;
    }

    private void OnPropertyChanged([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}
