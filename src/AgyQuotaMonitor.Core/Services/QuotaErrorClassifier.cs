using System.Text;
using AgyQuotaMonitor.Core.Models;
using AgyQuotaMonitor.Core.Parsing;

namespace AgyQuotaMonitor.Core.Services;

public static class QuotaErrorClassifier
{
    private const int MaxTechnicalDetailLength = 600;

    public static QuotaErrorInfo CreateOffline(string? detail = null) =>
        new(
            Kind: QuotaErrorKind.Offline,
            Title: "No internet connection",
            Summary: "Your device appears to be offline.",
            Guidance: "Reconnect to the internet — quota will refresh automatically.",
            TechnicalDetails: string.IsNullOrWhiteSpace(detail)
                ? "No active network interface with a default gateway was detected."
                : Truncate(StripAnsiAndTrim(detail), MaxTechnicalDetailLength),
            ShortPillText: "Offline",
            IsTransient: true);

    public static QuotaErrorInfo ClassifyCliFailure(
        AgyCliResult result,
        bool isNetworkAvailable = true,
        bool isDesktopAppDetected = false)
    {
        var combined = BuildCombinedDetails(result.ErrorMessage, result.StandardError, result.StandardOutput);
        var concise = FirstNonEmpty(
            StripAnsiAndTrim(result.ErrorMessage),
            StripAnsiAndTrim(result.StandardError),
            Truncate(StripAnsiAndTrim(result.StandardOutput), 240),
            "Failed to run agy usage.");

        switch (result.ErrorKind)
        {
            case QuotaErrorKind.InvalidCustomPath:
                return CreateInvalidCustomPath(combined);
            case QuotaErrorKind.CliNotInstalled:
                return CreateCliNotInstalled(combined, isDesktopAppDetected);
            case QuotaErrorKind.ProcessLaunchFailed:
                return CreateProcessLaunchFailed(concise, combined);
            case QuotaErrorKind.Cancelled:
                return new QuotaErrorInfo(
                    QuotaErrorKind.Cancelled,
                    "Refresh cancelled",
                    "Quota check was cancelled.",
                    "Click Retry Now to check quota again.",
                    combined,
                    "Quota !",
                    IsTransient: true);
            case QuotaErrorKind.Timeout:
                return isNetworkAvailable
                    ? CreateTimeout(combined)
                    : CreateOffline(combined);
            case QuotaErrorKind.Offline:
                return CreateOffline(combined);
            case QuotaErrorKind.AuthRequired:
                return CreateAuthRequired(combined);
            case QuotaErrorKind.RateLimited:
                return CreateRateLimited(combined);
            case QuotaErrorKind.ServerUnavailable:
                return CreateServerUnavailable(combined);
            case QuotaErrorKind.ParseError:
                return CreateParseError(concise, combined);
        }

        var classified = ClassifyByText(combined, isNetworkAvailable, isDesktopAppDetected);
        if (classified is not null)
        {
            return classified;
        }

        return new QuotaErrorInfo(
            QuotaErrorKind.Unknown,
            "Unable to check quota",
            Truncate(concise, 240),
            "Click Retry Now or copy details for troubleshooting.",
            combined,
            "Quota !",
            IsTransient: true);
    }

    public static QuotaErrorInfo ClassifyParseFailure(
        QuotaParseResult parseResult,
        AgyCliResult? cliResult = null,
        bool isNetworkAvailable = true)
    {
        var parseMessage = StripAnsiAndTrim(parseResult.ErrorMessage);
        var combined = BuildCombinedDetails(
            parseResult.ErrorMessage,
            cliResult?.StandardError,
            cliResult?.StandardOutput);

        var classified = ClassifyByText(combined, isNetworkAvailable, isDesktopAppDetected: false);
        if (classified is not null)
        {
            return classified;
        }

        return CreateParseError(
            string.IsNullOrWhiteSpace(parseMessage) ? "Unable to parse quota output." : parseMessage,
            combined);
    }

    internal static string StripAnsiAndTrim(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return string.Empty;
        }

        var sb = new StringBuilder(text.Length);
        var i = 0;
        while (i < text.Length)
        {
            var ch = text[i];
            if (ch == '\x1B' && i + 1 < text.Length && text[i + 1] == '[')
            {
                i += 2;
                while (i < text.Length)
                {
                    var code = text[i++];
                    if ((code >= 'A' && code <= 'Z') || (code >= 'a' && code <= 'z'))
                    {
                        break;
                    }
                }
                continue;
            }

            if (ch != '\r')
            {
                sb.Append(ch);
            }
            i++;
        }

