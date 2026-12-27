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

        JsonException? lastJsonError = null;
        foreach (var jsonSlice in ExtractJsonCandidates(rawOutput))
        {
            try
            {
                using var doc = JsonDocument.Parse(jsonSlice);
                var root = doc.RootElement;
                if (root.ValueKind != JsonValueKind.Object)
                {
                    continue;
                }

                if (TryGetStringProperty(root, "status", out var statusText) &&
                    !string.IsNullOrEmpty(statusText) &&
                    !string.Equals(statusText, "SUCCESS", StringComparison.OrdinalIgnoreCase))
                {
                    TryGetStringProperty(root, "response", out var responseErr);

                    if (!string.IsNullOrWhiteSpace(responseErr) && ContainsAuthFailure(responseErr))
                    {
                        return QuotaParseResult.Failure("Not signed in to Antigravity. Run 'agy login' in a terminal, then click Retry.");
                    }

                    return QuotaParseResult.Failure(string.IsNullOrWhiteSpace(responseErr)
                        ? $"agy usage returned status '{statusText}'."
                        : responseErr.Trim());
                }

                if (TryGetObjectProperty(root, "command", out var cmdProp) &&
                    TryGetObjectProperty(cmdProp, "data", out var dataProp) &&
                    dataProp.TryGetProperty("groups", out var groupsProp) &&
                    groupsProp.ValueKind == JsonValueKind.Array)
                {
                    TryGetStringProperty(dataProp, "description", out var summaryDescription);

                    var groups = ParseGroupsFromJson(groupsProp, out var bucketError);
                    if (bucketError is not null)
                    {
                        return QuotaParseResult.Failure(bucketError);
                    }

                    if (groups.Count == 0 || groups.All(g => g.Buckets.Count == 0))
                    {
                        return QuotaParseResult.Failure("No valid quota buckets found in agy usage output.");
                    }

                    return QuotaParseResult.Success(new QuotaSnapshot(capturedAtUtc, summaryDescription, groups));
                }

                if (TryGetStringProperty(root, "response", out var tsvText) &&
                    !string.IsNullOrWhiteSpace(tsvText))
                {
                    var tsvGroups = ParseGroupsFromTsv(tsvText);
                    if (tsvGroups.Count > 0)
                    {
                        return QuotaParseResult.Success(new QuotaSnapshot(capturedAtUtc, null, tsvGroups));
                    }
                }
            }
            catch (JsonException ex)
            {
                lastJsonError = ex;
            }
        }

        if (ContainsAuthFailure(rawOutput))
        {
            return QuotaParseResult.Failure("Not signed in to Antigravity. Run 'agy login' in a terminal, then click Retry.");
        }

        var fallbackGroups = ParseGroupsFromTsv(rawOutput);
        if (fallbackGroups.Count > 0)
        {
            return QuotaParseResult.Success(new QuotaSnapshot(capturedAtUtc, null, fallbackGroups));
        }

        if (lastJsonError is not null)
        {
            return QuotaParseResult.Failure($"Failed to parse agy usage JSON: {lastJsonError.Message}");
        }

        return QuotaParseResult.Failure("Unexpected output format from agy usage.");
    }

    private static List<QuotaGroup> ParseGroupsFromJson(JsonElement groupsProp, out string? error)
    {
        error = null;
        var groups = new List<QuotaGroup>();

        foreach (var groupEl in groupsProp.EnumerateArray())
        {
            if (groupEl.ValueKind != JsonValueKind.Object)
            {
                continue;
            }

            var groupName = TryGetStringProperty(groupEl, "name", out var gName) && !string.IsNullOrWhiteSpace(gName)
                ? gName
                : "Unknown Group";
            TryGetStringProperty(groupEl, "description", out var groupDesc);
            var buckets = new List<QuotaBucket>();

            if (groupEl.TryGetProperty("buckets", out var bucketsProp) && bucketsProp.ValueKind == JsonValueKind.Array)
            {
                foreach (var bucketEl in bucketsProp.EnumerateArray())
                {
                    if (bucketEl.ValueKind != JsonValueKind.Object)
                    {
                        continue;
                    }

                    var id = TryGetStringProperty(bucketEl, "id", out var bId) && !string.IsNullOrWhiteSpace(bId)
                        ? bId
                        : Guid.NewGuid().ToString("N");
                    var name = TryGetStringProperty(bucketEl, "name", out var bName) && !string.IsNullOrWhiteSpace(bName)
                        ? bName
                        : "Limit";
                    var window = TryGetStringProperty(bucketEl, "window", out var bWin) && bWin is not null
                        ? bWin
                        : string.Empty;
                    TryGetStringProperty(bucketEl, "description", out var desc);

                    if (!bucketEl.TryGetProperty("remaining_fraction", out var fracProp) ||
                        fracProp.ValueKind != JsonValueKind.Number ||
                        !fracProp.TryGetDouble(out var parsedFrac) ||
                        !double.IsFinite(parsedFrac))
                    {
                        error = $"Bucket '{name}' is missing a valid remaining_fraction.";
                        return [];
                    }

                    var fraction = Math.Clamp(parsedFrac, 0.0, 1.0);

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

            if (!double.TryParse(pctText, NumberStyles.Float, CultureInfo.InvariantCulture, out var pct) ||
                !double.IsFinite(pct))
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

    private static List<string> ExtractJsonCandidates(string raw)
    {
        var candidates = new List<string>();
        var trimmed = raw.Trim();
        if (trimmed.StartsWith('{') && trimmed.EndsWith('}'))
        {
            candidates.Add(trimmed);
        }

        var lines = raw.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries);
        foreach (var line in lines)
        {
            var lineTrimmed = line.Trim();
            if (lineTrimmed.StartsWith('{') && lineTrimmed.EndsWith('}') &&
                (lineTrimmed.Contains("\"status\"", StringComparison.Ordinal) ||
                 lineTrimmed.Contains("\"command\"", StringComparison.Ordinal)))
            {
                if (!candidates.Contains(lineTrimmed, StringComparer.Ordinal))
                {
                    candidates.Add(lineTrimmed);
                }
            }
        }

        foreach (var obj in ScanBalancedJsonObjects(raw))
        {
            if ((obj.Contains("\"status\"", StringComparison.Ordinal) ||
                 obj.Contains("\"command\"", StringComparison.Ordinal)) &&
                !candidates.Contains(obj, StringComparer.Ordinal))
            {
                candidates.Add(obj);
            }
        }

        // Fallback if text had braces without expected keys so invalid JSON error is surfaced cleanly.
        if (candidates.Count == 0)
        {
            foreach (var obj in ScanBalancedJsonObjects(raw))
            {
                candidates.Add(obj);
            }
        }

        if (candidates.Count == 0)
        {
            var start = raw.IndexOf('{');
            if (start >= 0)
            {
                candidates.Add(raw[start..].Trim());
            }
        }

        return candidates;
    }

    private static IEnumerable<string> ScanBalancedJsonObjects(string raw)
    {
        var depth = 0;
        var start = -1;
        var inString = false;
        var escaped = false;

        for (var i = 0; i < raw.Length; i++)
        {
            var ch = raw[i];
            if (inString)
            {
                if (escaped)
                {
                    escaped = false;
                }
                else if (ch == '\\')
                {
                    escaped = true;
                }
                else if (ch == '"')
                {
                    inString = false;
                }
                continue;
            }

            if (ch == '"')
            {
                if (depth > 0)
                {
                    inString = true;
                }
            }
            else if (ch == '{')
            {
                if (depth == 0)
                {
                    start = i;
                }
                depth++;
            }
            else if (ch == '}' && depth > 0)
            {
                depth--;
                if (depth == 0 && start >= 0)
                {
                    yield return raw.Substring(start, i - start + 1);
                    start = -1;
                }
            }
        }
    }

    private static bool TryGetStringProperty(JsonElement obj, string propertyName, out string? value)
    {
        value = null;
        if (obj.ValueKind == JsonValueKind.Object &&
            obj.TryGetProperty(propertyName, out var prop) &&
            prop.ValueKind == JsonValueKind.String)
        {
            value = prop.GetString();
            return true;
        }

        return false;
    }

    private static bool TryGetObjectProperty(JsonElement obj, string propertyName, out JsonElement value)
    {
        value = default;
        if (obj.ValueKind == JsonValueKind.Object &&
            obj.TryGetProperty(propertyName, out var prop) &&
            prop.ValueKind == JsonValueKind.Object)
        {
            value = prop;
            return true;
        }

        return false;
    }

    private static bool ContainsAuthFailure(string text)
    {
        return text.Contains("not logged in", StringComparison.OrdinalIgnoreCase)
            || text.Contains("not authenticated", StringComparison.OrdinalIgnoreCase)
            || text.Contains("agy login", StringComparison.OrdinalIgnoreCase)
            || text.Contains("please sign in", StringComparison.OrdinalIgnoreCase);
    }
}
