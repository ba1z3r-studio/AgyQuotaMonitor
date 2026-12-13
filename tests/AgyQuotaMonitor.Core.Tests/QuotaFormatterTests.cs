using AgyQuotaMonitor.Core.Formatting;
using AgyQuotaMonitor.Core.Models;

namespace AgyQuotaMonitor.Core.Tests;

public sealed class QuotaFormatterTests
{
    [Fact]
    public void FormatResetCountdown_HandlesAllDurationsAndFullState()
    {
        var now = new DateTimeOffset(2026, 12, 13, 3, 29, 0, TimeSpan.Zero);
        var utc = TimeZoneInfo.Utc;

        Assert.Equal("Full (100% available)", QuotaFormatter.FormatResetCountdown(null, 1.0, now, utc));
        Assert.Equal("Reset time unavailable", QuotaFormatter.FormatResetCountdown(null, 0.5, now, utc));
        Assert.Equal("Resetting soon", QuotaFormatter.FormatResetCountdown(now.AddSeconds(-5), 0.2, now, utc));

        var in35Mins = QuotaFormatter.FormatResetCountdown(now.AddMinutes(35), 0.4, now, utc);
        Assert.StartsWith("Resets in 35m (", in35Mins);

        var in4h12m = QuotaFormatter.FormatResetCountdown(now.AddHours(4).AddMinutes(12), 0.78, now, utc);
        Assert.StartsWith("Resets in 4h 12m (", in4h12m);

        var in6d21h = QuotaFormatter.FormatResetCountdown(now.AddDays(6).AddHours(21), 0.92, now, utc);
        Assert.StartsWith("Resets in 6d 21h (", in6d21h);
    }

    [Fact]
    public void FormatRelativeAge_FormatsExpectedUnits()
    {
        var now = new DateTimeOffset(2026, 12, 13, 12, 0, 0, TimeSpan.Zero);

        Assert.Equal("Just now", QuotaFormatter.FormatRelativeAge(now.AddSeconds(-20), now));
        Assert.Equal("5m ago", QuotaFormatter.FormatRelativeAge(now.AddMinutes(-5), now));
        Assert.Equal("2h 15m ago", QuotaFormatter.FormatRelativeAge(now.AddHours(-2).AddMinutes(-15), now));
        Assert.Equal("3d ago", QuotaFormatter.FormatRelativeAge(now.AddDays(-3), now));
    }

    [Fact]
    public void FormatTrayTooltip_Enforces127CharLimit()
    {
        var groups = Enumerable.Range(1, 8).Select(i =>
            new QuotaGroup(
                $"Very Long Model Group Name Number {i}",
                null,
                [
                    new QuotaBucket($"id-{i}-5h", "Five Hour", "5h", 0.75, null, null),
                    new QuotaBucket($"id-{i}-wk", "Weekly", "weekly", 0.90, null, null)
                ])).ToList();

        var snapshot = new QuotaSnapshot(DateTimeOffset.UtcNow, null, groups);
        var tooltip = QuotaFormatter.FormatTrayTooltip(snapshot, null, false);

        Assert.True(tooltip.Length <= QuotaFormatter.MaxTrayTooltipLength);
        Assert.Contains("Antigravity Quota", tooltip);
    }
}
