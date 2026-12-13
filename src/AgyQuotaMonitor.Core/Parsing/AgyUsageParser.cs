using System.Globalization;
using System.Text.Json;
using AgyQuotaMonitor.Core.Models;

namespace AgyQuotaMonitor.Core.Parsing;

public sealed record QuotaParseResult(
    bool IsSuccess,
    QuotaSnapshot? Snapshot,
    string? ErrorMessage)
{
    public static QuotaParseResult Success(QuotaSnapshot snapshot) => new(true, snapshot, null);
    public static QuotaParseResult Failure(string error) => new(false, null, error);
}

public static class AgyUsageParser
{
    public static QuotaParseResult Parse(string rawOutput, DateTimeOffset capturedAtUtc)
    {
        if (string.IsNullOrWhiteSpace(rawOutput))
        {
            return QuotaParseResult.Failure("agy usage returned empty output.");
        }

        if (ContainsAuthFailure(rawOutput))
        {
            return QuotaParseResult.Failure("Not signed in to Antigravity. Run 'agy login' in a terminal, then click Retry.");
        }

        var jsonSlice = ExtractJsonObject(rawOutput);
        if (jsonSlice is not null)
        {
            try
            {
                using var doc = JsonDocument.Parse(jsonSlice);
                var root = doc.RootElement;

                if (root.TryGetProperty("status", out var statusProp))
                {
                    var statusText = statusProp.GetString();
                    if (!string.IsNullOrEmpty(statusText) &&
                        !string.Equals(statusText, "SUCCESS", StringComparison.OrdinalIgnoreCase))
                    {
                        var responseErr = root.TryGetProperty("response", out var respProp)
                            ? respProp.GetString()
                            : null;

                        if (!string.IsNullOrWhiteSpace(responseErr) && ContainsAuthFailure(responseErr))
                        {
                            return QuotaParseResult.Failure("Not signed in to Antigravity. Run 'agy login' in a terminal, then click Retry.");
                        }

                        return QuotaParseResult.Failure(string.IsNullOrWhiteSpace(responseErr)
                            ? $"agy usage returned status '{statusText}'."
                            : responseErr.Trim());
                    }
                }

                if (root.TryGetProperty("command", out var cmdProp) &&
                    cmdProp.TryGetProperty("data", out var dataProp) &&
                    dataProp.TryGetProperty("groups", out var groupsProp) &&
                    groupsProp.ValueKind == JsonValueKind.Array)
                {
                    var summaryDescription = dataProp.TryGetProperty("description", out var descProp)
                        ? descProp.GetString()
                        : null;

                    var groups = ParseGroupsFromJson(groupsProp);
                    return QuotaParseResult.Success(new QuotaSnapshot(capturedAtUtc, summaryDescription, groups));
                }

                if (root.TryGetProperty("response", out var tsvRespProp) &&
                    tsvRespProp.ValueKind == JsonValueKind.String)
                {
                    var tsvText = tsvRespProp.GetString();
                    if (!string.IsNullOrWhiteSpace(tsvText))
                    {
                        var tsvGroups = ParseGroupsFromTsv(tsvText);
                        if (tsvGroups.Count > 0)
                        {
                            return QuotaParseResult.Success(new QuotaSnapshot(capturedAtUtc, null, tsvGroups));
                        }
                    }
                }
            }
            catch (JsonException ex)
            {
                return QuotaParseResult.Failure($"Failed to parse agy usage JSON: {ex.Message}");
            }
        }

        var fallbackGroups = ParseGroupsFromTsv(rawOutput);
        if (fallbackGroups.Count > 0)
        {
            return QuotaParseResult.Success(new QuotaSnapshot(capturedAtUtc, null, fallbackGroups));
        }

        return QuotaParseResult.Failure("Unexpected output format from agy usage.");
    }

