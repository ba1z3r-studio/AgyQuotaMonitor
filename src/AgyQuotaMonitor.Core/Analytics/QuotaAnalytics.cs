using AgyQuotaMonitor.Core.Formatting;
using AgyQuotaMonitor.Core.Models;
using AgyQuotaMonitor.Core.Services;

namespace AgyQuotaMonitor.Core.Analytics;

public enum QuotaPaceStatus
{
    Unknown,
    Ahead,
    OnTrack,
    BurningFast,
    DepletingBeforeReset
}

public sealed record QuotaPaceAnalysis(
    QuotaPaceStatus Status,
    double? BurnRatePercentPerHour,
    TimeSpan? EstimatedTimeToDepletion,
    double? ExpectedRemainingPercent,
    string? SummaryText,
    IReadOnlyList<double> SparklineValues);

public static class QuotaAnalytics
{
    private const int MaxSparklinePoints = 24;
    private static readonly TimeSpan MinBurnSpan = TimeSpan.FromMinutes(5);

    public static QuotaPaceAnalysis AnalyzeBucket(
        QuotaBucket bucket,
        IReadOnlyList<QuotaHistoryPoint> history,
        DateTimeOffset nowUtc)
    {
        var windowDuration = GetWindowDuration(bucket.Window);
        var windowPoints = FilterWindowPoints(bucket, history, nowUtc, windowDuration);
        var sparkline = BuildSparkline(windowPoints);

        double? burnRatePerHour = null;
        TimeSpan? etaToDepletion = null;

        if (windowPoints.Count >= 2)
        {
            var lookback = GetBurnLookbackDuration(bucket.Window);
            List<QuotaHistoryPoint> burnPoints = windowPoints;
            if (lookback.HasValue)
            {
                var cutoff = nowUtc - lookback.Value;
                var recentPoints = windowPoints.Where(p => p.CapturedAtUtc >= cutoff).ToList();
                if (recentPoints.Count >= 2 && (recentPoints[^1].CapturedAtUtc - recentPoints[0].CapturedAtUtc) >= MinBurnSpan)
                {
                    burnPoints = recentPoints;
                }
            }

            var first = burnPoints[0];
            var last = burnPoints[^1];
            var span = last.CapturedAtUtc - first.CapturedAtUtc;
            var drop = first.RemainingPercent - last.RemainingPercent;

            if (span >= MinBurnSpan && drop > 0)
            {
                burnRatePerHour = Math.Clamp(drop / span.TotalHours, 0.0, 1000.0);
                if (burnRatePerHour.Value > 0.1 && bucket.RemainingPercent > 0)
                {
                    var hoursLeft = bucket.RemainingPercent / burnRatePerHour.Value;
                    etaToDepletion = TimeSpan.FromHours(Math.Min(hoursLeft, 24.0 * 30.0));
                }
            }
        }

        double? expectedRemaining = null;
        if (windowDuration.HasValue && bucket.ResetTimeUtc.HasValue && bucket.ResetTimeUtc.Value > nowUtc)
        {
            var timeLeft = bucket.ResetTimeUtc.Value - nowUtc;
            var expected = (timeLeft.TotalSeconds / windowDuration.Value.TotalSeconds) * 100.0;
            expectedRemaining = Math.Clamp(expected, 0.0, 100.0);
        }

        var (status, summary) = ClassifyPace(bucket, etaToDepletion, expectedRemaining, nowUtc);
        return new QuotaPaceAnalysis(
            status,
            burnRatePerHour,
            etaToDepletion,
            expectedRemaining,
            summary,
            sparkline);
    }

    private static (QuotaPaceStatus Status, string? Summary) ClassifyPace(
        QuotaBucket bucket,
        TimeSpan? etaToDepletion,
        double? expectedRemaining,
        DateTimeOffset nowUtc)
    {
        if (bucket.RemainingPercent <= 0)
        {
            return (QuotaPaceStatus.DepletingBeforeReset, "Depleted");
        }

        if (etaToDepletion.HasValue &&
            bucket.ResetTimeUtc.HasValue &&
            nowUtc + etaToDepletion.Value < bucket.ResetTimeUtc.Value - TimeSpan.FromMinutes(5))
        {
            var etaText = QuotaFormatter.FormatRunwayDuration(etaToDepletion.Value);
            return (QuotaPaceStatus.DepletingBeforeReset, $"{etaText} left (before reset)");
        }

        if (expectedRemaining.HasValue)
        {
            if (bucket.RemainingPercent < expectedRemaining.Value - 12.0)
            {
                return (QuotaPaceStatus.BurningFast, "Burning fast");
            }

            if (bucket.RemainingPercent > expectedRemaining.Value + 10.0 && bucket.RemainingPercent < 100)
            {
                return (QuotaPaceStatus.Ahead, "Ahead of pace");
            }

            if (bucket.RemainingPercent < 100)
            {
                return (QuotaPaceStatus.OnTrack, "On pace");
            }
        }

        return (QuotaPaceStatus.Unknown, null);
    }

    private static List<QuotaHistoryPoint> FilterWindowPoints(
        QuotaBucket bucket,
        IReadOnlyList<QuotaHistoryPoint> history,
        DateTimeOffset nowUtc,
        TimeSpan? windowDuration)
    {
        var fallbackCutoff = nowUtc - (windowDuration ?? TimeSpan.FromHours(5));
        var points = new List<QuotaHistoryPoint>(history.Count + 1);

        foreach (var point in history)
        {
            var inWindow = bucket.ResetTimeUtc.HasValue && point.ResetTimeUtc.HasValue
                ? AdaptiveCadencePolicy.IsSameWindow(point.ResetTimeUtc, bucket.ResetTimeUtc)
                : point.CapturedAtUtc >= fallbackCutoff;

            if (inWindow)
            {
                points.Add(point);
            }
        }

        points.Sort((a, b) => a.CapturedAtUtc.CompareTo(b.CapturedAtUtc));

        if (points.Count == 0 || points[^1].CapturedAtUtc < nowUtc - TimeSpan.FromSeconds(5))
        {
            points.Add(new QuotaHistoryPoint(nowUtc, bucket.RemainingPercent, bucket.ResetTimeUtc));
        }

        return points;
    }

    private static List<double> BuildSparkline(List<QuotaHistoryPoint> points)
    {
        if (points.Count < 2)
        {
            return [];
        }

        if (points.Count <= MaxSparklinePoints)
        {
            return points.Select(p => Math.Clamp(p.RemainingPercent / 100.0, 0.0, 1.0)).ToList();
        }

        var sampled = new List<double>(MaxSparklinePoints);
        for (var i = 0; i < MaxSparklinePoints; i++)
        {
            var idx = (int)Math.Round(i * (points.Count - 1) / (double)(MaxSparklinePoints - 1));
            sampled.Add(Math.Clamp(points[idx].RemainingPercent / 100.0, 0.0, 1.0));
        }

        return sampled;
    }

    private static TimeSpan? GetWindowDuration(string window) => window.ToLowerInvariant() switch
    {
        "5h" => TimeSpan.FromHours(5),
        "weekly" => TimeSpan.FromDays(7),
        _ => null
    };

    private static TimeSpan? GetBurnLookbackDuration(string window) => window.ToLowerInvariant() switch
    {
        "5h" => TimeSpan.FromMinutes(60),
        "weekly" => TimeSpan.FromHours(24),
        _ => null
    };
}
