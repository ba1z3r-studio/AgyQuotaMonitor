using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows;
using AgyQuotaMonitor.App.Interop;
using AgyQuotaMonitor.App.Theme;
using AgyQuotaMonitor.Core.Formatting;
using AgyQuotaMonitor.Core.Models;
using AgyQuotaMonitor.Core.Services;

namespace AgyQuotaMonitor.App.ViewModels;

internal sealed record PollIntervalOption(int Minutes, string Label);
internal sealed record AlertThresholdOption(int Percent, string Label);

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
    private string _errorMessage = string.Empty;
    private string _updatedAgoText = "Checking...";
    private string _autoRefreshStatusText = "Auto: 5m";
    private DateTimeOffset? _lastCapturedAtUtc;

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

        PollIntervalOptions =
        [
            new PollIntervalOption(0, "Manual"),
            new PollIntervalOption(1, "1 min"),
            new PollIntervalOption(5, "5 min"),
            new PollIntervalOption(10, "10 min"),
            new PollIntervalOption(15, "15 min"),
            new PollIntervalOption(30, "30 min")
        ];

        AlertThresholdOptions =
        [
            new AlertThresholdOption(0, "Off"),
            new AlertThresholdOption(20, "Below 20%"),
            new AlertThresholdOption(10, "Below 10%")
        ];

        RefreshNowCommand = new RelayCommand(() => _ = _monitor.RefreshNowAsync(), () => !IsRefreshing);
        ToggleSettingsCommand = new RelayCommand(() => IsSettingsOpen = !IsSettingsOpen);
        CloseCommand = new RelayCommand(_hideFlyout);
        CopyErrorCommand = new RelayCommand(CopyErrorToClipboard, () => HasError);
        QuitCommand = new RelayCommand(_exitApplication);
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

        SyncFromService();
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public ObservableCollection<QuotaGroupViewModel> Groups { get; } = [];
    public IReadOnlyList<PollIntervalOption> PollIntervalOptions { get; }
    public IReadOnlyList<AlertThresholdOption> AlertThresholdOptions { get; }

    public RelayCommand RefreshNowCommand { get; }
    public RelayCommand ToggleSettingsCommand { get; }
    public RelayCommand CloseCommand { get; }
    public RelayCommand CopyErrorCommand { get; }
    public RelayCommand QuitCommand { get; }
    public RelayCommand SetThemeCommand { get; }
    public RelayCommand SetPollIntervalCommand { get; }
    public RelayCommand SetAlertThresholdCommand { get; }

    public string HeaderSubtitle => "Active agy account";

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

    public string ErrorMessage
    {
        get => _errorMessage;
        private set => SetField(ref _errorMessage, value);
    }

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

    public int SelectedPollInterval
    {
        get => _monitor.Settings.PollIntervalMinutes;
        set
        {
            if (_monitor.Settings.PollIntervalMinutes != value)
            {
                _monitor.UpdateSettings(_monitor.Settings with { PollIntervalMinutes = value });
                OnPropertyChanged();
                OnPropertyChanged(nameof(IsPollManual));
                OnPropertyChanged(nameof(IsPoll1));
                OnPropertyChanged(nameof(IsPoll5));
                OnPropertyChanged(nameof(IsPoll15));
                OnPropertyChanged(nameof(IsPoll30));
            }
        }
    }

    public bool IsPollManual => SelectedPollInterval == 0;
    public bool IsPoll1 => SelectedPollInterval == 1;
    public bool IsPoll5 => SelectedPollInterval == 5;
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

    public void SyncFromService()
    {
        var now = DateTimeOffset.UtcNow;
        var snapshot = _monitor.CurrentSnapshot;
        var error = _monitor.LastError;

        IsRefreshing = _monitor.IsRefreshing;
        HasError = !string.IsNullOrWhiteSpace(error);
        ErrorMessage = error ?? string.Empty;

        if (snapshot is not null)
        {
            _lastCapturedAtUtc = snapshot.CapturedAtUtc;
            Groups.Clear();
            foreach (var group in snapshot.Groups)
            {
                Groups.Add(new QuotaGroupViewModel(group, now));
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
            Groups.Clear();
            HasData = false;
            IsStale = false;
            IsInitialLoading = IsRefreshing && !HasError;
            IsEmpty = !IsRefreshing && !HasError;
            UpdatedAgoText = IsRefreshing ? "Checking..." : "Not updated";
        }

        AutoRefreshStatusText = _monitor.Settings.PollIntervalMinutes <= 0
            ? "Auto: Off"
            : $"Auto: {_monitor.Settings.PollIntervalMinutes}m";

        OnPropertyChanged(nameof(SelectedPollInterval));
        OnPropertyChanged(nameof(IsPollManual));
        OnPropertyChanged(nameof(IsPoll1));
        OnPropertyChanged(nameof(IsPoll5));
        OnPropertyChanged(nameof(IsPoll15));
        OnPropertyChanged(nameof(IsPoll30));
        OnPropertyChanged(nameof(SelectedAlertThreshold));
        OnPropertyChanged(nameof(IsAlertOff));
        OnPropertyChanged(nameof(IsAlert20));
        OnPropertyChanged(nameof(IsAlert10));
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

    private void CopyErrorToClipboard()
    {
        if (!string.IsNullOrWhiteSpace(ErrorMessage))
        {
            try
            {
                Clipboard.SetText(ErrorMessage);
            }
            catch
            {
                // Ignore clipboard lock contention
            }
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
