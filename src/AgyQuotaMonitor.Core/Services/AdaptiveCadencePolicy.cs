using AgyQuotaMonitor.Core.Models;

namespace AgyQuotaMonitor.Core.Services;

public static class AdaptiveCadencePolicy
{
    public static readonly TimeSpan MinInterval = TimeSpan.FromMinutes(1);
    public static readonly TimeSpan DefaultInterval = TimeSpan.FromMinutes(5);
    public static readonly TimeSpan MaxIdleInterval = TimeSpan.FromMinutes(15);
    public static readonly TimeSpan BatteryMinInterval = TimeSpan.FromMinutes(5);
    public static readonly TimeSpan BatteryMaxInterval = TimeSpan.FromMinutes(30);
    public static readonly TimeSpan BatteryDefaultInterval = TimeSpan.FromMinutes(10);
    public static readonly TimeSpan WindowDriftTolerance = TimeSpan.FromMinutes(15);
    public const int MovementThresholdPercent = 1;

    public static TimeSpan ComputeNextDelay(
        QuotaSnapshot? previous,
        QuotaSnapshot current,
        TimeSpan currentWait,
        bool isOnBattery)
    {
        var floor = isOnBattery ? BatteryMinInterval : MinInterval;
        var ceiling = isOnBattery ? BatteryMaxInterval : MaxIdleInterval;

        if (previous is null)
        {
            return isOnBattery ? BatteryDefaultInterval : DefaultInterval;
        }

        var clampedWait = currentWait < floor
            ? floor
            : currentWait > ceiling ? ceiling : currentWait;

        if (HasQuotaMoved(previous, current))
        {
            var halved = TimeSpan.FromTicks(clampedWait.Ticks / 2);
            return halved < floor ? floor : halved;
        }

        var doubled = TimeSpan.FromTicks(clampedWait.Ticks * 2);
        return doubled > ceiling ? ceiling : doubled;
    }

    internal static bool HasQuotaMoved(QuotaSnapshot previous, QuotaSnapshot current)
    {
        var prevBuckets = new Dictionary<string, QuotaBucket>(StringComparer.OrdinalIgnoreCase);
        foreach (var bucket in previous.Groups.SelectMany(g => g.Buckets))
        {
            if (string.IsNullOrWhiteSpace(bucket.Id))
            {
                continue;
            }

            if (!prevBuckets.TryGetValue(bucket.Id, out var existing) ||
                bucket.RemainingPercent < existing.RemainingPercent)
            {
                prevBuckets[bucket.Id] = bucket;
            }
        }

        foreach (var group in current.Groups)
        {
            foreach (var nowBucket in group.Buckets)
            {
                if (string.IsNullOrWhiteSpace(nowBucket.Id))
                {
                    continue;
                }

                if (!prevBuckets.TryGetValue(nowBucket.Id, out var prevBucket))
                {
                    continue;
                }

                if (!IsSameWindow(prevBucket.ResetTimeUtc, nowBucket.ResetTimeUtc))
                {
                    continue;
                }

                if (prevBucket.RemainingPercent - nowBucket.RemainingPercent >= MovementThresholdPercent)
                {
                    return true;
                }
            }
        }

        return false;
    }

    internal static bool IsSameWindow(DateTimeOffset? a, DateTimeOffset? b)
    {
        return (a, b) switch
        {
            (null, null) => true,
            (DateTimeOffset da, DateTimeOffset db) => (da - db).Duration() <= WindowDriftTolerance,
            _ => false
        };
    }
}