        return sb.ToString().Trim();
    }

    private static QuotaErrorInfo? ClassifyByText(
        string combined,
        bool isNetworkAvailable,
        bool isDesktopAppDetected = false)
    {
        if (string.IsNullOrWhiteSpace(combined))
        {
            return isNetworkAvailable ? null : CreateOffline();
        }

        if (ContainsAny(combined, "CustomAgyPath"))
        {
            return CreateInvalidCustomPath(combined);
        }

        if (ContainsAny(
            combined,
            "agy.exe not found",
            "not recognized as an internal or external command",
            "cannot find the file specified",
            "win32 error 2",
            "enoent"))
        {
            return CreateCliNotInstalled(combined, isDesktopAppDetected);
        }

        if (ContainsAny(
            combined,
            "unable to launch",
            "failed to start",
            "unable to assign",
            "unable to resume",
            "access is denied"))
        {
            return CreateProcessLaunchFailed(Truncate(combined, 240), combined);
        }

        if (ContainsAny(
            combined,
            "not logged in",
            "not authenticated",
            "agy login",
            "please sign in",
            "unauthenticated",
            "unauthorized",
            "invalid_grant",
            "token expired",
            "session expired",
            "credentials expired",
            "re-authenticate",
            "login required") ||
            ContainsStatusCode(combined, "401"))
        {
            return CreateAuthRequired(combined);
        }

        if (ContainsAny(
            combined,
            "too many requests",
            "rate limit",
            "rate_limit",
            "resource_exhausted",
            "retry-after") ||
            ContainsStatusCode(combined, "429"))
        {
            return CreateRateLimited(combined);
        }

        if (ContainsAny(
            combined,
            "timed out",
            "timeout",
            "deadline_exceeded",
            "deadline exceeded",
            "etimedout"))
        {
            return isNetworkAvailable ? CreateTimeout(combined) : CreateOffline(combined);
        }

        if (!isNetworkAvailable ||
            ContainsAny(
                combined,
                "no internet",
                "offline",
                "network is unreachable",
                "network unreachable",
                "enetunreach",
                "ehostunreach",
                "enetdown",
                "no route to host",
                "no such host",
                "name or service not known",
                "temporary failure in name resolution",
                "getaddrinfo",
                "enotfound",
                "eai_again",
                "dial tcp: lookup",
                "could not resolve host",
                "failed to resolve",
                "wsahost_not_found",
                "internet connection"))
        {
            return CreateOffline(combined);
        }

        if (ContainsAny(
                combined,
                "internal server error",
                "bad gateway",
                "service unavailable",
                "gateway timeout",
                "server error",
                "overloaded",
                "temporarily unavailable",
                "under maintenance",
                "maintenance",
                "server down",
                "server is down",
                "connection refused",
                "econnrefused",
                "connection reset",
                "econnreset",
                "broken pipe",
                "tls handshake",
                "certificate",
                "could not connect",
                "failed to connect",
                "connectex",
                "code = unavailable",
                "status = unavailable",
                "upstream",
                "bad response",
                "<!doctype html",
                "<html") ||
            ContainsStatusCode(combined, "500") ||
            ContainsStatusCode(combined, "502") ||
            ContainsStatusCode(combined, "503") ||
            ContainsStatusCode(combined, "504") ||
            ContainsStatusCode(combined, "520") ||
            ContainsStatusCode(combined, "521") ||
            ContainsStatusCode(combined, "522") ||
            ContainsStatusCode(combined, "523") ||
            ContainsStatusCode(combined, "524"))
        {
            return CreateServerUnavailable(combined);
        }

        return null;
    }

    private static QuotaErrorInfo CreateInvalidCustomPath(string details) =>
        new(
            QuotaErrorKind.InvalidCustomPath,
            "Invalid agy.exe path",
            "CustomAgyPath must point to an existing agy.exe executable.",
            "Update or clear CustomAgyPath in settings.json, then retry.",
            details,
            "Bad path",
            IsTransient: false);

    private static QuotaErrorInfo CreateCliNotInstalled(string details, bool isDesktopAppDetected = false) =>
        isDesktopAppDetected
            ? new QuotaErrorInfo(
                QuotaErrorKind.CliNotInstalled,
                "Antigravity CLI needed (one-time setup)",
                "Antigravity Desktop App was found, but the official agy CLI is required to read your quota privately without accessing app credentials.",
                "Install the agy CLI once and sign in with the same Google account — your shared quota will appear automatically.",
                details,
                "No CLI",
                IsTransient: false,
                RecommendedAction: QuotaErrorActionKind.InstallCli,
                IsDesktopAppDetected: true)
            : new QuotaErrorInfo(
                QuotaErrorKind.CliNotInstalled,
                "Antigravity CLI not found",
                "agy.exe could not be found on this PC.",
                "Install Antigravity CLI and ensure it is on PATH or in %LOCALAPPDATA%\\agy\\bin\\agy.exe.",
                details,
                "No CLI",
                IsTransient: false,
                RecommendedAction: QuotaErrorActionKind.InstallCli,
                IsDesktopAppDetected: false);

    private static QuotaErrorInfo CreateProcessLaunchFailed(string summary, string details) =>
        new(
            QuotaErrorKind.ProcessLaunchFailed,
            "Could not launch agy.exe",
            Truncate(summary, 240),
            "Verify agy.exe is accessible and not blocked by security software, then retry.",
            details,
            "Launch !",
            IsTransient: false);

    private static QuotaErrorInfo CreateAuthRequired(string details) =>
        new(
            QuotaErrorKind.AuthRequired,
            "Sign in required",
            "Not signed in to Antigravity. Run 'agy login' in a terminal, then click Retry.",
            "Run 'agy login' in a terminal, then click Retry Now.",
            details,
            "Sign in",
            IsTransient: false,
            RecommendedAction: QuotaErrorActionKind.SignInHelp);

    private static QuotaErrorInfo CreateRateLimited(string details) =>
        new(
            QuotaErrorKind.RateLimited,
            "Too many requests",
            "Antigravity temporarily rate-limited quota checks.",
            "Polling will slow down automatically and retry shortly.",
            details,
            "Limit !",
            IsTransient: true);

    private static QuotaErrorInfo CreateTimeout(string details) =>
        new(
            QuotaErrorKind.Timeout,
            "Request timed out",
            "agy usage timed out before the server responded.",
            "Check your connection or Antigravity service status, then retry.",
            details,
            "Timeout",
            IsTransient: true);

    private static QuotaErrorInfo CreateServerUnavailable(string details) =>
        new(
            QuotaErrorKind.ServerUnavailable,
            "Antigravity service unavailable",
            "The Antigravity server could not be reached or returned a server error.",
            "This is usually temporary. Quota Monitor will keep retrying automatically.",
            details,
            "Server !",
            IsTransient: true);

    private static QuotaErrorInfo CreateParseError(string summary, string details) =>
        new(
            QuotaErrorKind.ParseError,
            "Unexpected CLI output",
            Truncate(summary, 240),
            "Updating the Antigravity CLI or Quota Monitor may resolve this.",
            details,
            "Quota !",
            IsTransient: false);

    private static string BuildCombinedDetails(string? primary, string? stderr, string? stdout)
    {
        var parts = new List<string>(3);
        AddUnique(parts, StripAnsiAndTrim(primary));
        AddUnique(parts, StripAnsiAndTrim(stderr));
        AddUnique(parts, Truncate(StripAnsiAndTrim(stdout), MaxTechnicalDetailLength));

        return Truncate(string.Join("\n", parts), MaxTechnicalDetailLength);
    }

    private static void AddUnique(List<string> parts, string value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return;
        }

        if (!parts.Any(existing => existing.Contains(value, StringComparison.OrdinalIgnoreCase)))
        {
            parts.Add(value);
        }
    }

    private static string FirstNonEmpty(params string[] values)
    {
        foreach (var value in values)
        {
            if (!string.IsNullOrWhiteSpace(value))
            {
                return value;
            }
        }

        return string.Empty;
    }

    private static bool ContainsAny(string text, params string[] terms)
    {
        foreach (var term in terms)
        {
            if (text.Contains(term, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    private static bool ContainsStatusCode(string text, string code)
    {
        var index = 0;
        while ((index = text.IndexOf(code, index, StringComparison.Ordinal)) >= 0)
        {
            var beforeOk = index == 0 || !char.IsDigit(text[index - 1]);
            var afterIndex = index + code.Length;
            var afterOk = afterIndex >= text.Length || !char.IsDigit(text[afterIndex]);
            if (beforeOk && afterOk)
            {
                return true;
            }

            index = afterIndex;
        }

        return false;
    }

    private static string Truncate(string text, int maxLength)
    {
        if (string.IsNullOrEmpty(text) || text.Length <= maxLength)
        {
            return text;
        }

        return text[..(maxLength - 3)] + "...";
    }
}
