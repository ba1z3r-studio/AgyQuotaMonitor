using System.Drawing;
using System.IO;
using AgyQuotaMonitor.App.Interop;
using AgyQuotaMonitor.App.Theme;
using Forms = System.Windows.Forms;

namespace AgyQuotaMonitor.App.Tests;

public sealed class AppHardeningTests : IDisposable
{
    private readonly string _tempDir;

    public AppHardeningTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "AgyQuotaMonitorAppHardeningTests", Guid.NewGuid().ToString("N"));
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
    public void DiagnosticLogger_LogsInnerAndAggregateExceptionDetails()
    {
        DiagnosticLogger.ConfigureDirectory(_tempDir);
        var inner = new InvalidOperationException("root-cause-message");
        var aggregate = new AggregateException("outer-wrapper", inner);

        DiagnosticLogger.LogException("TestSource", aggregate);

        var logPath = Path.Combine(_tempDir, "diagnostics.log");
        Assert.True(File.Exists(logPath));
        var content = File.ReadAllText(logPath);
        Assert.Contains("TestSource", content);
        Assert.Contains("root-cause-message", content);
        Assert.Contains("InvalidOperationException", content);
    }

    [Fact]
    public void StartupManager_MatchesExecutablePathAndApprovedBytes()
    {
        var current = Path.Combine(_tempDir, "AgyQuotaMonitor.exe");
        var moved = Path.Combine(_tempDir, "other", "AgyQuotaMonitor.exe");

        Assert.True(StartupManager.MatchesExecutablePath($"\"{current}\"", current));
        Assert.True(StartupManager.MatchesExecutablePath(current, current));
        Assert.False(StartupManager.MatchesExecutablePath($"\"{moved}\"", current));
        Assert.False(StartupManager.MatchesExecutablePath(null, current));

        Assert.False(StartupManager.IsDisabledByStartupApproved(null));
        Assert.False(StartupManager.IsDisabledByStartupApproved([0x02, 0x00, 0x00]));
        Assert.False(StartupManager.IsDisabledByStartupApproved([0x06, 0x00, 0x00]));
        Assert.True(StartupManager.IsDisabledByStartupApproved([0x03, 0x00, 0x00]));
        Assert.True(StartupManager.IsDisabledByStartupApproved([0x07, 0x00, 0x00]));
    }

    [Fact]
    public void AppVersionInfo_ReturnsValidSemVer()
    {
        Assert.True(AppVersionInfo.CurrentVersion.Major >= 1);
        Assert.False(string.IsNullOrWhiteSpace(AppVersionInfo.DisplayVersion));
        Assert.Contains('.', AppVersionInfo.DisplayVersion);
    }

    [Fact]
    public void TrayMenuRenderer_HandlesTinyItemBoundsWithoutThrowing()
    {
        var renderer = new TrayMenuRenderer(isDark: true);
        using var bmp = new Bitmap(16, 16);
        using var graphics = Graphics.FromImage(bmp);
        using var strip = new Forms.ContextMenuStrip();
        using var item = new Forms.ToolStripMenuItem("X") { Size = new Size(4, 4) };
        strip.Items.Add(item);
        item.Select();

        var ex = Record.Exception(() =>
            renderer.DrawMenuItemBackground(new Forms.ToolStripItemRenderEventArgs(graphics, item)));
        Assert.Null(ex);
    }
}
