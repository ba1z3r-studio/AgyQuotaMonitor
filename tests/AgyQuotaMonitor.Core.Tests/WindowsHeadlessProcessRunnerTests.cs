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
        var script = $"$c = Start-Process -FilePath '{cmdPath}' -ArgumentList '/c','ping -n 30 127.0.0.1 >nul' -WindowStyle Hidden -PassThru; $tmp = '{pidFile}.tmp'; Set-Content -Path $tmp -Value $c.Id; Move-Item -Path $tmp -Destination '{pidFile}' -Force; Start-Sleep 30";

        using var cts = new CancellationTokenSource();
        var runTask = WindowsHeadlessProcessRunner.TryRunAsync(
            powershellPath,
            $"-NoProfile -NonInteractive -Command \"{script}\"",
            _tempDir,
            TimeSpan.FromSeconds(20),
            cts.Token);

        var childPid = 0;
        var waitDeadline = DateTime.UtcNow.AddSeconds(15);
        while (DateTime.UtcNow < waitDeadline && !runTask.IsCompleted)
        {
            if (File.Exists(pidFile) && int.TryParse(File.ReadAllText(pidFile).Trim(), out childPid) && childPid > 0)
            {
                break;
            }

            await Task.Delay(50);
        }

        Assert.True(childPid > 0, "Expected child PID file to be written before cancellation.");

        cts.Cancel();
        var result = await runTask;

        Assert.NotNull(result);
        Assert.False(result.IsSuccess);

        var childExited = false;
        var deadline = DateTime.UtcNow.AddSeconds(3);

        while (DateTime.UtcNow < deadline)
        {
            try
            {
                using var child = Process.GetProcessById(childPid);
                if (child.HasExited)
                {
                    childExited = true;
                    break;
                }
            }
            catch (ArgumentException)
            {
                childExited = true;
                break;
            }

            await Task.Delay(50);
        }

        if (!childExited)
        {
            try
            {
                using var orphan = Process.GetProcessById(childPid);
                orphan.Kill(entireProcessTree: true);
            }
            catch
            {
                // Ignore if exited in the meantime
            }
        }

        Assert.True(childExited, $"Child process {childPid} was not terminated by the Job Object.");
    }

    [Fact]
    public async Task TryRunAsync_TimeoutReturnsFailureAndTerminatesProcess()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        var cmdPath = Path.Combine(Environment.SystemDirectory, "cmd.exe");
        var result = await WindowsHeadlessProcessRunner.TryRunAsync(
            cmdPath,
            "/c \"ping -n 15 127.0.0.1 >nul\"",
            _tempDir,
            TimeSpan.FromMilliseconds(500),
            CancellationToken.None);

        Assert.NotNull(result);
        Assert.False(result.IsSuccess);
        Assert.NotNull(result.ErrorMessage);
        Assert.Contains("timed out", result.ErrorMessage, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task TryRunAsync_CancellationReturnsCancelledFailure()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        var cmdPath = Path.Combine(Environment.SystemDirectory, "cmd.exe");
        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(250));

        var result = await WindowsHeadlessProcessRunner.TryRunAsync(
            cmdPath,
            "/c \"ping -n 15 127.0.0.1 >nul\"",
            _tempDir,
            TimeSpan.FromSeconds(15),
            cts.Token);

        Assert.NotNull(result);
        Assert.False(result.IsSuccess);
        Assert.NotNull(result.ErrorMessage);
        Assert.Contains("cancelled", result.ErrorMessage, StringComparison.OrdinalIgnoreCase);
    }
}
