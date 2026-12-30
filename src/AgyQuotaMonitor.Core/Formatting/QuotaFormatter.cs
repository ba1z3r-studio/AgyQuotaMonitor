using System.Globalization;
using System.Text;
using AgyQuotaMonitor.Core.Models;

namespace AgyQuotaMonitor.Core.Formatting;

public static class QuotaFormatter
{
    public const int MaxTrayTooltipLength = 127;

    public static string FormatResetCountdown(
        DateTimeOffset? resetTimeUtc,
        double remainingFraction,
        DateTimeOffset nowUtc,
        TimeZoneInfo localTimeZone)
    {
        if (resetTimeUtc is null)
        {
            return remainingFraction >= 0.999
                ? "Full (100% available)"
                : "Reset time unavailable";
        }

        var remaining = resetTimeUtc.Value - nowUtc;
        if (remaining <= TimeSpan.Zero)
        {
            return "Resetting soon";
        }

        var localReset = TimeZoneInfo.ConvertTime(resetTimeUtc.Value, localTimeZone);

        if (remaining.TotalHours >= 24)
        {
            var days = (int)remaining.TotalDays;
            var hours = remaining.Hours;
            var dateStr = localReset.ToString("MMM d, h:mm tt", CultureInfo.InvariantCulture);
            return $"Resets in {days}d {hours}h ({dateStr})";
        }

        if (remaining.TotalHours >= 1)
        {
            var hours = (int)remaining.TotalHours;
            var minutes = remaining.Minutes;
            var timeStr = localReset.ToString("h:mm tt", CultureInfo.InvariantCulture);
            return $"Resets in {hours}h {minutes}m ({timeStr})";
        }

        var mins = Math.Max(1, (int)Math.Ceiling(remaining.TotalMinutes));
        if (mins >= 60)
        {
            var timeStr = localReset.ToString("h:mm tt", CultureInfo.InvariantCulture);
            return $"Resets in 1h 0m ({timeStr})";
        }
        var shortTimeStr = localReset.ToString("h:mm tt", CultureInfo.InvariantCulture);
        return $"Resets in {mins}m ({shortTimeStr})";
    }

    public static string FormatRelativeAge(DateTimeOffset capturedAtUtc, DateTimeOffset nowUtc)
    {
        var elapsed = nowUtc - capturedAtUtc;
        if (elapsed.TotalSeconds < 60)
        {
            return "Just now";
        }

        if (elapsed.TotalMinutes < 60)
        {
            return $"{(int)elapsed.TotalMinutes}m ago";
        }

        if (elapsed.TotalHours < 24)
        {
            return $"{(int)elapsed.TotalHours}h {elapsed.Minutes}m ago";
        }

        return $"{(int)elapsed.TotalDays}d ago";
    }

    public static string FormatStatusLabel(QuotaHealthStatus status) => status switch
    {
        QuotaHealthStatus.Critical => "Critical",
        QuotaHealthStatus.Low => "Low",
        _ => "Healthy"
    };

    public static string FormatRunwayDuration(TimeSpan duration)
    {
        if (duration <= TimeSpan.Zero)
        {
            return "<1m";
        }

        if (duration.TotalDays >= 1)
        {
            var days = (int)duration.TotalDays;
            return $"~{days}d {duration.Hours}h";
        }

        if (duration.TotalHours >= 1)
        {
            return $"~{(int)duration.TotalHours}h {duration.Minutes}m";
        }

        var mins = Math.Max(1, (int)Math.Ceiling(duration.TotalMinutes));
        return mins >= 60 ? "~1h 0m" : $"~{mins}m";
    }

