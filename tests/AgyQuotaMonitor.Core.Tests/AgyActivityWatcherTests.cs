using AgyQuotaMonitor.Core.Services;

namespace AgyQuotaMonitor.Core.Tests;

public sealed class AgyActivityWatcherTests : IDisposable
{
    private readonly string _tempDir;

    public AgyActivityWatcherTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "AgyActivityWatcherTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(_tempDir, "conversations"));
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

    [Theory]
    [InlineData(@"C:\Users\test\.gemini\antigravity-cli\history.jsonl", true)]
    [InlineData(@"C:\Users\test\.gemini\antigravity-cli\conversations\abc.jsonl", true)]
    [InlineData(@"C:\Users\test\.gemini\antigravity-cli\brain\123\log.txt", true)]
    [InlineData(@"C:/Users/test/.gemini/antigravity-cli/brain/123/notes.md", true)]
    [InlineData(@"C:\Users\test\.gemini\antigravity-cli\settings.json", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void IsRelevantActivityPath_ClassifiesExpectedPaths(string? path, bool expected)
    {
        Assert.Equal(expected, AgyActivityWatcher.IsRelevantActivityPath(path));
    }

    [Fact]
    public async Task Watcher_CoalescesBurstsAndFiresTrailingRefreshAfterCooldown()
    {
        var triggerCount = 0;
        var secondTriggered = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

        using var watcher = new AgyActivityWatcher(
            watchDirectory: _tempDir,
            debounceDelay: TimeSpan.FromMilliseconds(80),
            minCooldown: TimeSpan.FromMilliseconds(350));

        watcher.ActivityDetected += (_, _) =>
        {
            var count = Interlocked.Increment(ref triggerCount);
            if (count >= 2)
            {
                secondTriggered.TrySetResult(true);
            }
        };

        watcher.Start();
        Assert.True(watcher.IsWatching);

        var file = Path.Combine(_tempDir, "conversations", "turn1.jsonl");
        File.WriteAllText(file, "first");
        await Task.Delay(30);
        File.AppendAllText(file, "-burst");

        await Task.Delay(180);
        Assert.Equal(1, Volatile.Read(ref triggerCount));

        // Write inside cooldown window; watcher must reschedule trailing trigger instead of dropping it.
        File.AppendAllText(file, "-second");

        var completed = await Task.WhenAny(secondTriggered.Task, Task.Delay(TimeSpan.FromSeconds(3)));
        Assert.Same(secondTriggered.Task, completed);
        Assert.True(Volatile.Read(ref triggerCount) >= 2);
    }

    [Fact]
    public void Dispose_AfterStart_StopsWatchingCleanly()
    {
        var watcher = new AgyActivityWatcher(_tempDir);
        watcher.Start();
        Assert.True(watcher.IsWatching);

        watcher.Dispose();
        Assert.False(watcher.IsWatching);
    }
}
