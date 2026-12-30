using System.Text.Json;
using System.Text.Json.Serialization;
using AgyQuotaMonitor.Core.Analytics;
using AgyQuotaMonitor.Core.Models;

namespace AgyQuotaMonitor.Core.Services;

public sealed class StatusJsonExporter
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    private readonly string _statusPath;
    private readonly object _writeLock = new();

    public StatusJsonExporter(string? baseDirectory = null)
    {
        var dir = string.IsNullOrWhiteSpace(baseDirectory)
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AgyQuotaMonitor")
            : baseDirectory;

        Directory.CreateDirectory(dir);
        _statusPath = Path.Combine(dir, "status.json");
    }

    public void Export(
        QuotaSnapshot? snapshot,
        QuotaHistoryStore historyStore,
        string appVersion,
        bool isStale,
        string? error,
        DateTimeOffset nowUtc,
        QuotaErrorInfo? errorInfo = null)
    {
        try
        {
            var lowestFiveHour = snapshot?.GetLowestFiveHourBucket();
            var groups = new List<StatusGroupExport>();

            if (snapshot is not null)
            {
                foreach (var group in snapshot.Groups)
                {
                    var buckets = new List<StatusBucketExport>(group.Buckets.Count);
                    foreach (var bucket in group.Buckets)
                    {
                        var history = historyStore.GetBucketHistory(bucket.Id);
                        var analysis = QuotaAnalytics.AnalyzeBucket(bucket, history, nowUtc);
                        int? runwayMinutes = analysis.EstimatedTimeToDepletion.HasValue
                            ? (int)Math.Max(0, Math.Round(analysis.EstimatedTimeToDepletion.Value.TotalMinutes))
                            : null;

                        buckets.Add(new StatusBucketExport(
                            bucket.Id,
                            bucket.Window,
                            bucket.RemainingPercent,
                            bucket.UsedPercent,
                            bucket.HealthStatus.ToString().ToLowerInvariant(),
                            bucket.ResetTimeUtc,
                            analysis.BurnRatePercentPerHour.HasValue ? Math.Round(analysis.BurnRatePercentPerHour.Value, 1) : null,
                            runwayMinutes,
                            analysis.Status.ToString()));
                    }

                    groups.Add(new StatusGroupExport(group.Name, buckets));
                }
            }

            var hasError = (errorInfo is not null && errorInfo.Kind != QuotaErrorKind.None) || !string.IsNullOrWhiteSpace(error);
            var status = errorInfo?.Kind == QuotaErrorKind.Offline
                ? "offline"
                : isStale && snapshot is not null
                    ? "stale"
                    : hasError
                        ? "error"
                        : "ok";
            var errorKind = errorInfo is { Kind: not QuotaErrorKind.None } ? errorInfo.MachineCode : null;

            var payload = new StatusExportPayload(
                SchemaVersion: 1,
                AppVersion: appVersion,
                Status: status,
                CapturedAtUtc: snapshot?.CapturedAtUtc,
                IsStale: isStale,
                ErrorKind: errorKind,
                Error: string.IsNullOrWhiteSpace(error) ? null : error,
                LowestFiveHourRemainingPercent: lowestFiveHour?.RemainingPercent,
                LowestFiveHourUsedPercent: lowestFiveHour?.UsedPercent,
                Groups: groups);

            var json = JsonSerializer.Serialize(payload, JsonOptions);
            lock (_writeLock)
            {
                AtomicFileWriter.WriteAllTextAtomic(_statusPath, json);
            }
        }
        catch
        {
            // Status export failures should never interrupt monitoring
        }
    }

    private sealed record StatusExportPayload(
        int SchemaVersion,
        string AppVersion,
        string Status,
        DateTimeOffset? CapturedAtUtc,
        bool IsStale,
        string? ErrorKind,
        string? Error,
        int? LowestFiveHourRemainingPercent,
        int? LowestFiveHourUsedPercent,
        IReadOnlyList<StatusGroupExport> Groups);

    private sealed record StatusGroupExport(
        string Name,
        IReadOnlyList<StatusBucketExport> Buckets);

    private sealed record StatusBucketExport(
        string Id,
        string Window,
        int RemainingPercent,
        int UsedPercent,
        string Health,
        DateTimeOffset? ResetTimeUtc,
        double? BurnRatePercentPerHour,
        int? EstimatedRunwayMinutes,
        string PaceStatus);
}