    public static string FormatTrayTooltip(
        QuotaSnapshot? snapshot,
        string? errorMessage,
        bool isLoading,
        UsageDisplayMode displayMode = UsageDisplayMode.Remaining,
        QuotaErrorInfo? errorInfo = null)
    {
        if (snapshot is null)
        {
            if (isLoading)
            {
                return "Antigravity Quota\nChecking limits...";
            }

            if (errorInfo is not null && errorInfo.Kind != QuotaErrorKind.None)
            {
                return ClampTooltip($"Antigravity Quota\n{errorInfo.Title}");
            }

            var fallback = string.IsNullOrWhiteSpace(errorMessage)
                ? "Antigravity Quota\nUnavailable"
                : $"Antigravity Quota\nError: {errorMessage}";

            return ClampTooltip(fallback);
        }

        var sb = new StringBuilder();
        sb.Append("Antigravity Quota");
        var suffix = displayMode == UsageDisplayMode.Used ? " used" : string.Empty;

        foreach (var group in snapshot.Groups)
        {
            var shortGroup = ShortenGroupName(group.Name);
            var fiveHour = group.Buckets.FirstOrDefault(b => string.Equals(b.Window, "5h", StringComparison.OrdinalIgnoreCase));
            var weekly = group.Buckets.FirstOrDefault(b => string.Equals(b.Window, "weekly", StringComparison.OrdinalIgnoreCase));

            var parts = new List<string>();
            if (fiveHour is not null)
            {
                var pct = displayMode == UsageDisplayMode.Used ? fiveHour.UsedPercent : fiveHour.RemainingPercent;
                parts.Add($"5h {pct}%{suffix}");
            }
            if (weekly is not null)
            {
                var pct = displayMode == UsageDisplayMode.Used ? weekly.UsedPercent : weekly.RemainingPercent;
                parts.Add($"Wk {pct}%{suffix}");
            }

            if (parts.Count == 0 && group.Buckets.Count > 0)
            {
                foreach (var b in group.Buckets.Take(2))
                {
                    var pct = displayMode == UsageDisplayMode.Used ? b.UsedPercent : b.RemainingPercent;
                    parts.Add($"{pct}%{suffix}");
                }
            }

            if (parts.Count > 0)
            {
                var line = $"\n{shortGroup}: {string.Join(", ", parts)}";
                if (sb.Length + line.Length <= MaxTrayTooltipLength)
                {
                    sb.Append(line);
                }
            }
        }

        if (errorInfo is not null && errorInfo.Kind != QuotaErrorKind.None)
        {
            var trailer = errorInfo.Kind switch
            {
                QuotaErrorKind.Offline => "\nOffline (cached)",
                QuotaErrorKind.CliNotInstalled => "\nCLI not found (cached)",
                QuotaErrorKind.InvalidCustomPath => "\nInvalid CLI path (cached)",
                QuotaErrorKind.AuthRequired => "\nSign in required (cached)",
                QuotaErrorKind.ServerUnavailable => "\nServer unavailable (cached)",
                QuotaErrorKind.RateLimited => "\nRate limited (cached)",
                QuotaErrorKind.Timeout => "\nTimed out (cached)",
                _ => "\nStale (error)"
            };

            if (sb.Length + trailer.Length <= MaxTrayTooltipLength)
            {
                sb.Append(trailer);
            }
        }
        else if (!string.IsNullOrWhiteSpace(errorMessage))
        {
            const string trailer = "\nStale (error)";
            if (sb.Length + trailer.Length <= MaxTrayTooltipLength)
            {
                sb.Append(trailer);
            }
        }

        return ClampTooltip(sb.ToString());
    }

    private static string ShortenGroupName(string name)
    {
        if (name.Contains("Gemini", StringComparison.OrdinalIgnoreCase))
        {
            return "Gemini";
        }

        if (name.Contains("Claude", StringComparison.OrdinalIgnoreCase))
        {
            return "Claude/GPT";
        }

        return name.Length > 16 ? name[..16] : name;
    }

    private static string ClampTooltip(string text)
    {
        if (text.Length <= MaxTrayTooltipLength)
        {
            return text;
        }

        return text[..(MaxTrayTooltipLength - 3)] + "...";
    }
}
