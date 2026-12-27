using System.Globalization;
using AgyQuotaMonitor.Core.Models;
using AgyQuotaMonitor.Core.Services;

namespace AgyQuotaMonitor.Core.Tests;

public sealed class QuotaMonitorServiceTests : IDisposable
{
    private readonly string _tempDir;

    public QuotaMonitorServiceTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "AgyQuotaMonitorTests", Guid.NewGuid().ToString("N"));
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

    private QuotaMonitorService CreateService(
        IAgyCliRunner runner,
        Func<DateTimeOffset>? clock = null,
        Action<string, Exception>? onError = null)
    {
        var store = new SettingsStore(_tempDir);
        return new QuotaMonitorService(
            runner,
            store,
            clock: clock,
            historyStore: new QuotaHistoryStore(_tempDir),
            statusExporter: new StatusJsonExporter(_tempDir));
    }

    [Fact]
    public async Task RefreshNowAsync_PreservesPreviousSnapshotOnCliError()
    {
        var now = new DateTimeOffset(2026, 12, 27, 10, 0, 0, TimeSpan.Zero);
        var runner = new FakeCliRunner();
        using var service = CreateService(runner, () => now);

        runner.NextResult = AgyCliResult.Success(0, BuildJson(0.80, 0.90, now.AddHours(3), now.AddDays(5)), "");
        await service.RefreshNowAsync();

        Assert.NotNull(service.CurrentSnapshot);
        Assert.Null(service.LastError);
        Assert.Equal(80, service.CurrentSnapshot.GetLowestFiveHourBucket()!.RemainingPercent);

        runner.NextResult = AgyCliResult.Failure("agy usage timed out after 15 seconds.");
        await service.RefreshNowAsync();

        Assert.NotNull(service.CurrentSnapshot);
        Assert.Equal(80, service.CurrentSnapshot.GetLowestFiveHourBucket()!.RemainingPercent);
        Assert.Contains("timed out", service.LastError);
    }

    [Fact]
    public async Task RefreshNowAsync_LowQuotaAlertFiresOncePerResetWindow()
    {
        var now = new DateTimeOffset(2026, 12, 27, 10, 0, 0, TimeSpan.Zero);
        var runner = new FakeCliRunner();
        using var service = CreateService(runner, () => now);

        var alertCount = 0;
        service.LowQuotaAlertTriggered += (_, _) => alertCount++;

        runner.NextResult = AgyCliResult.Success(0, BuildJson(0.15, 0.90, now.AddHours(3), now.AddDays(5)), "");
        await service.RefreshNowAsync();
        await service.RefreshNowAsync();

        Assert.Equal(1, alertCount);

        // New reset window triggers again
        runner.NextResult = AgyCliResult.Success(0, BuildJson(0.18, 0.90, now.AddHours(8), now.AddDays(5)), "");
        await service.RefreshNowAsync();

        Assert.Equal(2, alertCount);
    }

    [Fact]
    public void SettingsStore_RecoversGracefullyFromCorruptFiles()
    {
        File.WriteAllText(Path.Combine(_tempDir, "settings.json"), "{corrupt");
        File.WriteAllText(Path.Combine(_tempDir, "cache.json"), "{corrupt");

        var store = new SettingsStore(_tempDir);
        var settings = store.LoadSettings();
        var cache = store.LoadCachedSnapshot();

        Assert.Equal(AppSettings.SmartPollInterval, settings.PollIntervalMinutes);
        Assert.Equal(ThemePreference.System, settings.Theme);
        Assert.Null(cache);

        store.SaveSettings(settings with { PollIntervalMinutes = 15, Theme = ThemePreference.Dark });
        var reloaded = store.LoadSettings();
        Assert.Equal(15, reloaded.PollIntervalMinutes);
        Assert.Equal(ThemePreference.Dark, reloaded.Theme);
    }

    [Fact]
    public async Task RefreshNowAsync_FiresCriticalAndQuotaResetAlertsAppropriately()
    {
        var now = new DateTimeOffset(2026, 12, 27, 10, 0, 0, TimeSpan.Zero);
        var runner = new FakeCliRunner();
        using var service = CreateService(runner, () => now);

        var criticalCount = 0;
        var resetCount = 0;
        service.CriticalQuotaAlertTriggered += (_, _) => criticalCount++;
        service.QuotaResetAlertTriggered += (_, _) => resetCount++;

        runner.NextResult = AgyCliResult.Success(0, BuildJson(0.04, 0.90, now.AddHours(3), now.AddDays(5)), "");
        await service.RefreshNowAsync();
        await service.RefreshNowAsync();

        Assert.Equal(1, criticalCount);
        Assert.Equal(0, resetCount);

        runner.NextResult = AgyCliResult.Success(0, BuildJson(1.00, 0.90, now.AddHours(8), now.AddDays(5)), "");
        await service.RefreshNowAsync();

        Assert.Equal(1, resetCount);
    }

    [Fact]
    public async Task RefreshIfStaleAsync_SkipsFreshSnapshotAndRefreshesWhenStale()
    {
        var now = new DateTimeOffset(2026, 12, 27, 10, 0, 0, TimeSpan.Zero);
        var runner = new FakeCliRunner();
        using var service = CreateService(runner, () => now);

        runner.NextResult = AgyCliResult.Success(0, BuildJson(0.75, 0.90, now.AddHours(5), now.AddDays(5)), "");
        await service.RefreshNowAsync();
        Assert.Equal(1, runner.CallCount);

        now = now.AddSeconds(10);
        await service.RefreshIfStaleAsync(TimeSpan.FromSeconds(30));
        Assert.Equal(1, runner.CallCount);

        now = now.AddSeconds(31);
        await service.RefreshIfStaleAsync(TimeSpan.FromSeconds(30));
        Assert.Equal(2, runner.CallCount);
    }

    [Fact]
    public async Task RefreshNowAsync_LowQuotaAlertDeduplicatesAcrossMinorResetDrift()
    {
        var now = new DateTimeOffset(2026, 12, 27, 10, 0, 0, TimeSpan.Zero);
        var runner = new FakeCliRunner();
        using var service = CreateService(runner, () => now);

        var alertCount = 0;
        service.LowQuotaAlertTriggered += (_, _) => alertCount++;

        var reset = now.AddHours(3);
        runner.NextResult = AgyCliResult.Success(0, BuildJson(0.15, 0.90, reset, now.AddDays(5)), "");
        await service.RefreshNowAsync();
        // 5-minute reset jitter within the same window must NOT re-fire alert
        runner.NextResult = AgyCliResult.Success(0, BuildJson(0.14, 0.90, reset.AddMinutes(5), now.AddDays(5)), "");
        await service.RefreshNowAsync();
        Assert.Equal(1, alertCount);

        // Truly new reset window MUST fire again
        runner.NextResult = AgyCliResult.Success(0, BuildJson(0.14, 0.90, reset.AddHours(5), now.AddDays(5)), "");
        await service.RefreshNowAsync();
        Assert.Equal(2, alertCount);
    }

    [Fact]
    public async Task Dispose_DuringInFlightRefresh_DoesNotThrow()
    {
        var runner = new BlockingCliRunner();
        var service = CreateService(runner);

        var refreshTask = service.RefreshNowAsync();
        await runner.Started.Task.WaitAsync(TimeSpan.FromSeconds(5));

        service.Dispose();
        runner.Release.TrySetResult(AgyCliResult.Failure("cancelled"));

        var exception = await Record.ExceptionAsync(async () => await refreshTask);
        Assert.Null(exception);
    }

    [Fact]
    public void AgyCliRunner_IsValidCustomExecutablePath_OnlyAllowsExistingAgyExe()
    {
        var validDir = Path.Combine(_tempDir, "valid");
        Directory.CreateDirectory(validDir);
        var validPath = Path.Combine(validDir, "agy.exe");
        var spoofPath = Path.Combine(validDir, "not-agy.exe");
        File.WriteAllText(validPath, string.Empty);
        File.WriteAllText(spoofPath, string.Empty);

        Assert.True(AgyCliRunner.IsValidCustomExecutablePath(validPath));
        Assert.False(AgyCliRunner.IsValidCustomExecutablePath(spoofPath));
        Assert.False(AgyCliRunner.IsValidCustomExecutablePath(Path.Combine(validDir, "missing", "agy.exe")));
        Assert.False(AgyCliRunner.IsValidCustomExecutablePath("   "));
    }

    private static string BuildJson(
        double fiveHourFraction,
        double weeklyFraction,
        DateTimeOffset fiveHourResetUtc,
        DateTimeOffset weeklyResetUtc) => $$"""
        {
          "status": "SUCCESS",
          "command": {
            "name": "usage",
            "data": {
              "groups": [
                {
                  "name": "Gemini Models",
                  "buckets": [
                    {
                      "id": "gemini-5h",
                      "name": "Five Hour Limit Remaining",
                      "window": "5h",
                      "remaining_fraction": {{fiveHourFraction.ToString(CultureInfo.InvariantCulture)}},
                      "reset_time": "{{fiveHourResetUtc.UtcDateTime:O}}"
                    },
                    {
                      "id": "gemini-weekly",
                      "name": "Weekly Limit Remaining",
                      "window": "weekly",
                      "remaining_fraction": {{weeklyFraction.ToString(CultureInfo.InvariantCulture)}},
                      "reset_time": "{{weeklyResetUtc.UtcDateTime:O}}"
                    }
                  ]
                }
              ]
            }
          }
        }
        """;

    private sealed class FakeCliRunner : IAgyCliRunner
    {
        public int CallCount { get; private set; }
        public AgyCliResult NextResult { get; set; } = AgyCliResult.Failure("Not configured");

        public Task<AgyCliResult> FetchUsageJsonAsync(string? customExecutablePath, CancellationToken cancellationToken)
        {
            CallCount++;
            return Task.FromResult(NextResult);
        }
    }

    private sealed class BlockingCliRunner : IAgyCliRunner
    {
        public TaskCompletionSource<bool> Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource<AgyCliResult> Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public async Task<AgyCliResult> FetchUsageJsonAsync(string? customExecutablePath, CancellationToken cancellationToken)
        {
            Started.TrySetResult(true);
            using var ctr = cancellationToken.Register(() => Release.TrySetCanceled(cancellationToken));
            return await Release.Task.ConfigureAwait(false);
        }
    }
}
