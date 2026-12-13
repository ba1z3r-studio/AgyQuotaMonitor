namespace AgyQuotaMonitor.Core.Models;

public enum ThemePreference
{
    System,
    Light,
    Dark
}

public sealed record AppSettings
{
    public static readonly int[] ValidPollIntervals = [0, 1, 5, 10, 15, 30];
    public static readonly int[] ValidAlertThresholds = [0, 10, 20];

    public int PollIntervalMinutes { get; init; } = 5;
    public ThemePreference Theme { get; init; } = ThemePreference.System;
    public bool LaunchAtStartup { get; init; } = false;
    public int LowQuotaAlertPercent { get; init; } = 20;
    public string? CustomAgyPath { get; init; } = null;

    public AppSettings Normalize()
    {
        var poll = ValidPollIntervals.Contains(PollIntervalMinutes) ? PollIntervalMinutes : 5;
        var alert = ValidAlertThresholds.Contains(LowQuotaAlertPercent) ? LowQuotaAlertPercent : 20;
        var theme = Enum.IsDefined(Theme) ? Theme : ThemePreference.System;
        var customPath = string.IsNullOrWhiteSpace(CustomAgyPath) ? null : CustomAgyPath.Trim();

        return this with
        {
            PollIntervalMinutes = poll,
            LowQuotaAlertPercent = alert,
            Theme = theme,
            CustomAgyPath = customPath
        };
    }
}
