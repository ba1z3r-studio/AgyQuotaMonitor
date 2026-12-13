using System.Text.Json;
using AgyQuotaMonitor.Core.Layout;
using AgyQuotaMonitor.Core.Models;

namespace AgyQuotaMonitor.Core.Tests;

public sealed class TaskbarWidgetTests
{
    [Fact]
    public void QuotaSnapshot_GetLowestWeeklyBucket_PicksLowestAcrossGroupsOrReturnsNull()
    {
        var now = new DateTimeOffset(2026, 12, 13, 12, 0, 0, TimeSpan.Zero);
        var snapshot = new QuotaSnapshot(
            now,
            null,
            [
                new QuotaGroup("Gemini Models", null,
                [
                    new QuotaBucket("g-5h", "Five Hour Limit", "5h", 0.70, now.AddHours(2), null),
                    new QuotaBucket("g-wk", "Weekly Limit", "weekly", 0.85, now.AddDays(3), null)
                ]),
                new QuotaGroup("Claude and GPT models", null,
                [
                    new QuotaBucket("c-5h", "Five Hour Limit", "5h", 0.95, now.AddHours(3), null),
                    new QuotaBucket("c-wk", "Weekly Limit", "weekly", 0.42, now.AddDays(5), null)
                ])
            ]);

        var lowestWeekly = snapshot.GetLowestWeeklyBucket();
        Assert.NotNull(lowestWeekly);
        Assert.Equal("c-wk", lowestWeekly.Id);
        Assert.Equal(42, lowestWeekly.RemainingPercent);

        var singleNoWeekly = new QuotaSnapshot(
            now,
            null,
            [
                new QuotaGroup("Only 5h", null,
                [
                    new QuotaBucket("o-5h", "Five Hour Limit", "5h", 0.5, now.AddHours(2), null)
                ])
            ]);

        Assert.Null(singleNoWeekly.GetLowestWeeklyBucket());
    }

    [Fact]
    public void AppSettings_TaskbarWidgetDefaultsAndNormalization_WorkWithLegacyJson()
    {
        var legacyJson = """{"PollIntervalMinutes":5,"Theme":2}""";
        var deserialized = JsonSerializer.Deserialize<AppSettings>(legacyJson);

        Assert.NotNull(deserialized);
        var normalized = deserialized.Normalize();
        Assert.True(normalized.ShowTaskbarWidget);
        Assert.Equal(TaskbarWidgetPosition.NearTray, normalized.TaskbarWidgetPosition);

        var invalidPosition = new AppSettings
        {
            ShowTaskbarWidget = false,
            TaskbarWidgetPosition = (TaskbarWidgetPosition)999
        }.Normalize();

        Assert.False(invalidPosition.ShowTaskbarWidget);
        Assert.Equal(TaskbarWidgetPosition.NearTray, invalidPosition.TaskbarWidgetPosition);
    }

    [Fact]
    public void TaskbarWidgetPlacement_NearTray_AnchorsLeftOfTrayNotifyAndCentersVertically()
    {
        // 1920x1080 @ 125% DPI => taskbar 60px tall at bottom, tray notify starts at 1650
        var result = TaskbarWidgetPlacement.Compute(new TaskbarLayoutInput(
            TaskbarRect: new PixelRect(0, 1020, 1920, 1080),
            TrayNotifyRect: new PixelRect(1650, 1020, 1920, 1080),
            MonitorRect: new PixelRect(0, 0, 1920, 1080),
            WidgetWidthPx: 170,
            WidgetHeightPx: 44,
            GapPx: 10,
            Position: TaskbarWidgetPosition.NearTray,
            IsFullscreenAppActive: false));

        Assert.True(result.ShouldShow);
        Assert.Equal(1650 - 10 - 170, result.LeftPx);
        Assert.Equal(1020 + ((60 - 44) / 2), result.TopPx);
        Assert.Equal(170, result.WidthPx);
        Assert.Equal(44, result.HeightPx);
    }

    [Fact]
    public void TaskbarWidgetPlacement_Left_AnchorsAtLeftEdgeWithGap()
    {
        var result = TaskbarWidgetPlacement.Compute(new TaskbarLayoutInput(
            TaskbarRect: new PixelRect(0, 816, 1536, 864),
            TrayNotifyRect: new PixelRect(1323, 816, 1536, 864),
            MonitorRect: new PixelRect(0, 0, 1536, 864),
            WidgetWidthPx: 160,
            WidgetHeightPx: 44,
            GapPx: 10,
            Position: TaskbarWidgetPosition.Left,
            IsFullscreenAppActive: false));

        Assert.True(result.ShouldShow);
        Assert.Equal(10, result.LeftPx);
        Assert.Equal(816 + ((48 - 44) / 2), result.TopPx);
    }

    [Fact]
    public void TaskbarWidgetPlacement_HidesWhenFullscreenCollapsedVerticalOrTooNarrow()
    {
        var mon = new PixelRect(0, 0, 1920, 1080);
        var tb = new PixelRect(0, 1032, 1920, 1080);
        var tray = new PixelRect(1700, 1032, 1920, 1080);

        Assert.False(TaskbarWidgetPlacement.Compute(new TaskbarLayoutInput(
            tb, tray, mon, 140, 36, 8, TaskbarWidgetPosition.NearTray, IsFullscreenAppActive: true)).ShouldShow);

        // Auto-hidden / collapsed taskbar
        Assert.False(TaskbarWidgetPlacement.Compute(new TaskbarLayoutInput(
            new PixelRect(0, 1078, 1920, 1080), tray, mon, 140, 36, 8, TaskbarWidgetPosition.NearTray, false)).ShouldShow);

        // Vertical taskbar
        Assert.False(TaskbarWidgetPlacement.Compute(new TaskbarLayoutInput(
            new PixelRect(0, 0, 64, 1080), default, mon, 140, 36, 8, TaskbarWidgetPosition.NearTray, false)).ShouldShow);

        // Too narrow taskbar
        Assert.False(TaskbarWidgetPlacement.Compute(new TaskbarLayoutInput(
            new PixelRect(0, 1032, 120, 1080), default, mon, 140, 36, 8, TaskbarWidgetPosition.NearTray, false)).ShouldShow);
    }
}
