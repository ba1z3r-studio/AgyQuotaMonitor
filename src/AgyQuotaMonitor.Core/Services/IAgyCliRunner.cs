namespace AgyQuotaMonitor.Core.Services;

public sealed record AgyCliResult(
    bool IsSuccess,
    int ExitCode,
    string StandardOutput,
    string StandardError,
    string? ErrorMessage)
{
    public static AgyCliResult Success(int exitCode, string stdout, string stderr) =>
        new(true, exitCode, stdout, stderr, null);

    public static AgyCliResult Failure(string errorMessage, int exitCode = -1, string stdout = "", string stderr = "") =>
        new(false, exitCode, stdout, stderr, errorMessage);
}

public interface IAgyCliRunner
{
    Task<AgyCliResult> FetchUsageJsonAsync(string? customExecutablePath, CancellationToken cancellationToken);
}
