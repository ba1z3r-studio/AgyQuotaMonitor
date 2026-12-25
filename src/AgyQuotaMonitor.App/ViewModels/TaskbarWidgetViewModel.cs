using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using AgyQuotaMonitor.Core.Formatting;
using AgyQuotaMonitor.Core.Models;
using AgyQuotaMonitor.Core.Services;

namespace AgyQuotaMonitor.App.ViewModels;

internal sealed class TaskbarWidgetViewModel : INotifyPropertyChanged
{
    private string _fiveHourValueText = "--";
    private double _fiveHourFillFraction;
    private QuotaHealthStatus _fiveHourHealth = QuotaHealthStatus.Healthy;
    private string _weeklyValueText = "--";
    private double _weeklyFillFraction;
    private QuotaHealthStatus _weeklyHealth = QuotaHealthStatus.Healthy;
    private bool _hasWeeklyData = true;
    private bool _hasErrorWithoutData;
    private string _errorShortText = "Quota !";
    private bool _isStale;
    private string _tooltipText = "Antigravity Quota";
    private string _accessibleName = "Antigravity Quota taskbar meter";
    private bool _isPositionNearTray = true;
    private bool _isPositionLeft;

    public event PropertyChangedEventHandler? PropertyChanged;

    public static string FiveHourLabel => "5h";
    public static string WeeklyLabel => "Wk";

    public string FiveHourValueText
    {
        get => _fiveHourValueText;
        private set => SetField(ref _fiveHourValueText, value);
    }

    public double FiveHourFillFraction
    {
        get => _fiveHourFillFraction;
        private set => SetField(ref _fiveHourFillFraction, value);
    }

    public QuotaHealthStatus FiveHourHealth
    {
        get => _fiveHourHealth;
        private set => SetField(ref _fiveHourHealth, value);
    }

    public string WeeklyValueText
    {
        get => _weeklyValueText;
        private set => SetField(ref _weeklyValueText, value);
    }

    public double WeeklyFillFraction
    {
        get => _weeklyFillFraction;
        private set => SetField(ref _weeklyFillFraction, value);
    }

    public QuotaHealthStatus WeeklyHealth
    {
        get => _weeklyHealth;
        private set => SetField(ref _weeklyHealth, value);
    }

    public bool HasWeeklyData
    {
        get => _hasWeeklyData;
        private set => SetField(ref _hasWeeklyData, value);
    }

    public bool HasErrorWithoutData
    {
        get => _hasErrorWithoutData;
        private set => SetField(ref _hasErrorWithoutData, value);
    }

    public string ErrorShortText
    {
        get => _errorShortText;
        private set => SetField(ref _errorShortText, value);
    }

    public bool IsStale
    {
        get => _isStale;
        private set => SetField(ref _isStale, value);
    }

    public string TooltipText
    {
        get => _tooltipText;
        private set => SetField(ref _tooltipText, value);
    }

    public string AccessibleName
    {
        get => _accessibleName;
        private set => SetField(ref _accessibleName, value);
    }

    public bool IsPositionNearTray
    {
        get => _isPositionNearTray;
        private set => SetField(ref _isPositionNearTray, value);
    }

    public bool IsPositionLeft
    {
        get => _isPositionLeft;
        private set => SetField(ref _isPositionLeft, value);
    }

    public void SyncFromService(QuotaMonitorService monitor)
    {
        var snapshot = monitor.CurrentSnapshot;
        var error = monitor.LastError;
        var isRefreshing = monitor.IsRefreshing;
        var displayMode = monitor.Settings.DisplayMode;
        var position = monitor.Settings.TaskbarWidgetPosition;

        IsPositionNearTray = position == TaskbarWidgetPosition.NearTray;
        IsPositionLeft = position == TaskbarWidgetPosition.Left;

        TooltipText = QuotaFormatter.FormatTrayTooltip(snapshot, error, isRefreshing, displayMode);

        var hasError = !string.IsNullOrWhiteSpace(error);
        if (snapshot is null)
        {
            IsStale = false;
            if (hasError)
            {
                HasErrorWithoutData = true;
                ErrorShortText = error!.Contains("agy login", StringComparison.OrdinalIgnoreCase) ||
                                 error.Contains("signed in", StringComparison.OrdinalIgnoreCase)
                    ? "Sign in"
                    : "Quota !";
                AccessibleName = $"Antigravity Quota error: {ErrorShortText}. Click to open details.";
            }
            else
            {
                HasErrorWithoutData = false;
                FiveHourValueText = isRefreshing ? "..." : "--";
                FiveHourFillFraction = 0.0;
                FiveHourHealth = QuotaHealthStatus.Healthy;
                HasWeeklyData = true;
                WeeklyValueText = isRefreshing ? "..." : "--";
                WeeklyFillFraction = 0.0;
                WeeklyHealth = QuotaHealthStatus.Healthy;
                AccessibleName = isRefreshing
                    ? "Antigravity Quota: checking limits"
                    : "Antigravity Quota: unavailable";
            }

            return;
        }

        HasErrorWithoutData = false;
        IsStale = hasError;

        var fiveHour = snapshot.GetLowestFiveHourBucket();
        var weekly = snapshot.GetLowestWeeklyBucket();

        if (fiveHour is not null)
        {
            var pct = displayMode == UsageDisplayMode.Used ? fiveHour.UsedPercent : fiveHour.RemainingPercent;
            FiveHourValueText = $"{pct}%";
            FiveHourFillFraction = displayMode == UsageDisplayMode.Used ? fiveHour.UsedFraction : fiveHour.RemainingFraction;
            FiveHourHealth = fiveHour.HealthStatus;
        }
        else
        {
            FiveHourValueText = "--";
            FiveHourFillFraction = 0.0;
            FiveHourHealth = QuotaHealthStatus.Healthy;
        }

        if (weekly is not null)
        {
            HasWeeklyData = true;
            var pct = displayMode == UsageDisplayMode.Used ? weekly.UsedPercent : weekly.RemainingPercent;
            WeeklyValueText = $"{pct}%";
            WeeklyFillFraction = displayMode == UsageDisplayMode.Used ? weekly.UsedFraction : weekly.RemainingFraction;
            WeeklyHealth = weekly.HealthStatus;
        }
        else
        {
            HasWeeklyData = false;
            WeeklyValueText = "--";
            WeeklyFillFraction = 0.0;
            WeeklyHealth = QuotaHealthStatus.Healthy;
        }

        var modeSuffix = displayMode == UsageDisplayMode.Used ? "used" : "remaining";
        AccessibleName = HasWeeklyData
            ? $"Antigravity Quota: 5-hour {FiveHourValueText} {modeSuffix}, Weekly {WeeklyValueText} {modeSuffix}. Click to open details."
            : $"Antigravity Quota: 5-hour {FiveHourValueText} {modeSuffix}. Click to open details.";
    }

    private bool SetField<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value))
        {
            return false;
        }

        field = value;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
        return true;
    }
}
