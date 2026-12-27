using System.Diagnostics;
using AgyQuotaMonitor.Core.Services;

namespace AgyQuotaMonitor.Core.Tests;

public sealed class WindowsHeadlessProcessRunnerTests : IDisposable
{
    private readonly string _tempDir;

    public WindowsHeadlessProcessRunnerTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "AgyQuotaMonitorRunnerTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
        {
            try
            {
                Directory.Delete(_tempDir, recursive: true);
            }
            catch
            {
                // Best-effort cleanup
            }
        }
    }

    [Fact]
    public async Task TryRunAsync_CapturesStdoutStderrAndExitCode()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        var cmdPath = Path.Combine(Environment.SystemDirectory, "cmd.exe");
        var result = await WindowsHeadlessProcessRunner.TryRunAsync(
            cmdPath,
            "/c \"echo hello-out & echo hello-err 1>&2\"",
            _tempDir,
            TimeSpan.FromSeconds(10),
            CancellationToken.None);

        Assert.NotNull(result);
        Assert.True(result.IsSuccess);
        Assert.Equal(0, result.ExitCode);
        Assert.Contains("hello-out", result.StandardOutput);
        Assert.Contains("hello-err", result.StandardError);
    }

    [Fact]
    public async Task TryRunAsync_ReturnsFailureOnNonZeroExitWithEmptyStdout()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        var cmdPath = Path.Combine(Environment.SystemDirectory, "cmd.exe");
        var result = await WindowsHeadlessProcessRunner.TryRunAsync(
            cmdPath,
            "/c \"echo boom 1>&2 & exit /b 7\"",
            _tempDir,
            TimeSpan.FromSeconds(10),
            CancellationToken.None);

        Assert.NotNull(result);
        Assert.False(result.IsSuccess);
        Assert.Equal(7, result.ExitCode);
        Assert.NotNull(result.ErrorMessage);
        Assert.Contains("boom", result.ErrorMessage);
    }

    [Fact]
    public async Task TryRunAsync_TerminatesChildProcessesViaJobObject()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        var pidFile = Path.Combine(_tempDir, "child.pid");
        var powershellPath = Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe");
        var cmdPath = Path.Combine(Environment.SystemDirectory, "cmd.exe");
        var escapedCmd = EscapePsSingleQuoted(cmdPath);
        var escapedPid = EscapePsSingleQuoted(pidFile);
        var escapedTmp = EscapePsSingleQuoted(pidFile + ".tmp");
        var script = $"$c = Start-Process -FilePath '{escapedCmd}' -ArgumentList '/c','ping -n 30 127.0.0.1 >nul' -WindowStyle Hidden -PassThru; Set-Content -Path '{escapedTmp}' -Value $c.Id; Move-Item -Path '{escapedTmp}' -Destination '{escapedPid}' -Force; Start-Sleep 30";

        using var cts = new CancellationTokenSource();
        var runTask = WindowsHeadlessProcessRunner.TryRunAsync(
            powershellPath,
            $"-NoProfile -NonInteractive -Command \"{script}\"",
            _tempDir,
            TimeSpan.FromSeconds(20),
            cts.Token);

        var childPid = await WaitForPidFileAsync(pidFile, runTask, TimeSpan.FromSeconds(15));
        Assert.True(childPid > 0, "Expected child PID file to be written before cancellation.");

        cts.Cancel();
        var result = await runTask;

        Assert.NotNull(result);
        Assert.False(result.IsSuccess);

        var childExited = await WaitForProcessExitOrKillAsync(childPid, TimeSpan.FromSeconds(3));
        Assert.True(childExited, $"Child process {childPid} was not terminated by the Job Object.");
    }

    [Fact]
    public async Task TryRunAsync_TimeoutReturnsFailureAndTerminatesProcess()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        var pidFile = Path.Combine(_tempDir, "timeout-child.pid");
        var powershellPath = Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe");
        var cmdPath = Path.Combine(Environment.SystemDirectory, "cmd.exe");
        var escapedCmd = EscapePsSingleQuoted(cmdPath);
        var escapedPid = EscapePsSingleQuoted(pidFile);
        var escapedTmp = EscapePsSingleQuoted(pidFile + ".tmp");
        var script = $"$c = Start-Process -FilePath '{escapedCmd}' -ArgumentList '/c','ping -n 30 127.0.0.1 >nul' -WindowStyle Hidden -PassThru; Set-Content -Path '{escapedTmp}' -Value $c.Id; Move-Item -Path '{escapedTmp}' -Destination '{escapedPid}' -Force; Start-Sleep 30";

        // Warm timeout budget slightly so PowerShell writes its PID before the timeout fires.
        var result = await WindowsHeadlessProcessRunner.TryRunAsync(
            powershellPath,
            $"-NoProfile -NonInteractive -Command \"{script}\"",
            _tempDir,
            TimeSpan.FromSeconds(3),
            CancellationToken.None);

        Assert.NotNull(result);
        Assert.False(result.IsSuccess);
        Assert.NotNull(result.ErrorMessage);
        Assert.Contains("timed out", result.ErrorMessage, StringComparison.OrdinalIgnoreCase);

        if (File.Exists(pidFile) && int.TryParse(File.ReadAllText(pidFile).Trim(), out var childPid) && childPid > 0)
        {
            var childExited = await WaitForProcessExitOrKillAsync(childPid, TimeSpan.FromSeconds(3));
            Assert.True(childExited, $"Timed-out child process {childPid} was not terminated.");
        }
    }

    [Fact]
    public async Task TryRunAsync_CancellationReturnsCancelledFailure()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        var readyFile = Path.Combine(_tempDir, "cancel.ready");
        var cmdPath = Path.Combine(Environment.SystemDirectory, "cmd.exe");
        using var cts = new CancellationTokenSource();

        var runTask = WindowsHeadlessProcessRunner.TryRunAsync(
            cmdPath,
            $"/c \"echo ready > \"{readyFile}\" & ping -n 15 127.0.0.1 >nul\"",
            _tempDir,
            TimeSpan.FromSeconds(15),
            cts.Token);

        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (DateTime.UtcNow < deadline && !runTask.IsCompleted && !File.Exists(readyFile))
        {
            await Task.Delay(25);
        }

        Assert.True(File.Exists(readyFile), "Expected child process to start and signal readiness before cancellation.");

        cts.Cancel();
        var result = await runTask;

        Assert.NotNull(result);
        Assert.False(result.IsSuccess);
        Assert.NotNull(result.ErrorMessage);
        Assert.Contains("cancelled", result.ErrorMessage, StringComparison.OrdinalIgnoreCase);
    }

    private static string EscapePsSingleQuoted(string value) => value.Replace("'", "''");

    private static async Task<int> WaitForPidFileAsync(string pidFile, Task runTask, TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline && !runTask.IsCompleted)
        {
            if (File.Exists(pidFile) && int.TryParse(File.ReadAllText(pidFile).Trim(), out var pid) && pid > 0)
            {
                return pid;
            }

            await Task.Delay(50);
        }

        return 0;
    }

    private static async Task<bool> WaitForProcessExitOrKillAsync(int pid, TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline)
        {
            try
            {
                using var child = Process.GetProcessById(pid);
                if (child.HasExited)
                {
                    return true;
                }
            }
            catch (ArgumentException)
            {
                return true;
            }

            await Task.Delay(50);
        }

        try
        {
            using var orphan = Process.GetProcessById(pid);
            orphan.Kill(entireProcessTree: true);
        }
        catch
        {
            // Ignore if exited in the meantime
        }

        return false;
    }
}
