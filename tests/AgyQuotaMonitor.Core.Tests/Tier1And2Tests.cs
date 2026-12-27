using System.Text.Json;
using AgyQuotaMonitor.Core.Analytics;
using AgyQuotaMonitor.Core.Formatting;
using AgyQuotaMonitor.Core.Models;
using AgyQuotaMonitor.Core.Services;

namespace AgyQuotaMonitor.Core.Tests;

public sealed class Tier1And2Tests : IDisposable
{
    private readonly string _tempDir;

    public Tier1And2Tests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "AgyQuotaMonitorTierTests", Guid.NewGuid().ToString("N"));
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

    [Fact]
    public void AdaptiveCadencePolicy_HalvesOnMovementAndDoublesWhenIdleWithBatteryCaps()
    {
        var reset = new DateTimeOffset(2026, 12, 13, 15, 0, 0, TimeSpan.Zero);
        var prev = MakeSnapshot(reset.AddHours(-4), 0.80, reset);
        var moved = MakeSnapshot(reset.AddHours(-3.9), 0.78, reset);
        var idle = MakeSnapshot(reset.AddHours(-3.8), 0.78, reset);

        var fast = AdaptiveCadencePolicy.ComputeNextDelay(prev, moved, TimeSpan.FromMinutes(5), isOnBattery: false);
        Assert.Equal(TimeSpan.FromMinutes(2.5), fast);

        var floor = AdaptiveCadencePolicy.ComputeNextDelay(prev, moved, TimeSpan.FromMinutes(1), isOnBattery: false);
        Assert.Equal(TimeSpan.FromMinutes(1), floor);

        var backedOff = AdaptiveCadencePolicy.ComputeNextDelay(moved, idle, TimeSpan.FromMinutes(5), isOnBattery: false);
        Assert.Equal(TimeSpan.FromMinutes(10), backedOff);

        var batteryFloor = AdaptiveCadencePolicy.ComputeNextDelay(prev, moved, TimeSpan.FromMinutes(5), isOnBattery: true);
        Assert.Equal(TimeSpan.FromMinutes(5), batteryFloor);

        var batteryCap = AdaptiveCadencePolicy.ComputeNextDelay(moved, idle, TimeSpan.FromMinutes(20), isOnBattery: true);
        Assert.Equal(TimeSpan.FromMinutes(30), batteryCap);
    }

    [Fact]
    public void QuotaHistoryStore_RecordsDeltasPrunesOldPointsAndRecoversCorruptJson()
    {
        var historyPath = Path.Combine(_tempDir, "history.json");
        File.WriteAllText(historyPath, "{bad-json");

        var store = new QuotaHistoryStore(_tempDir);
        var t0 = new DateTimeOffset(2026, 12, 13, 10, 0, 0, TimeSpan.Zero);
        var reset = t0.AddHours(5);

        store.RecordSnapshot(MakeSnapshot(t0.AddDays(-8), 0.95, reset)); // older than 7d relative to next record
        store.RecordSnapshot(MakeSnapshot(t0, 0.90, reset));
        store.RecordSnapshot(MakeSnapshot(t0.AddMinutes(1), 0.90, reset)); // unchanged & <30m -> skipped
        store.RecordSnapshot(MakeSnapshot(t0.AddMinutes(5), 0.85, reset)); // changed >=1% -> recorded

        var points = store.GetBucketHistory("gemini-5h");
        Assert.Equal(2, points.Count);
        Assert.Equal(90, points[0].RemainingPercent);
        Assert.Equal(85, points[1].RemainingPercent);
    }

    [Fact]
    public void QuotaAnalytics_DetectsDepletingBeforeResetAndGeneratesSparkline()
    {
        var now = new DateTimeOffset(2026, 12, 13, 12, 0, 0, TimeSpan.Zero);
        var reset = now.AddHours(3);
        var bucket = new QuotaBucket("gemini-5h", "Five Hour Limit", "5h", 0.30, reset, null);

        var history = new List<QuotaHistoryPoint>
        {
            new(now.AddHours(-1), 80, reset),
            new(now.AddMinutes(-30), 55, reset),
            new(now, 30, reset)
        };

        var analysis = QuotaAnalytics.AnalyzeBucket(bucket, history, now);

        Assert.Equal(QuotaPaceStatus.DepletingBeforeReset, analysis.Status);
        Assert.NotNull(analysis.BurnRatePercentPerHour);
        Assert.InRange(analysis.BurnRatePercentPerHour.Value, 49.0, 51.0);
        Assert.NotNull(analysis.EstimatedTimeToDepletion);
        Assert.Contains("before reset", analysis.SummaryText);
        Assert.Equal(3, analysis.SparklineValues.Count);
    }

    [Fact]
    public void QuotaAnalytics_HandlesSinglePointWithoutSparkline()
    {
        var now = new DateTimeOffset(2026, 12, 13, 12, 0, 0, TimeSpan.Zero);
        var bucket = new QuotaBucket("gemini-5h", "Five Hour Limit", "5h", 1.0, now.AddHours(5), null);

        var analysis = QuotaAnalytics.AnalyzeBucket(bucket, [], now);

        Assert.Empty(analysis.SparklineValues);
        Assert.Equal(QuotaPaceStatus.Unknown, analysis.Status);
    }

    [Fact]
    public void StatusJsonExporter_WritesValidJsonPayload()
    {
        var now = new DateTimeOffset(2026, 12, 13, 12, 0, 0, TimeSpan.Zero);
        var snap = MakeSnapshot(now, 0.72, now.AddHours(4));
        var history = new QuotaHistoryStore(_tempDir);
        history.RecordSnapshot(snap);

        var exporter = new StatusJsonExporter(_tempDir);
        exporter.Export(snap, history, "1.1.0", isStale: false, error: null, now);

        var statusPath = Path.Combine(_tempDir, "status.json");
        Assert.True(File.Exists(statusPath));

        using var doc = JsonDocument.Parse(File.ReadAllText(statusPath));
        var root = doc.RootElement;
        Assert.Equal(1, root.GetProperty("schemaVersion").GetInt32());
        Assert.Equal("1.1.0", root.GetProperty("appVersion").GetString());
        Assert.Equal(72, root.GetProperty("lowestFiveHourRemainingPercent").GetInt32());
        Assert.Equal(28, root.GetProperty("lowestFiveHourUsedPercent").GetInt32());
    }

    [Fact]
    public void GitHubUpdateChecker_ParsesValidNewerReleaseAndRejectsDraftOrForeignUrl()
    {
        var current = new Version(1, 1, 0);

        var newerJson = """
            {
              "tag_name": "v1.2.0",
              "html_url": "https://github.com/ba1z3r-studio/AgyQuotaMonitor/releases/tag/v1.2.0",
              "draft": false,
              "prerelease": false
            }
            """;
        var update = GitHubUpdateChecker.ParseLatestReleaseJson(newerJson, current);
        Assert.NotNull(update);
        Assert.Equal("1.2.0", update.LatestVersion);

        var sameJson = """
            {
              "tag_name": "v1.1.0",
              "html_url": "https://github.com/ba1z3r-studio/AgyQuotaMonitor/releases/tag/v1.1.0",
              "draft": false,
              "prerelease": false
            }
            """;
        Assert.Null(GitHubUpdateChecker.ParseLatestReleaseJson(sameJson, current));

        var foreignJson = """
            {
              "tag_name": "v9.9.9",
              "html_url": "https://evil.example.com/release",
              "draft": false,
              "prerelease": false
            }
            """;
        Assert.Null(GitHubUpdateChecker.ParseLatestReleaseJson(foreignJson, current));

        var draftJson = """
            {
              "tag_name": "v9.9.9",
              "html_url": "https://github.com/ba1z3r-studio/AgyQuotaMonitor/releases/tag/v9.9.9",
              "draft": true,
              "prerelease": false
            }
            """;
        Assert.Null(GitHubUpdateChecker.ParseLatestReleaseJson(draftJson, current));

        var prereleaseJson = """
            {
              "tag_name": "v9.9.9",
              "html_url": "https://github.com/ba1z3r-studio/AgyQuotaMonitor/releases/tag/v9.9.9",
              "draft": false,
              "prerelease": true
            }
            """;
        Assert.Null(GitHubUpdateChecker.ParseLatestReleaseJson(prereleaseJson, current));

        var rcTagJson = """
            {
              "tag_name": "v9.9.9-rc1",
              "html_url": "https://github.com/ba1z3r-studio/AgyQuotaMonitor/releases/tag/v9.9.9-rc1",
              "draft": false,
              "prerelease": false
            }
            """;
        Assert.Null(GitHubUpdateChecker.ParseLatestReleaseJson(rcTagJson, current));

        var traversalJson = """
            {
              "tag_name": "v9.9.9",
              "html_url": "https://github.com/ba1z3r-studio/AgyQuotaMonitor/../../evil/repo",
              "draft": false,
              "prerelease": false
            }
            """;
        Assert.Null(GitHubUpdateChecker.ParseLatestReleaseJson(traversalJson, current));

        var fourPartSameJson = """
            {
              "tag_name": "v1.1.0.0",
              "html_url": "https://github.com/ba1z3r-studio/AgyQuotaMonitor/releases/tag/v1.1.0.0",
              "draft": false,
              "prerelease": false
            }
            """;
        Assert.Null(GitHubUpdateChecker.ParseLatestReleaseJson(fourPartSameJson, current));

        Assert.NotNull(GitHubUpdateChecker.ParseLatestReleaseJson(newerJson, new Version(1, 1)));
    }

    [Fact]
    public void QuotaFormatter_FormatsUsedModeTooltipWithin127CharLimit()
    {
        var snap = MakeSnapshot(DateTimeOffset.UtcNow, 0.80, DateTimeOffset.UtcNow.AddHours(3));
        var tooltip = QuotaFormatter.FormatTrayTooltip(snap, null, false, UsageDisplayMode.Used);

        Assert.Contains("5h 20% used", tooltip);
        Assert.True(tooltip.Length <= QuotaFormatter.MaxTrayTooltipLength);
    }

    [Fact]
    public void QuotaAnalytics_HandlesUnsortedHistoryAndReflectsRecentBurst()
    {
        var now = new DateTimeOffset(2026, 12, 13, 12, 0, 0, TimeSpan.Zero);
        var reset = now.AddHours(2);
        var bucket = new QuotaBucket("gemini-5h", "Five Hour Limit", "5h", 0.50, reset, null);

        // Idle for 2 hours at 100%, then rapid 50% drop in last 30 minutes (100%/hr burn rate)
        var unsortedHistory = new List<QuotaHistoryPoint>
        {
            new(now, 50, reset),
            new(now.AddHours(-2.5), 100, reset),
            new(now.AddMinutes(-30), 100, reset)
        };

        var analysis = QuotaAnalytics.AnalyzeBucket(bucket, unsortedHistory, now);

        Assert.NotNull(analysis.BurnRatePercentPerHour);
        Assert.InRange(analysis.BurnRatePercentPerHour.Value, 95.0, 105.0);
        Assert.Equal(QuotaPaceStatus.DepletingBeforeReset, analysis.Status);
    }

    private static QuotaSnapshot MakeSnapshot(DateTimeOffset capturedAtUtc, double fiveHourFraction, DateTimeOffset resetUtc)
    {
        var buckets = new List<QuotaBucket>
        {
            new("gemini-5h", "Five Hour Limit", "5h", fiveHourFraction, resetUtc, null),
            new("gemini-weekly", "Weekly Limit", "weekly", 0.90, resetUtc.AddDays(5), null)
        };
        return new QuotaSnapshot(capturedAtUtc, null, [new QuotaGroup("Gemini Models", null, buckets)]);
    }
}
