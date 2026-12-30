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

        // Timeout error without snapshot
        runner.NextResult = AgyCliResult.Failure("Network timeout.");
        await service.RefreshNowAsync();
        vm.SyncFromService(service);
        Assert.True(vm.HasErrorWithoutData);
        Assert.Equal("Timeout", vm.ErrorShortText);
        Assert.True(vm.IsErrorWarning);

        // Generic error without snapshot
        runner.NextResult = AgyCliResult.Failure("Unexpected glitch");
        await service.RefreshNowAsync();
        vm.SyncFromService(service);
        Assert.True(vm.HasErrorWithoutData);
        Assert.Equal("Quota !", vm.ErrorShortText);
        Assert.False(vm.IsErrorWarning);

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

    [Fact]
    public async Task FlyoutAndTaskbarViewModels_ExposeStructuredErrorStatesAndRecover()
    {
        var now = new DateTimeOffset(2026, 12, 30, 5, 0, 0, TimeSpan.Zero);
        var connectivity = new FakeConnectivityChecker(isOnline: true);
        var store = new SettingsStore(_tempDir);
        var runner = new FakeCliRunner();
        using var service = new QuotaMonitorService(
            runner,
            store,
            clock: () => now,
            historyStore: new QuotaHistoryStore(_tempDir),
            statusExporter: new StatusJsonExporter(_tempDir),
            connectivityChecker: connectivity);

        using var themeManager = new ThemeManager();
        var flyoutVm = new FlyoutViewModel(service, themeManager, () => { }, () => { }, hasSessionThemeOverride: false);
        var pillVm = new TaskbarWidgetViewModel();

        // Offline
        connectivity.IsOnline = false;
        await service.RefreshNowAsync();
        flyoutVm.SyncFromService();
        pillVm.SyncFromService(service);
        Assert.Equal(QuotaErrorKind.Offline, flyoutVm.ErrorKind);
        Assert.Equal("No internet connection", flyoutVm.ErrorTitle);
        Assert.True(flyoutVm.IsWarningBanner);
        Assert.Equal("Waiting for network", flyoutVm.AutoRefreshStatusText);
        Assert.Equal("Offline", pillVm.ErrorShortText);
        Assert.True(pillVm.IsErrorWarning);

        // CLI not installed
        connectivity.IsOnline = true;
        runner.NextResult = AgyCliResult.Failure("agy.exe not found", errorKind: QuotaErrorKind.CliNotInstalled);
        await service.RefreshNowAsync();
        flyoutVm.SyncFromService();
        pillVm.SyncFromService(service);
        Assert.Equal(QuotaErrorKind.CliNotInstalled, flyoutVm.ErrorKind);
        Assert.False(flyoutVm.IsWarningBanner);
        Assert.True(flyoutVm.HasErrorAction);
        Assert.Equal("Install CLI", flyoutVm.ErrorActionLabel);
        Assert.True(flyoutVm.HasSecondaryErrorAction);
        Assert.Equal("Copy Install Cmd", flyoutVm.SecondaryErrorActionLabel);
        Assert.Equal("No CLI", pillVm.ErrorShortText);
        Assert.False(pillVm.IsErrorWarning);

        // Auth required
        runner.NextResult = AgyCliResult.Failure("Not signed in. Run agy login.");
        await service.RefreshNowAsync();
        flyoutVm.SyncFromService();
        pillVm.SyncFromService(service);
        Assert.Equal(QuotaErrorKind.AuthRequired, flyoutVm.ErrorKind);
        Assert.True(flyoutVm.HasErrorAction);
        Assert.Equal("Open 'agy login'", flyoutVm.ErrorActionLabel);
        Assert.True(flyoutVm.HasSecondaryErrorAction);
        Assert.Equal("Copy 'agy login'", flyoutVm.SecondaryErrorActionLabel);
        Assert.Equal("Sign in", pillVm.ErrorShortText);

        // Server unavailable
        runner.NextResult = AgyCliResult.Failure("503 Service Unavailable");
        await service.RefreshNowAsync();
        flyoutVm.SyncFromService();
        pillVm.SyncFromService(service);
        Assert.Equal(QuotaErrorKind.ServerUnavailable, flyoutVm.ErrorKind);
        Assert.False(flyoutVm.IsWarningBanner);
        Assert.False(flyoutVm.HasErrorAction);
        Assert.Equal("Server !", pillVm.ErrorShortText);

        // Rate limited
        runner.NextResult = AgyCliResult.Failure("429 Too Many Requests");
        await service.RefreshNowAsync();
        flyoutVm.SyncFromService();
        pillVm.SyncFromService(service);
        Assert.Equal(QuotaErrorKind.RateLimited, flyoutVm.ErrorKind);
        Assert.True(flyoutVm.IsWarningBanner);
        Assert.Equal("Limit !", pillVm.ErrorShortText);

        // Recovery clears error state cleanly
        runner.NextResult = AgyCliResult.Success(0, BuildJson(0.75, includeWeekly: true, now), "");
        await service.RefreshNowAsync();
        flyoutVm.SyncFromService();
        pillVm.SyncFromService(service);
        Assert.False(flyoutVm.HasError);
        Assert.Equal(QuotaErrorKind.None, flyoutVm.ErrorKind);
        Assert.False(pillVm.HasErrorWithoutData);
        Assert.Equal("75%", pillVm.FiveHourValueText);
    }

    private sealed class FakeConnectivityChecker : INetworkConnectivityChecker
    {
        public FakeConnectivityChecker(bool isOnline) => IsOnline = isOnline;
        public bool IsOnline { get; set; }
        public event EventHandler<bool>? ConnectivityChanged { add { } remove { } }
        public bool IsNetworkAvailable() => IsOnline;
        public void Dispose() { }
    }

    private sealed class FakeCliRunner : IAgyCliRunner
    {
        public AgyCliResult NextResult { get; set; } = AgyCliResult.Failure("Not configured");

        public Task<AgyCliResult> FetchUsageJsonAsync(string? customExecutablePath, CancellationToken cancellationToken) =>
            Task.FromResult(NextResult);
    }
}
