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

    public static TimeSpan ComputeErrorBackoff(
        QuotaErrorKind errorKind,
        int consecutiveFailures,
        bool isOnBattery)
    {
        var failures = Math.Max(1, consecutiveFailures);

        return errorKind switch
        {
            QuotaErrorKind.Offline => isOnBattery
                ? TimeSpan.FromMinutes(10)
                : (failures == 1 ? TimeSpan.FromMinutes(2) : TimeSpan.FromMinutes(5)),

            QuotaErrorKind.RateLimited => failures switch
            {
                1 => TimeSpan.FromMinutes(5),
                2 => TimeSpan.FromMinutes(10),
                3 => TimeSpan.FromMinutes(15),
                _ => TimeSpan.FromMinutes(30)
            },

            QuotaErrorKind.CliNotInstalled or
            QuotaErrorKind.InvalidCustomPath or
            QuotaErrorKind.AuthRequired or
            QuotaErrorKind.ProcessLaunchFailed or
            QuotaErrorKind.ParseError => isOnBattery
                ? (failures == 1 ? TimeSpan.FromMinutes(10) : TimeSpan.FromMinutes(30))
                : (failures == 1 ? TimeSpan.FromMinutes(5) : TimeSpan.FromMinutes(15)),

            _ => isOnBattery
                ? failures switch
                {
                    1 => TimeSpan.FromMinutes(5),
                    2 => TimeSpan.FromMinutes(10),
                    3 => TimeSpan.FromMinutes(20),
                    _ => TimeSpan.FromMinutes(30)
                }
                : failures switch
                {
                    1 => TimeSpan.FromMinutes(1),
                    2 => TimeSpan.FromMinutes(2),
                    3 => TimeSpan.FromMinutes(5),
                    4 => TimeSpan.FromMinutes(10),
                    _ => TimeSpan.FromMinutes(15)
                }
        };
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
