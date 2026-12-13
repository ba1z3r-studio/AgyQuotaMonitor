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
            Directory.Delete(_tempDir, recursive: true);
        }
    }

    [Fact]
    public async Task RefreshNowAsync_PreservesPreviousSnapshotOnCliError()
    {
        var store = new SettingsStore(_tempDir);
        var runner = new FakeCliRunner();
        using var service = new QuotaMonitorService(runner, store);

        runner.NextResult = AgyCliResult.Success(0, BuildJson(0.80, 0.90, "2026-12-13T08:00:00Z"), "");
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
        var store = new SettingsStore(_tempDir);
        var runner = new FakeCliRunner();
        using var service = new QuotaMonitorService(runner, store);

        var alertCount = 0;
        service.LowQuotaAlertTriggered += (_, _) => alertCount++;

        runner.NextResult = AgyCliResult.Success(0, BuildJson(0.15, 0.90, "2026-12-13T08:00:00Z"), "");
        await service.RefreshNowAsync();
        await service.RefreshNowAsync();

        Assert.Equal(1, alertCount);

        // New reset window triggers again
        runner.NextResult = AgyCliResult.Success(0, BuildJson(0.18, 0.90, "2026-12-13T13:00:00Z"), "");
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
        var store = new SettingsStore(_tempDir);
        var runner = new FakeCliRunner();
        using var service = new QuotaMonitorService(
            runner,
            store,
            historyStore: new QuotaHistoryStore(_tempDir),
            statusExporter: new StatusJsonExporter(_tempDir));

        var criticalCount = 0;
        var resetCount = 0;
        service.CriticalQuotaAlertTriggered += (_, _) => criticalCount++;
        service.QuotaResetAlertTriggered += (_, _) => resetCount++;

        runner.NextResult = AgyCliResult.Success(0, BuildJson(0.04, 0.90, "2026-12-13T08:00:00Z"), "");
        await service.RefreshNowAsync();
        await service.RefreshNowAsync();

        Assert.Equal(1, criticalCount);
        Assert.Equal(0, resetCount);

        runner.NextResult = AgyCliResult.Success(0, BuildJson(1.00, 0.90, "2026-12-13T13:00:00Z"), "");
        await service.RefreshNowAsync();

        Assert.Equal(1, resetCount);
    }

    [Fact]
    public async Task RefreshIfStaleAsync_SkipsFreshSnapshotAndRefreshesWhenStale()
    {
        var now = new DateTimeOffset(2026, 12, 13, 10, 0, 0, TimeSpan.Zero);
        var store = new SettingsStore(_tempDir);
        var runner = new FakeCliRunner();
        using var service = new QuotaMonitorService(
            runner,
            store,
            clock: () => now,
            historyStore: new QuotaHistoryStore(_tempDir),
            statusExporter: new StatusJsonExporter(_tempDir));

        runner.NextResult = AgyCliResult.Success(0, BuildJson(0.75, 0.90, "2026-12-13T15:00:00Z"), "");
        await service.RefreshNowAsync();
        Assert.Equal(1, runner.CallCount);

        now = now.AddSeconds(10);
        await service.RefreshIfStaleAsync(TimeSpan.FromSeconds(30));
        Assert.Equal(1, runner.CallCount);

        now = now.AddSeconds(31);
        await service.RefreshIfStaleAsync(TimeSpan.FromSeconds(30));
        Assert.Equal(2, runner.CallCount);
    }

    private static string BuildJson(double fiveHourFraction, double weeklyFraction, string resetTimeUtc) => $$"""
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
                      "remaining_fraction": {{fiveHourFraction.ToString(System.Globalization.CultureInfo.InvariantCulture)}},
                      "reset_time": "{{resetTimeUtc}}"
                    },
                    {
                      "id": "gemini-weekly",
                      "name": "Weekly Limit Remaining",
                      "window": "weekly",
                      "remaining_fraction": {{weeklyFraction.ToString(System.Globalization.CultureInfo.InvariantCulture)}},
                      "reset_time": "2026-12-20T00:00:00Z"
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
}
