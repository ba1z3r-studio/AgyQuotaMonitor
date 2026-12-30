using System.Diagnostics;
using System.Text;
using AgyQuotaMonitor.Core.Models;

namespace AgyQuotaMonitor.Core.Services;

public sealed class AgyCliRunner : IAgyCliRunner
{
    public const string OfficialInstallUrl = "https://antigravity.google";
    public const string OfficialWindowsInstallCommand = "irm https://antigravity.google/cli/install.ps1 | iex";

    private static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(15);

    public static bool IsAntigravityDesktopAppInstalled()
    {
        try
        {
            var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            if (string.IsNullOrWhiteSpace(localAppData))
            {
                return false;
            }

            var appDir = Path.Combine(localAppData, "Programs", "antigravity");
            return File.Exists(Path.Combine(appDir, "Antigravity.exe")) ||
                   File.Exists(Path.Combine(appDir, "resources", "bin", "agy-desktop-helper.exe"));
        }
        catch
        {
            return false;
        }
    }

    internal static bool IsValidCustomExecutablePath(string? customExecutablePath)
    {
        if (string.IsNullOrWhiteSpace(customExecutablePath))
        {
            return false;
        }

        var trimmed = customExecutablePath.Trim();
        if (trimmed.StartsWith(@"\\", StringComparison.Ordinal) ||
            trimmed.StartsWith("//", StringComparison.Ordinal) ||
            !Path.IsPathFullyQualified(trimmed))
        {
            return false;
        }

        try
        {
            var fullPath = Path.GetFullPath(trimmed);
            if (Uri.TryCreate(fullPath, UriKind.Absolute, out var uri) && uri.IsUnc)
            {
                return false;
            }

            if (!string.Equals(Path.GetFileName(fullPath), "agy.exe", StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            return File.Exists(fullPath);
        }
        catch
        {
            return false;
        }
    }

    public static string? ResolveExecutablePath(string? customExecutablePath)
    {
        if (!string.IsNullOrWhiteSpace(customExecutablePath))
        {
            if (IsValidCustomExecutablePath(customExecutablePath))
            {
                return Path.GetFullPath(customExecutablePath.Trim());
            }

            return null;
        }

        var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (!string.IsNullOrWhiteSpace(localAppData))
        {
            var defaultPath = Path.Combine(localAppData, "agy", "bin", "agy.exe");
            if (File.Exists(defaultPath))
            {
                return defaultPath;
            }
        }

        var pathEnv = Environment.GetEnvironmentVariable("PATH");
        if (!string.IsNullOrWhiteSpace(pathEnv))
        {
            foreach (var dir in pathEnv.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
            {
                try
                {
                    var cleaned = dir.Trim().Trim('"').Trim();
                    if (string.IsNullOrWhiteSpace(cleaned) || !Path.IsPathFullyQualified(cleaned))
                    {
                        continue;
                    }

                    var candidate = Path.Combine(cleaned, "agy.exe");
                    if (File.Exists(candidate))
                    {
                        return candidate;
                    }
                }
                catch
                {
                    // Ignore malformed PATH entries
                }
            }
        }

        return null;
    }

    public async Task<AgyCliResult> FetchUsageJsonAsync(string? customExecutablePath, CancellationToken cancellationToken)
    {
        if (!string.IsNullOrWhiteSpace(customExecutablePath) && !IsValidCustomExecutablePath(customExecutablePath))
        {
            return AgyCliResult.Failure(
                "CustomAgyPath must point to an existing agy.exe executable.",
                errorKind: QuotaErrorKind.InvalidCustomPath);
        }

        var exePath = ResolveExecutablePath(customExecutablePath);
        if (exePath is null)
        {
            return AgyCliResult.Failure(
                "agy.exe not found. Ensure Antigravity CLI is installed at %LOCALAPPDATA%\\agy\\bin\\agy.exe or on PATH.",
                errorKind: QuotaErrorKind.CliNotInstalled);
        }

        var workingDirectory = Path.GetTempPath();
        if (OperatingSystem.IsWindows())
        {
            var headlessResult = await WindowsHeadlessProcessRunner
                .TryRunAsync(exePath, "usage --json", workingDirectory, DefaultTimeout, cancellationToken)
                .ConfigureAwait(false);
            if (headlessResult is not null)
            {
                return headlessResult;
            }
        }

        var startInfo = new ProcessStartInfo
        {
            FileName = exePath,
            Arguments = "usage --json",
            WorkingDirectory = workingDirectory,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8
        };

        using var process = new Process { StartInfo = startInfo };

        try
        {
            if (!process.Start())
            {
                return AgyCliResult.Failure(
                    "Failed to start agy.exe process.",
                    errorKind: QuotaErrorKind.ProcessLaunchFailed);
            }
        }
        catch (Exception ex)
        {
            return AgyCliResult.Failure(
                $"Unable to launch agy.exe: {ex.Message}",
                errorKind: QuotaErrorKind.ProcessLaunchFailed);
        }

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(DefaultTimeout);

        try
        {
            var stdoutTask = process.StandardOutput.ReadToEndAsync(timeoutCts.Token);
            var stderrTask = process.StandardError.ReadToEndAsync(timeoutCts.Token);

            await process.WaitForExitAsync(timeoutCts.Token).ConfigureAwait(false);
            var stdout = await stdoutTask.ConfigureAwait(false);
            var stderr = await stderrTask.ConfigureAwait(false);

            if (process.ExitCode != 0 && string.IsNullOrWhiteSpace(stdout))
            {
                var errDetail = string.IsNullOrWhiteSpace(stderr)
                    ? $"agy usage exited with code {process.ExitCode}."
                    : stderr.Trim();
                return AgyCliResult.Failure(errDetail, process.ExitCode, stdout, stderr);
            }

            return AgyCliResult.Success(process.ExitCode, stdout, stderr);
        }
        catch (OperationCanceledException)
        {
            TryKillProcess(process);
            if (cancellationToken.IsCancellationRequested)
            {
                return AgyCliResult.Failure("Quota check was cancelled.", errorKind: QuotaErrorKind.Cancelled);
            }
            return AgyCliResult.Failure("agy usage timed out after 15 seconds.", errorKind: QuotaErrorKind.Timeout);
        }
        catch (Exception ex)
        {
            TryKillProcess(process);
            return AgyCliResult.Failure($"Error reading agy usage output: {ex.Message}");
        }
    }

    private static void TryKillProcess(Process process)
    {
        try
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
            }
        }
        catch
        {
            // Ignore race if process already exited
        }
    }
}
