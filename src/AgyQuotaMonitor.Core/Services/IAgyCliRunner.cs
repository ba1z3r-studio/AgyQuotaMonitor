using AgyQuotaMonitor.Core.Models;

namespace AgyQuotaMonitor.Core.Services;

public sealed record AgyCliResult(
    bool IsSuccess,
    int ExitCode,
    string StandardOutput,
    string StandardError,
    string? ErrorMessage,
    QuotaErrorKind ErrorKind = QuotaErrorKind.None)
{
    public static AgyCliResult Success(int exitCode, string stdout, string stderr) =>
        new(true, exitCode, stdout, stderr, null, QuotaErrorKind.None);

    public static AgyCliResult Failure(
        string errorMessage,
        int exitCode = -1,
        string stdout = "",
        string stderr = "",
        QuotaErrorKind errorKind = QuotaErrorKind.Unknown) =>
        new(false, exitCode, stdout, stderr, errorMessage, errorKind);
}

public interface IAgyCliRunner
{
    Task<AgyCliResult> FetchUsageJsonAsync(string? customExecutablePath, CancellationToken cancellationToken);
}
