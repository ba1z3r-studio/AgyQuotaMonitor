namespace AgyQuotaMonitor.Core.Models;

public enum QuotaErrorKind
{
    None = 0,
    Offline,
    CliNotInstalled,
    InvalidCustomPath,
    AuthRequired,
    ServerUnavailable,
    RateLimited,
    Timeout,
    ProcessLaunchFailed,
    ParseError,
    Cancelled,
    Unknown
}

public enum QuotaErrorActionKind
{
    None = 0,
    InstallCli,
    SignInHelp
}

public sealed record QuotaErrorInfo(
    QuotaErrorKind Kind,
    string Title,
    string Summary,
    string Guidance,
    string TechnicalDetails,
    string ShortPillText,
    bool IsTransient,
    QuotaErrorActionKind RecommendedAction = QuotaErrorActionKind.None,
    bool IsDesktopAppDetected = false)
{
    public string MachineCode => Kind switch
    {
        QuotaErrorKind.None => "none",
        QuotaErrorKind.Offline => "offline",
        QuotaErrorKind.CliNotInstalled => "cli_not_installed",
        QuotaErrorKind.InvalidCustomPath => "invalid_custom_path",
        QuotaErrorKind.AuthRequired => "auth_required",
        QuotaErrorKind.ServerUnavailable => "server_unavailable",
        QuotaErrorKind.RateLimited => "rate_limited",
        QuotaErrorKind.Timeout => "timeout",
        QuotaErrorKind.ProcessLaunchFailed => "process_launch_failed",
        QuotaErrorKind.ParseError => "parse_error",
        QuotaErrorKind.Cancelled => "cancelled",
        _ => "unknown"
    };

    public bool IsWarningSeverity =>
        Kind is QuotaErrorKind.Offline or QuotaErrorKind.RateLimited or QuotaErrorKind.Timeout;
}
