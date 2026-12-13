namespace AgyQuotaMonitor.Core.Models;

public sealed record QuotaHistoryPoint(
    DateTimeOffset CapturedAtUtc,
    int RemainingPercent,
    DateTimeOffset? ResetTimeUtc);

public sealed record QuotaHistoryData(
    int SchemaVersion,
    Dictionary<string, List<QuotaHistoryPoint>> Buckets);
