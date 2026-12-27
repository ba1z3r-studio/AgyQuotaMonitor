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
        var firstTriggered = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        var secondTriggered = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);

        using var watcher = new AgyActivityWatcher(
            watchDirectory: _tempDir,
            debounceDelay: TimeSpan.FromMilliseconds(150),
            minCooldown: TimeSpan.FromMilliseconds(600));

        watcher.ActivityDetected += (_, _) =>
        {
            var count = Interlocked.Increment(ref triggerCount);
            if (count == 1)
            {
                firstTriggered.TrySetResult(count);
            }
            else if (count >= 2)
            {
                secondTriggered.TrySetResult(count);
            }
        };

        watcher.Start();
        Assert.True(watcher.IsWatching);

        var file = Path.Combine(_tempDir, "conversations", "turn1.jsonl");
        File.WriteAllText(file, "first");
        File.AppendAllText(file, "-burst");

        var firstCount = await firstTriggered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(1, firstCount);

        // Write inside cooldown window; watcher must reschedule trailing trigger instead of dropping it.
        File.AppendAllText(file, "-second");

        var secondCount = await secondTriggered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.True(secondCount >= 2);
    }

    [Fact]
    public void NotifyActivityPath_RespectsFakeClockCooldownDeterministically()
    {
        var now = new DateTimeOffset(2026, 12, 27, 10, 0, 0, TimeSpan.Zero);
        var triggerCount = 0;

        using var watcher = new AgyActivityWatcher(
            watchDirectory: _tempDir,
            debounceDelay: TimeSpan.FromSeconds(30),
            minCooldown: TimeSpan.FromSeconds(20),
            clock: () => now);

        watcher.ActivityDetected += (_, _) => triggerCount++;
        watcher.Start();

        var relevant = Path.Combine(_tempDir, "conversations", "turn.jsonl");
        var irrelevant = Path.Combine(_tempDir, "settings.json");

        watcher.NotifyActivityPath(irrelevant);
        Assert.True(watcher.TriggerIfDue());
        Assert.Equal(1, triggerCount);

        // Inside cooldown window -> suppressed and rescheduled
        now = now.AddSeconds(10);
        Assert.False(watcher.TriggerIfDue());
        Assert.Equal(1, triggerCount);

        // Past cooldown window -> fires
        now = now.AddSeconds(11);
        Assert.True(watcher.TriggerIfDue());
        Assert.Equal(2, triggerCount);
    }

    [Fact]
    public async Task HandleFsError_RestartsWatcherAndStillFiresRecoveryRefresh()
    {
        var triggered = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

        using var watcher = new AgyActivityWatcher(
            watchDirectory: _tempDir,
            debounceDelay: TimeSpan.FromMilliseconds(50),
            minCooldown: TimeSpan.FromMilliseconds(50));

        watcher.ActivityDetected += (_, _) => triggered.TrySetResult(true);
        watcher.Start();
        Assert.True(watcher.IsWatching);

        watcher.HandleFsError(new InternalBufferOverflowException("buffer overflow"));

        Assert.True(watcher.IsWatching);
        Assert.True(await triggered.Task.WaitAsync(TimeSpan.FromSeconds(5)));
    }

    [Fact]
    public async Task HandleFsError_ConcurrentDispose_DoesNotThrow()
    {
        using var watcher = new AgyActivityWatcher(
            watchDirectory: _tempDir,
            debounceDelay: TimeSpan.FromMilliseconds(50),
            minCooldown: TimeSpan.FromMilliseconds(50));

        watcher.Start();

        var errorTask = Task.Run(() =>
        {
            for (var i = 0; i < 50; i++)
            {
                watcher.HandleFsError(new InternalBufferOverflowException("stress"));
            }
        });

        var disposeTask = Task.Run(() => watcher.Dispose());

        var ex = await Record.ExceptionAsync(() => Task.WhenAll(errorTask, disposeTask));
        Assert.Null(ex);
        Assert.False(watcher.IsWatching);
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