    private static List<QuotaGroup> ParseGroupsFromJson(JsonElement groupsProp)
    {
        var groups = new List<QuotaGroup>();

        foreach (var groupEl in groupsProp.EnumerateArray())
        {
            var groupName = groupEl.TryGetProperty("name", out var gName) ? gName.GetString() ?? "Unknown Group" : "Unknown Group";
            var groupDesc = groupEl.TryGetProperty("description", out var gDesc) ? gDesc.GetString() : null;
            var buckets = new List<QuotaBucket>();

            if (groupEl.TryGetProperty("buckets", out var bucketsProp) && bucketsProp.ValueKind == JsonValueKind.Array)
            {
                foreach (var bucketEl in bucketsProp.EnumerateArray())
                {
                    var id = bucketEl.TryGetProperty("id", out var bId) ? bId.GetString() ?? Guid.NewGuid().ToString("N") : Guid.NewGuid().ToString("N");
                    var name = bucketEl.TryGetProperty("name", out var bName) ? bName.GetString() ?? "Limit" : "Limit";
                    var window = bucketEl.TryGetProperty("window", out var bWin) ? bWin.GetString() ?? string.Empty : string.Empty;
                    var desc = bucketEl.TryGetProperty("description", out var bDesc) ? bDesc.GetString() : null;

                    double fraction = 0;
                    if (bucketEl.TryGetProperty("remaining_fraction", out var fracProp) && fracProp.TryGetDouble(out var parsedFrac))
                    {
                        fraction = Math.Clamp(parsedFrac, 0.0, 1.0);
                    }

                    DateTimeOffset? resetUtc = null;
                    if (bucketEl.TryGetProperty("reset_time", out var resetProp) && resetProp.ValueKind == JsonValueKind.String)
                    {
                        var resetStr = resetProp.GetString();
                        if (!string.IsNullOrWhiteSpace(resetStr) &&
                            DateTimeOffset.TryParse(resetStr, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var dt))
                        {
                            resetUtc = dt;
                        }
                    }

                    buckets.Add(new QuotaBucket(id, name, window, fraction, resetUtc, desc));
                }
            }

            // Sort 5h window before weekly so the most urgent rolling window appears first
            buckets.Sort((a, b) => GetWindowSortOrder(a.Window).CompareTo(GetWindowSortOrder(b.Window)));
            groups.Add(new QuotaGroup(groupName, groupDesc, buckets));
        }

        return groups;
    }

    private static List<QuotaGroup> ParseGroupsFromTsv(string tsvText)
    {
        var grouped = new Dictionary<string, List<QuotaBucket>>(StringComparer.OrdinalIgnoreCase);
        var lines = tsvText.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries);

        foreach (var line in lines)
        {
            var parts = line.Split('\t');
            if (parts.Length < 3)
            {
                continue;
            }

            var groupName = parts[0].Trim();
            var bucketName = parts[1].Trim();
            var pctText = parts[2].Trim().TrimEnd('%');

            if (!double.TryParse(pctText, NumberStyles.Float, CultureInfo.InvariantCulture, out var pct))
            {
                continue;
            }

            DateTimeOffset? resetUtc = null;
            if (parts.Length >= 4 && !string.IsNullOrWhiteSpace(parts[3]))
            {
                if (DateTimeOffset.TryParse(parts[3].Trim(), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var dt))
                {
                    resetUtc = dt;
                }
            }

            var window = InferWindowFromName(bucketName);
            var id = $"{groupName.ToLowerInvariant().Replace(' ', '-')}-{window}";
            var bucket = new QuotaBucket(id, bucketName, window, Math.Clamp(pct / 100.0, 0.0, 1.0), resetUtc, null);

            if (!grouped.TryGetValue(groupName, out var list))
            {
                list = [];
                grouped[groupName] = list;
            }

            list.Add(bucket);
        }

        var result = new List<QuotaGroup>();
        foreach (var kvp in grouped)
        {
            kvp.Value.Sort((a, b) => GetWindowSortOrder(a.Window).CompareTo(GetWindowSortOrder(b.Window)));
            result.Add(new QuotaGroup(kvp.Key, null, kvp.Value));
        }

        return result;
    }

    private static int GetWindowSortOrder(string window) => window.ToLowerInvariant() switch
    {
        "5h" => 0,
        "weekly" => 1,
        _ => 2
    };

    private static string InferWindowFromName(string name)
    {
        if (name.Contains("Five Hour", StringComparison.OrdinalIgnoreCase) || name.Contains("5-Hour", StringComparison.OrdinalIgnoreCase) || name.Contains("5h", StringComparison.OrdinalIgnoreCase))
        {
            return "5h";
        }

        if (name.Contains("Weekly", StringComparison.OrdinalIgnoreCase))
        {
            return "weekly";
        }

        return name.ToLowerInvariant();
    }

    private static string? ExtractJsonObject(string raw)
    {
        var start = raw.IndexOf('{');
        var end = raw.LastIndexOf('}');
        if (start < 0 || end <= start)
        {
            return null;
        }

        return raw.Substring(start, end - start + 1);
    }

    private static bool ContainsAuthFailure(string text)
    {
        return text.Contains("not logged in", StringComparison.OrdinalIgnoreCase)
            || text.Contains("not authenticated", StringComparison.OrdinalIgnoreCase)
            || text.Contains("agy login", StringComparison.OrdinalIgnoreCase)
            || text.Contains("please sign in", StringComparison.OrdinalIgnoreCase);
    }
}
