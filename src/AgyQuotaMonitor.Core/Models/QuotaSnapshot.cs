namespace AgyQuotaMonitor.Core.Models;

public enum QuotaHealthStatus
{
    Healthy,
    Low,
    Critical
}

public sealed record QuotaBucket(
    string Id,
    string Name,
    string Window,
    double RemainingFraction,
    DateTimeOffset? ResetTimeUtc,
    string? Description)
{
    public int RemainingPercent =>
        (int)Math.Clamp(Math.Round(RemainingFraction * 100.0, MidpointRounding.AwayFromZero), 0, 100);

    public int UsedPercent => 100 - RemainingPercent;

    public double UsedFraction => Math.Clamp(1.0 - RemainingFraction, 0.0, 1.0);

    public QuotaHealthStatus HealthStatus => RemainingPercent switch
    {
        < 20 => QuotaHealthStatus.Critical,
        < 50 => QuotaHealthStatus.Low,
        _ => QuotaHealthStatus.Healthy
    };

    public string WindowLabel => Window.ToLowerInvariant() switch
    {
        "5h" => "5-Hour Limit",
        "weekly" => "Weekly Limit",
        _ => Name
    };
}

public sealed record QuotaGroup(
    string Name,
    string? Description,
    IReadOnlyList<QuotaBucket> Buckets);

public sealed record QuotaSnapshot(
    DateTimeOffset CapturedAtUtc,
    string? SummaryDescription,
    IReadOnlyList<QuotaGroup> Groups)
{
    public QuotaBucket? GetLowestFiveHourBucket()
    {
        var fiveHourBuckets = Groups
            .SelectMany(g => g.Buckets)
            .Where(b => string.Equals(b.Window, "5h", StringComparison.OrdinalIgnoreCase))
            .OrderBy(b => b.RemainingFraction)
            .ToList();

        return fiveHourBuckets.Count > 0 ? fiveHourBuckets[0] : GetLowestBucket();
    }

    public QuotaBucket? GetLowestWeeklyBucket()
    {
        return Groups
            .SelectMany(g => g.Buckets)
            .Where(b => string.Equals(b.Window, "weekly", StringComparison.OrdinalIgnoreCase))
            .OrderBy(b => b.RemainingFraction)
            .FirstOrDefault();
    }

    public QuotaBucket? GetLowestBucket()
    {
        return Groups
            .SelectMany(g => g.Buckets)
            .OrderBy(b => b.RemainingFraction)
            .FirstOrDefault();
    }
}
