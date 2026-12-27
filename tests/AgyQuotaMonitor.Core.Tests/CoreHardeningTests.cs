using AgyQuotaMonitor.Core.Formatting;
using AgyQuotaMonitor.Core.Layout;
using AgyQuotaMonitor.Core.Models;
using AgyQuotaMonitor.Core.Parsing;
using AgyQuotaMonitor.Core.Services;

namespace AgyQuotaMonitor.Core.Tests;

public sealed class CoreHardeningTests : IDisposable
{
    private readonly string _tempDir;

    public CoreHardeningTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "AgyQuotaMonitorHardeningTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
        {
            try
            {
                Directory.Delete(_tempDir, recursive: true);
            }
            catch
            {
                // Best-effort cleanup
            }
        }
    }

    [Theory]
    [InlineData("{\"command\":null}")]
    [InlineData("{\"status\":500}")]
    [InlineData("{\"status\":\"ERROR\",\"response\":{\"code\":401}}")]
    [InlineData("{\"command\":{\"data\":{\"groups\":[null,{\"name\":\"G\",\"buckets\":[null]}]}}}")]
    public void Parser_UnexpectedJsonTypes_ReturnsFailureWithoutThrowing(string json)
    {
        var result = AgyUsageParser.Parse(json, DateTimeOffset.UtcNow);
        Assert.False(result.IsSuccess);
    }

    [Fact]
    public void Parser_TsvNaNAndInfinity_AreRejected()
    {
        var tsv = "Gemini\tFive Hour Limit\tNaN%\t2026-12-27T15:00:00Z\nGemini\tWeekly Limit\tInfinity%\t2026-12-30T00:00:00Z";
        var result = AgyUsageParser.Parse(tsv, DateTimeOffset.UtcNow);
        Assert.False(result.IsSuccess);
    }

    [Fact]
    public void AdaptiveCadencePolicy_HasQuotaMoved_HandlesDuplicateBucketIds()
    {
        var now = new DateTimeOffset(2026, 12, 27, 10, 0, 0, TimeSpan.Zero);
        var prev = new QuotaSnapshot(now, null,
        [
            new QuotaGroup("G1", null,
            [
                new QuotaBucket("dup-id", "A", "5h", 0.80, now.AddHours(3), null),
                new QuotaBucket("dup-id", "B", "5h", 0.70, now.AddHours(3), null)
            ])
        ]);
        var current = new QuotaSnapshot(now.AddMinutes(1), null,
        [
            new QuotaGroup("G1", null,
            [
                new QuotaBucket("dup-id", "A", "5h", 0.65, now.AddHours(3), null)
            ])
        ]);

        var moved = AdaptiveCadencePolicy.HasQuotaMoved(prev, current);
        Assert.True(moved);
    }

    [Fact]
    public async Task QuotaMonitorService_StateChangedExceptionStillReleasesRefreshLock()
    {
        var now = new DateTimeOffset(2026, 12, 27, 10, 0, 0, TimeSpan.Zero);
        var store = new SettingsStore(_tempDir);
        var runner = new CountingRunner();
        var errors = new List<string>();
        using var service = new QuotaMonitorService(
            runner,
            store,
            clock: () => now,
            historyStore: new QuotaHistoryStore(_tempDir),
            statusExporter: new StatusJsonExporter(_tempDir),
            onError: (src, _) => errors.Add(src));

        service.StateChanged += (_, _) => throw new InvalidOperationException("boom");

        await service.RefreshNowAsync();
        await service.RefreshNowAsync();

        Assert.Equal(2, runner.Count);
        Assert.NotEmpty(errors);
    }

    [Theory]
    [InlineData(@"\\server\share\agy.exe")]
    [InlineData(@"//server/share/agy.exe")]
    [InlineData("agy.exe")]
    [InlineData(@"relative\agy.exe")]
    public void AgyCliRunner_RejectsUncAndRelativeCustomPaths(string path)
    {
        Assert.False(AgyCliRunner.IsValidCustomExecutablePath(path));
    }

    [Fact]
    public void SettingsStore_RejectsMalformedNullSnapshotCollections()
    {
        var cachePath = Path.Combine(_tempDir, "cache.json");
        var store = new SettingsStore(_tempDir);

        File.WriteAllText(cachePath, "{\"Groups\":null}");
        Assert.Null(store.LoadCachedSnapshot());

        File.WriteAllText(cachePath, "{\"Groups\":[{\"Name\":\"G\",\"Buckets\":null}]}");
        Assert.Null(store.LoadCachedSnapshot());
    }

    [Fact]
    public void QuotaHistoryStore_SanitizesNullBucketsAndPrunesDisappearedBuckets()
    {
        var historyPath = Path.Combine(_tempDir, "history.json");
        File.WriteAllText(historyPath, "{\"SchemaVersion\":1,\"Buckets\":{\"b1\":null,\"old\":[{\"CapturedAtUtc\":\"2020-01-01T00:00:00Z\",\"RemainingPercent\":50,\"ResetTimeUtc\":null}]}}");

        var store = new QuotaHistoryStore(_tempDir);
        Assert.Empty(store.GetBucketHistory("b1"));

        var now = new DateTimeOffset(2026, 12, 27, 10, 0, 0, TimeSpan.Zero);
        var snap = new QuotaSnapshot(now, null,
        [
            new QuotaGroup("Gemini", null, [new QuotaBucket("new-5h", "Five Hour", "5h", 0.90, now.AddHours(4), null)])
        ]);
        store.RecordSnapshot(snap);

        Assert.Empty(store.GetBucketHistory("old"));
        Assert.Single(store.GetBucketHistory("new-5h"));
    }

    [Fact]
    public void QuotaFormatter_BoundariesAvoidZeroMinutesAndSixtyMinutes()
    {
        var now = new DateTimeOffset(2026, 12, 27, 10, 0, 0, TimeSpan.Zero);
        Assert.Equal("Just now", QuotaFormatter.FormatRelativeAge(now.AddSeconds(-50), now));
        Assert.Equal("1m ago", QuotaFormatter.FormatRelativeAge(now.AddSeconds(-61), now));
        Assert.StartsWith("Resets in 1h 0m (", QuotaFormatter.FormatResetCountdown(now.AddMinutes(59).AddSeconds(30), 0.5, now, TimeZoneInfo.Utc));
        Assert.Equal("~1h 0m", QuotaFormatter.FormatRunwayDuration(TimeSpan.FromMinutes(59.5)));
    }

    [Fact]
    public void TaskbarWidgetPlacement_UltraNarrowWithTray_HidesInsteadOfOverlapping()
    {
        var result = TaskbarWidgetPlacement.Compute(new TaskbarLayoutInput(
            TaskbarRect: new PixelRect(0, 1032, 300, 1080),
            TrayNotifyRect: new PixelRect(120, 1032, 300, 1080),
            MonitorRect: new PixelRect(0, 0, 300, 1080),
            WidgetWidthPx: 140,
            WidgetHeightPx: 36,
            GapPx: 8,
            Position: TaskbarWidgetPosition.NearTray,
            IsFullscreenAppActive: false));

        Assert.False(result.ShouldShow);
    }

    private sealed class CountingRunner : IAgyCliRunner
    {
        public int Count { get; private set; }

        public Task<AgyCliResult> FetchUsageJsonAsync(string? customExecutablePath, CancellationToken cancellationToken)
        {
            Count++;
            return Task.FromResult(AgyCliResult.Failure("err"));
        }
    }
}
