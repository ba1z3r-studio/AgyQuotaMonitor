using System.IO;
using AgyQuotaMonitor.App.Theme;
using AgyQuotaMonitor.App.ViewModels;
using AgyQuotaMonitor.Core.Models;
using AgyQuotaMonitor.Core.Services;

namespace AgyQuotaMonitor.App.Tests;

public sealed class ViewModelTests : IDisposable
{
    private readonly string _tempDir;

    public ViewModelTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "AgyQuotaMonitorAppTests", Guid.NewGuid().ToString("N"));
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
    public async Task TaskbarWidgetViewModel_ReflectsRemainingUsedMissingWeeklyAndErrors()
    {
        var now = new DateTimeOffset(2026, 12, 27, 10, 0, 0, TimeSpan.Zero);
        var store = new SettingsStore(_tempDir);
        var runner = new FakeCliRunner();
        using var service = new QuotaMonitorService(
            runner,
            store,
            clock: () => now,
            historyStore: new QuotaHistoryStore(_tempDir),
            statusExporter: new StatusJsonExporter(_tempDir));

        var vm = new TaskbarWidgetViewModel();

        // Auth error without snapshot
        runner.NextResult = AgyCliResult.Failure("Not signed in. Run agy login.");
        await service.RefreshNowAsync();
        vm.SyncFromService(service);
        Assert.True(vm.HasErrorWithoutData);
        Assert.Equal("Sign in", vm.ErrorShortText);

        // Generic error without snapshot
        runner.NextResult = AgyCliResult.Failure("Network timeout.");
        await service.RefreshNowAsync();
        vm.SyncFromService(service);
        Assert.True(vm.HasErrorWithoutData);
        Assert.Equal("Quota !", vm.ErrorShortText);

        // Valid snapshot without weekly bucket (Remaining mode)
        runner.NextResult = AgyCliResult.Success(0, BuildJson(0.70, includeWeekly: false, now), "");
        await service.RefreshNowAsync();
        vm.SyncFromService(service);
        Assert.False(vm.HasErrorWithoutData);
        Assert.False(vm.IsStale);
        Assert.Equal("70%", vm.FiveHourValueText);
        Assert.False(vm.HasWeeklyData);

        // Used mode
        service.UpdateSettings(service.Settings with { DisplayMode = UsageDisplayMode.Used });
        vm.SyncFromService(service);
        Assert.Equal("30%", vm.FiveHourValueText);
        Assert.Equal(0.30, vm.FiveHourFillFraction, precision: 2);

        // Error with cached snapshot marks stale
        runner.NextResult = AgyCliResult.Failure("Temporary failure");
        await service.RefreshNowAsync();
        vm.SyncFromService(service);
        Assert.False(vm.HasErrorWithoutData);
        Assert.True(vm.IsStale);
    }

    [Fact]
    public async Task FlyoutViewModel_SupportsTenMinuteIntervalAndReusesUnchangedGroups()
    {
        var now = new DateTimeOffset(2026, 12, 27, 10, 0, 0, TimeSpan.Zero);
        var store = new SettingsStore(_tempDir);
        var runner = new FakeCliRunner
        {
            NextResult = AgyCliResult.Success(0, BuildJson(0.80, includeWeekly: true, now), "")
        };
        using var service = new QuotaMonitorService(
            runner,
            store,
            clock: () => now,
            historyStore: new QuotaHistoryStore(_tempDir),
            statusExporter: new StatusJsonExporter(_tempDir));
        await service.RefreshNowAsync();

        using var themeManager = new ThemeManager();
        var vm = new FlyoutViewModel(service, themeManager, () => { }, () => { }, hasSessionThemeOverride: false);

        // 10-minute interval parity
        vm.SelectedPollInterval = 10;
        Assert.True(vm.IsPoll10);
        Assert.False(vm.IsPoll5);

        // Sync with unchanged snapshot and display mode preserves existing group instance
        Assert.Single(vm.Groups);
        var initialGroup = vm.Groups[0];
        vm.SyncFromService();
        Assert.Same(initialGroup, vm.Groups[0]);

        // Changing display mode rebuilds group instances with updated display text
        vm.SelectedDisplayMode = UsageDisplayMode.Used;
        vm.SyncFromService();
        Assert.NotSame(initialGroup, vm.Groups[0]);
        Assert.Contains("used", vm.Groups[0].Buckets[0].DisplayPercentText, StringComparison.OrdinalIgnoreCase);
    }

    private static string BuildJson(double fiveHourFraction, bool includeWeekly, DateTimeOffset nowUtc)
    {
        var weeklyReset = nowUtc.AddDays(5).UtcDateTime.ToString("O");
        var fiveHourReset = nowUtc.AddHours(4).UtcDateTime.ToString("O");
        var weeklyJson = includeWeekly
            ? $$"""
              ,{"id":"gemini-weekly","name":"Weekly Limit Remaining","window":"weekly","remaining_fraction":0.90,"reset_time":"{{weeklyReset}}"}
              """
            : string.Empty;

        return $$"""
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
                          "reset_time": "{{fiveHourReset}}"
                        }{{weeklyJson}}
                      ]
                    }
                  ]
                }
              }
            }
            """;
    }

    private sealed class FakeCliRunner : IAgyCliRunner
    {
        public AgyCliResult NextResult { get; set; } = AgyCliResult.Failure("Not configured");

        public Task<AgyCliResult> FetchUsageJsonAsync(string? customExecutablePath, CancellationToken cancellationToken) =>
            Task.FromResult(NextResult);
    }
}
