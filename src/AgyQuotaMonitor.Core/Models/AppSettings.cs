namespace AgyQuotaMonitor.Core.Models;

public enum ThemePreference
{
    System,
    Light,
    Dark
}

public enum UsageDisplayMode
{
    Remaining,
    Used
}

public enum TrayIconStyle
{
    Badge,
    Gauge
}

public enum TaskbarWidgetPosition
{
    NearTray,
    Left
}

public sealed record AppSettings
{
    public const int SmartPollInterval = -1;

    public static readonly int[] ValidPollIntervals = [SmartPollInterval, 0, 1, 5, 10, 15, 30];
    public static readonly int[] ValidAlertThresholds = [0, 10, 20];
    public static readonly int[] ValidCriticalAlertThresholds = [0, 5, 10];

    public int PollIntervalMinutes { get; init; } = SmartPollInterval;
    public ThemePreference Theme { get; init; } = ThemePreference.System;
    public bool LaunchAtStartup { get; init; } = false;
    public int LowQuotaAlertPercent { get; init; } = 20;
    public int CriticalQuotaAlertPercent { get; init; } = 5;
    public bool NotifyOnQuotaReset { get; init; } = true;
    public UsageDisplayMode DisplayMode { get; init; } = UsageDisplayMode.Remaining;
    public TrayIconStyle TrayStyle { get; init; } = TrayIconStyle.Badge;
    public bool WatchCliActivity { get; init; } = true;
    public bool ExportStatusJson { get; init; } = true;
    public bool CheckForUpdates { get; init; } = true;
    public string? CustomAgyPath { get; init; } = null;
    public bool ShowTaskbarWidget { get; init; } = true;
    public TaskbarWidgetPosition TaskbarWidgetPosition { get; init; } = TaskbarWidgetPosition.NearTray;

    public AppSettings Normalize()
    {
        var poll = ValidPollIntervals.Contains(PollIntervalMinutes) ? PollIntervalMinutes : SmartPollInterval;
        var alert = ValidAlertThresholds.Contains(LowQuotaAlertPercent) ? LowQuotaAlertPercent : 20;
        var criticalAlert = ValidCriticalAlertThresholds.Contains(CriticalQuotaAlertPercent) ? CriticalQuotaAlertPercent : 5;
        var theme = Enum.IsDefined(Theme) ? Theme : ThemePreference.System;
        var displayMode = Enum.IsDefined(DisplayMode) ? DisplayMode : UsageDisplayMode.Remaining;
        var trayStyle = Enum.IsDefined(TrayStyle) ? TrayStyle : TrayIconStyle.Badge;
        var taskbarPosition = Enum.IsDefined(TaskbarWidgetPosition) ? TaskbarWidgetPosition : TaskbarWidgetPosition.NearTray;
        var customPath = string.IsNullOrWhiteSpace(CustomAgyPath) ? null : CustomAgyPath.Trim();

        return this with
        {
            PollIntervalMinutes = poll,
            LowQuotaAlertPercent = alert,
            CriticalQuotaAlertPercent = criticalAlert,
            Theme = theme,
            DisplayMode = displayMode,
            TrayStyle = trayStyle,
            TaskbarWidgetPosition = taskbarPosition,
            CustomAgyPath = customPath
        };
    }
}
