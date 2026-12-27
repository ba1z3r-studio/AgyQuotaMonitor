using System.Text.Json;
using AgyQuotaMonitor.Core.Models;

namespace AgyQuotaMonitor.Core.Services;

public sealed class QuotaHistoryStore
{
    private const int CurrentSchemaVersion = 1;
    private const int MaxPointsPerBucket = 500;
    private static readonly TimeSpan RetentionPeriod = TimeSpan.FromDays(7);
    private static readonly TimeSpan PeriodicKeepaliveInterval = TimeSpan.FromMinutes(30);

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true
    };

    private readonly string _historyPath;
    private readonly object _lock = new();
    private QuotaHistoryData _data;

    public QuotaHistoryStore(string? baseDirectory = null)
    {
        var dir = string.IsNullOrWhiteSpace(baseDirectory)
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AgyQuotaMonitor")
            : baseDirectory;

        Directory.CreateDirectory(dir);
        _historyPath = Path.Combine(dir, "history.json");
        _data = LoadFromDisk();
    }

    public void RecordSnapshot(QuotaSnapshot snapshot)
    {
        lock (_lock)
        {
            var cutoff = snapshot.CapturedAtUtc - RetentionPeriod;
            var changed = false;

            foreach (var group in snapshot.Groups)
            {
                foreach (var bucket in group.Buckets)
                {
                    if (!_data.Buckets.TryGetValue(bucket.Id, out var points))
                    {
                        points = [];
                        _data.Buckets[bucket.Id] = points;
                    }

                    var removed = points.RemoveAll(p => p is null || p.CapturedAtUtc < cutoff);
                    if (removed > 0)
                    {
                        changed = true;
                    }

                    var shouldAppend = points.Count == 0 || ShouldAppend(points[^1], bucket, snapshot.CapturedAtUtc);
                    if (shouldAppend)
                    {
                        points.Add(new QuotaHistoryPoint(
                            snapshot.CapturedAtUtc,
                            bucket.RemainingPercent,
                            bucket.ResetTimeUtc));

                        if (points.Count > MaxPointsPerBucket)
                        {
                            points.RemoveRange(0, points.Count - MaxPointsPerBucket);
                        }

                        changed = true;
                    }
                }
            }

            // Sweep retention cutoff across all stored buckets and drop disappeared empty keys.
            List<string>? emptyKeys = null;
            foreach (var kvp in _data.Buckets)
            {
                var removed = kvp.Value.RemoveAll(p => p is null || p.CapturedAtUtc < cutoff);
                if (removed > 0)
                {
                    changed = true;
                }

                if (kvp.Value.Count == 0)
                {
                    emptyKeys ??= [];
                    emptyKeys.Add(kvp.Key);
                }
            }

            if (emptyKeys is not null)
            {
                foreach (var key in emptyKeys)
                {
                    _data.Buckets.Remove(key);
                }
                changed = true;
            }

            if (changed)
            {
                SaveToDisk();
            }
        }
    }

    public IReadOnlyList<QuotaHistoryPoint> GetBucketHistory(string bucketId)
    {
        lock (_lock)
        {
            return _data.Buckets.TryGetValue(bucketId, out var points)
                ? points.ToList()
                : [];
        }
    }

    private static bool ShouldAppend(QuotaHistoryPoint last, QuotaBucket current, DateTimeOffset capturedAtUtc)
    {
        if (Math.Abs(last.RemainingPercent - current.RemainingPercent) >= 1)
        {
            return true;
        }

        if (!AdaptiveCadencePolicy.IsSameWindow(last.ResetTimeUtc, current.ResetTimeUtc))
        {
            return true;
        }

        return capturedAtUtc - last.CapturedAtUtc >= PeriodicKeepaliveInterval;
    }

    private QuotaHistoryData LoadFromDisk()
    {
        try
        {
            if (!File.Exists(_historyPath))
            {
                return CreateEmpty();
            }

            var json = File.ReadAllText(_historyPath);
            var loaded = JsonSerializer.Deserialize<QuotaHistoryData>(json, JsonOptions);
            if (loaded?.Buckets is null)
            {
                return CreateEmpty();
            }

            var sanitized = new Dictionary<string, List<QuotaHistoryPoint>>(StringComparer.OrdinalIgnoreCase);
            foreach (var kvp in loaded.Buckets)
            {
                if (string.IsNullOrWhiteSpace(kvp.Key) || kvp.Value is null)
                {
                    continue;
                }

                var points = kvp.Value.Where(p => p is not null).ToList();
                if (points.Count > 0)
                {
                    sanitized[kvp.Key] = points;
                }
            }

            return new QuotaHistoryData(CurrentSchemaVersion, sanitized);
        }
        catch
        {
            return CreateEmpty();
        }
    }

    private void SaveToDisk()
    {
        try
        {
            var json = JsonSerializer.Serialize(_data, JsonOptions);
            AtomicFileWriter.WriteAllTextAtomic(_historyPath, json);
        }
        catch
        {
            // History write failures should never interrupt monitoring
        }
    }

    private static QuotaHistoryData CreateEmpty() =>
        new(CurrentSchemaVersion, new Dictionary<string, List<QuotaHistoryPoint>>(StringComparer.OrdinalIgnoreCase));
}
