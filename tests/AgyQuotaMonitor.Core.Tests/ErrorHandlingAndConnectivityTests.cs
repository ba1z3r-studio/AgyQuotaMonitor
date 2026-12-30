using System.Net;
using System.Net.NetworkInformation;
using System.Text.Json;
using AgyQuotaMonitor.Core.Formatting;
using AgyQuotaMonitor.Core.Models;
using AgyQuotaMonitor.Core.Parsing;
using AgyQuotaMonitor.Core.Services;

namespace AgyQuotaMonitor.Core.Tests;

public sealed class ErrorHandlingAndConnectivityTests : IDisposable
{
    private readonly string _tempDir;

    public ErrorHandlingAndConnectivityTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "AgyQuotaMonitorErrorTests", Guid.NewGuid().ToString("N"));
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

    [Theory]
    [InlineData("agy.exe not found", QuotaErrorKind.CliNotInstalled, "No CLI", QuotaErrorActionKind.InstallCli)]
    [InlineData("'agy' is not recognized as an internal or external command", QuotaErrorKind.CliNotInstalled, "No CLI", QuotaErrorActionKind.InstallCli)]
    [InlineData("CustomAgyPath must point to an existing agy.exe executable.", QuotaErrorKind.InvalidCustomPath, "Bad path", QuotaErrorActionKind.None)]
    [InlineData("Unable to launch agy.exe: access is denied", QuotaErrorKind.ProcessLaunchFailed, "Launch !", QuotaErrorActionKind.None)]
    [InlineData("Error: not logged in. Run agy login", QuotaErrorKind.AuthRequired, "Sign in", QuotaErrorActionKind.SignInHelp)]
    [InlineData("HTTP 401 Unauthorized", QuotaErrorKind.AuthRequired, "Sign in", QuotaErrorActionKind.SignInHelp)]
    [InlineData("HTTP 429 Too Many Requests", QuotaErrorKind.RateLimited, "Limit !", QuotaErrorActionKind.None)]
    [InlineData("RESOURCE_EXHAUSTED: rate limit exceeded", QuotaErrorKind.RateLimited, "Limit !", QuotaErrorActionKind.None)]
    [InlineData("Request timed out after 15s", QuotaErrorKind.Timeout, "Timeout", QuotaErrorActionKind.None)]
    [InlineData("dial tcp: lookup api.example.com: no such host", QuotaErrorKind.Offline, "Offline", QuotaErrorActionKind.None)]
    [InlineData("getaddrinfo ENOTFOUND", QuotaErrorKind.Offline, "Offline", QuotaErrorActionKind.None)]
    [InlineData("network is unreachable", QuotaErrorKind.Offline, "Offline", QuotaErrorActionKind.None)]
    [InlineData("HTTP 500 Internal Server Error", QuotaErrorKind.ServerUnavailable, "Server !", QuotaErrorActionKind.None)]
    [InlineData("502 Bad Gateway", QuotaErrorKind.ServerUnavailable, "Server !", QuotaErrorActionKind.None)]
    [InlineData("503 Service Unavailable", QuotaErrorKind.ServerUnavailable, "Server !", QuotaErrorActionKind.None)]
    [InlineData("504 Gateway Timeout", QuotaErrorKind.Timeout, "Timeout", QuotaErrorActionKind.None)]
    [InlineData("<html><body>502</body></html>", QuotaErrorKind.ServerUnavailable, "Server !", QuotaErrorActionKind.None)]
    [InlineData("rpc error: code = Unavailable desc = server down", QuotaErrorKind.ServerUnavailable, "Server !", QuotaErrorActionKind.None)]
    [InlineData("connectex: connection refused", QuotaErrorKind.ServerUnavailable, "Server !", QuotaErrorActionKind.None)]
    [InlineData("Some totally unexpected glitch", QuotaErrorKind.Unknown, "Quota !", QuotaErrorActionKind.None)]
    public void Classifier_MapsCliFailuresToExpectedKinds(
        string message,
        QuotaErrorKind expectedKind,
        string expectedPillText,
        QuotaErrorActionKind expectedAction)
    {
        var result = AgyCliResult.Failure(message);
        var info = QuotaErrorClassifier.ClassifyCliFailure(result, isNetworkAvailable: true);

        Assert.Equal(expectedKind, info.Kind);
        Assert.Equal(expectedPillText, info.ShortPillText);
        Assert.Equal(expectedAction, info.RecommendedAction);
    }

    [Fact]
    public void Classifier_StripsAnsiAndHandlesOfflineOverrideOnTimeoutAndFailure()
    {
        var ansiError = "\u001b[31mError:\u001b[0m agy.exe not found";
        var cliInfo = QuotaErrorClassifier.ClassifyCliFailure(AgyCliResult.Failure(ansiError), isNetworkAvailable: true);
        Assert.Equal(QuotaErrorKind.CliNotInstalled, cliInfo.Kind);
        Assert.DoesNotContain("\u001b", cliInfo.TechnicalDetails, StringComparison.Ordinal);

        var timeoutOffline = QuotaErrorClassifier.ClassifyCliFailure(
            AgyCliResult.Failure("agy usage timed out after 15 seconds.", errorKind: QuotaErrorKind.Timeout),
            isNetworkAvailable: false);
        Assert.Equal(QuotaErrorKind.Offline, timeoutOffline.Kind);

        var unknownOffline = QuotaErrorClassifier.ClassifyCliFailure(
            AgyCliResult.Failure("exit code 1"),
            isNetworkAvailable: false);
        Assert.Equal(QuotaErrorKind.Offline, unknownOffline.Kind);

        var explicitCliMissingOffline = QuotaErrorClassifier.ClassifyCliFailure(
            AgyCliResult.Failure("agy.exe not found", errorKind: QuotaErrorKind.CliNotInstalled),
            isNetworkAvailable: false);
        Assert.Equal(QuotaErrorKind.CliNotInstalled, explicitCliMissingOffline.Kind);
    }

    [Fact]
    public void Classifier_CliNotInstalled_TailorsGuidanceWhenDesktopAppDetected()
    {
        var desktopMissing = QuotaErrorClassifier.ClassifyCliFailure(
            AgyCliResult.Failure("agy.exe not found", errorKind: QuotaErrorKind.CliNotInstalled),
            isNetworkAvailable: true,
            isDesktopAppDetected: true);
        Assert.Equal(QuotaErrorKind.CliNotInstalled, desktopMissing.Kind);
        Assert.True(desktopMissing.IsDesktopAppDetected);
        Assert.Contains("one-time setup", desktopMissing.Title, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Desktop App", desktopMissing.Summary, StringComparison.OrdinalIgnoreCase);

        var standardMissing = QuotaErrorClassifier.ClassifyCliFailure(
            AgyCliResult.Failure("agy.exe not found", errorKind: QuotaErrorKind.CliNotInstalled),
            isNetworkAvailable: true,
            isDesktopAppDetected: false);
        Assert.False(standardMissing.IsDesktopAppDetected);
        Assert.Equal("Antigravity CLI not found", standardMissing.Title);
    }

    [Fact]
    public async Task QuotaMonitorService_AutoDetectsCliInstallAndRefreshesToHealthy()
    {
        var now = new DateTimeOffset(2026, 12, 30, 8, 0, 0, TimeSpan.Zero);
        var connectivity = new FakeConnectivityChecker(isOnline: true);
        var cliInstalled = false;
        var runner = new FakeCliRunner
        {
            NextResult = AgyCliResult.Failure("agy.exe not found", errorKind: QuotaErrorKind.CliNotInstalled)
        };
        var recovered = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

        using var service = new QuotaMonitorService(
            runner,
            new SettingsStore(_tempDir),
            clock: () => now,
            historyStore: new QuotaHistoryStore(_tempDir),
            statusExporter: new StatusJsonExporter(_tempDir),
            connectivityChecker: connectivity,
            isDesktopAppInstalled: () => true,
            isCliInstalled: _ => cliInstalled,
            cliInstallWatchInterval: TimeSpan.FromMilliseconds(25));

        service.StateChanged += (_, _) =>
        {
            if (service.LastErrorInfo is null && service.CurrentSnapshot is not null)
            {
                recovered.TrySetResult(true);
            }
        };

        await service.RefreshNowAsync();
        Assert.Equal(QuotaErrorKind.CliNotInstalled, service.LastErrorInfo?.Kind);
        Assert.True(service.LastErrorInfo?.IsDesktopAppDetected);

        runner.NextResult = AgyCliResult.Success(0, BuildJson(0.91, now), "");
        cliInstalled = true;

        await recovered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Null(service.LastErrorInfo);
        Assert.Equal(91, service.CurrentSnapshot?.GetLowestFiveHourBucket()?.RemainingPercent);
    }

    [Fact]
    public void Classifier_ParseFailureDetectsServerHtmlAndPreservesParseMessage()
    {
        var htmlResult = AgyCliResult.Success(0, "<!DOCTYPE html><html>503 Service Unavailable</html>", "");
        var htmlInfo = QuotaErrorClassifier.ClassifyParseFailure(
            QuotaParseResult.Failure("Unexpected output format from agy usage."),
            htmlResult,
            isNetworkAvailable: true);
        Assert.Equal(QuotaErrorKind.ServerUnavailable, htmlInfo.Kind);

        var parseInfo = QuotaErrorClassifier.ClassifyParseFailure(
            QuotaParseResult.Failure("Bucket 'Five Hour Limit' is missing a valid remaining_fraction."),
            AgyCliResult.Success(0, "{}", ""),
            isNetworkAvailable: true);
        Assert.Equal(QuotaErrorKind.ParseError, parseInfo.Kind);
        Assert.Contains("remaining_fraction", parseInfo.Summary, StringComparison.Ordinal);
    }

    [Fact]
    public void Classifier_StatusCodeCheckDoesNotFalseMatchInsideLargerNumbers()
    {
        var info = QuotaErrorClassifier.ClassifyCliFailure(
            AgyCliResult.Failure("exit status 15002 from helper"),
            isNetworkAvailable: true);
        Assert.Equal(QuotaErrorKind.Unknown, info.Kind);

        var server503 = QuotaErrorClassifier.ClassifyCliFailure(
            AgyCliResult.Failure("upstream returned status 503"),
            isNetworkAvailable: true);
        Assert.Equal(QuotaErrorKind.ServerUnavailable, server503.Kind);
    }

    [Fact]
    public void HasRoutableNetworkInterface_FiltersVirtualLoopbackTunnelAndEmptyGateways()
    {
        var wifiDirectOnly = new[]
        {
            new NetworkInterfaceSnapshot(OperationalStatus.Up, NetworkInterfaceType.Wireless80211, []),
            new NetworkInterfaceSnapshot(OperationalStatus.Up, NetworkInterfaceType.Loopback, [IPAddress.Loopback]),
            new NetworkInterfaceSnapshot(OperationalStatus.Up, NetworkInterfaceType.Tunnel, [IPAddress.Parse("10.0.0.1")]),
            new NetworkInterfaceSnapshot(OperationalStatus.Down, NetworkInterfaceType.Ethernet, [IPAddress.Parse("192.168.1.1")]),
            new NetworkInterfaceSnapshot(OperationalStatus.Up, NetworkInterfaceType.Ethernet, [IPAddress.Any, IPAddress.None, IPAddress.IPv6Any])
        };
        Assert.False(SystemNetworkConnectivityChecker.HasRoutableNetworkInterface(wifiDirectOnly));

        var withGateway = new[]
        {
            new NetworkInterfaceSnapshot(OperationalStatus.Up, NetworkInterfaceType.Wireless80211, []),
            new NetworkInterfaceSnapshot(OperationalStatus.Up, NetworkInterfaceType.Ethernet, [IPAddress.Parse("192.168.101.1")])
        };
        Assert.True(SystemNetworkConnectivityChecker.HasRoutableNetworkInterface(withGateway));
    }

    [Fact]
    public void AdaptiveCadencePolicy_ComputeErrorBackoff_HandlesAllKindsAndBattery()
    {
        Assert.Equal(TimeSpan.FromMinutes(2), AdaptiveCadencePolicy.ComputeErrorBackoff(QuotaErrorKind.Offline, 1, false));
        Assert.Equal(TimeSpan.FromMinutes(5), AdaptiveCadencePolicy.ComputeErrorBackoff(QuotaErrorKind.Offline, 3, false));
        Assert.Equal(TimeSpan.FromMinutes(10), AdaptiveCadencePolicy.ComputeErrorBackoff(QuotaErrorKind.Offline, 1, true));

        Assert.Equal(TimeSpan.FromMinutes(5), AdaptiveCadencePolicy.ComputeErrorBackoff(QuotaErrorKind.RateLimited, 1, false));
        Assert.Equal(TimeSpan.FromMinutes(10), AdaptiveCadencePolicy.ComputeErrorBackoff(QuotaErrorKind.RateLimited, 2, false));
        Assert.Equal(TimeSpan.FromMinutes(30), AdaptiveCadencePolicy.ComputeErrorBackoff(QuotaErrorKind.RateLimited, 8, false));

        Assert.Equal(TimeSpan.FromMinutes(5), AdaptiveCadencePolicy.ComputeErrorBackoff(QuotaErrorKind.CliNotInstalled, 1, false));
        Assert.Equal(TimeSpan.FromMinutes(15), AdaptiveCadencePolicy.ComputeErrorBackoff(QuotaErrorKind.AuthRequired, 2, false));
        Assert.Equal(TimeSpan.FromMinutes(30), AdaptiveCadencePolicy.ComputeErrorBackoff(QuotaErrorKind.InvalidCustomPath, 2, true));

        Assert.Equal(TimeSpan.FromMinutes(1), AdaptiveCadencePolicy.ComputeErrorBackoff(QuotaErrorKind.ServerUnavailable, 1, false));
        Assert.Equal(TimeSpan.FromMinutes(2), AdaptiveCadencePolicy.ComputeErrorBackoff(QuotaErrorKind.Timeout, 2, false));
        Assert.Equal(TimeSpan.FromMinutes(15), AdaptiveCadencePolicy.ComputeErrorBackoff(QuotaErrorKind.ServerUnavailable, 10, false));
        Assert.Equal(TimeSpan.FromMinutes(30), AdaptiveCadencePolicy.ComputeErrorBackoff(QuotaErrorKind.ServerUnavailable, 10, true));
    }

    [Fact]
    public async Task QuotaMonitorService_OfflinePreflightSkipsCliAndExportsOfflineStatus()
    {
        var now = new DateTimeOffset(2026, 12, 30, 5, 0, 0, TimeSpan.Zero);
        var connectivity = new FakeConnectivityChecker(isOnline: true);
        var runner = new FakeCliRunner
        {
            NextResult = AgyCliResult.Success(0, BuildJson(0.75, now), "")
        };

        using var service = CreateService(runner, connectivity, () => now);
        await service.RefreshNowAsync();
        Assert.Equal(1, runner.CallCount);
        Assert.False(service.IsOffline);

        connectivity.SetOnline(false, raiseEvent: false);
        await service.RefreshNowAsync();

        Assert.Equal(1, runner.CallCount); // Skipped CLI while offline
        Assert.True(service.IsOffline);
        Assert.Equal(QuotaErrorKind.Offline, service.LastErrorInfo?.Kind);
        Assert.Equal(1, service.ConsecutiveFailureCount);
        Assert.NotNull(service.CurrentSnapshot); // Preserved cached snapshot

        using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(_tempDir, "status.json")));
        Assert.Equal("offline", doc.RootElement.GetProperty("status").GetString());
        Assert.Equal("offline", doc.RootElement.GetProperty("errorKind").GetString());
        Assert.True(doc.RootElement.GetProperty("isStale").GetBoolean());
    }

    [Fact]
    public async Task QuotaMonitorService_ConnectivityEventsTransitionOfflineAndRecoverOnReconnect()
    {
        var now = new DateTimeOffset(2026, 12, 30, 5, 0, 0, TimeSpan.Zero);
        var connectivity = new FakeConnectivityChecker(isOnline: true);
        var runner = new FakeCliRunner
        {
            NextResult = AgyCliResult.Success(0, BuildJson(0.82, now), "")
        };

        using var service = CreateService(runner, connectivity, () => now);
        var offlineObserved = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var recoveredObserved = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

        service.StateChanged += (_, _) =>
        {
            if (service.IsOffline)
            {
                offlineObserved.TrySetResult(true);
            }
            else if (offlineObserved.Task.IsCompleted && service.LastErrorInfo is null && service.CurrentSnapshot is not null)
            {
                recoveredObserved.TrySetResult(true);
            }
        };

        // Disconnect triggers immediate Offline state without running CLI
        connectivity.SetOnline(false, raiseEvent: true);
        await offlineObserved.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(0, runner.CallCount);
        Assert.True(service.IsOffline);

        // Reconnect triggers immediate background refresh and clears Offline state
        connectivity.SetOnline(true, raiseEvent: true);
        await recoveredObserved.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(1, runner.CallCount);
        Assert.False(service.IsOffline);
        Assert.Null(service.LastErrorInfo);
        Assert.Equal(0, service.ConsecutiveFailureCount);
    }

    [Fact]
    public async Task QuotaMonitorService_RefreshIfStaleAsync_RetriesErrorsExceptRateLimited()
    {
        var now = new DateTimeOffset(2026, 12, 30, 5, 0, 0, TimeSpan.Zero);
        var connectivity = new FakeConnectivityChecker(isOnline: true);
        var runner = new FakeCliRunner
        {
            NextResult = AgyCliResult.Success(0, BuildJson(0.80, now), "")
        };

        using var service = CreateService(runner, connectivity, () => now);
        await service.RefreshNowAsync();
        Assert.Equal(1, runner.CallCount);

        // Server error with fresh snapshot SHOULD retry immediately
        runner.NextResult = AgyCliResult.Failure("503 Service Unavailable");
        await service.RefreshNowAsync();
        Assert.Equal(2, runner.CallCount);
        Assert.Equal(QuotaErrorKind.ServerUnavailable, service.LastErrorInfo?.Kind);

        runner.NextResult = AgyCliResult.Failure("429 Too Many Requests");
        await service.RefreshIfStaleAsync(TimeSpan.FromMinutes(10));
        Assert.Equal(3, runner.CallCount);
        Assert.Equal(QuotaErrorKind.RateLimited, service.LastErrorInfo?.Kind);

        // RateLimited with fresh snapshot should NOT hammer the API again
        await service.RefreshIfStaleAsync(TimeSpan.FromMinutes(10));
        Assert.Equal(3, runner.CallCount);
    }

    [Fact]
    public void QuotaFormatter_IncludesStructuredErrorStatusInTooltipWithinLimit()
    {
        var offlineInfo = QuotaErrorClassifier.CreateOffline();
        var noSnapTooltip = QuotaFormatter.FormatTrayTooltip(null, offlineInfo.Summary, false, errorInfo: offlineInfo);
        Assert.Contains("No internet connection", noSnapTooltip, StringComparison.Ordinal);
        Assert.True(noSnapTooltip.Length <= QuotaFormatter.MaxTrayTooltipLength);

        var snap = new QuotaSnapshot(DateTimeOffset.UtcNow, null,
        [
            new QuotaGroup("Gemini Models", null, [new QuotaBucket("gemini-5h", "Five Hour", "5h", 0.72, null, null)])
        ]);
        var cachedTooltip = QuotaFormatter.FormatTrayTooltip(snap, offlineInfo.Summary, false, errorInfo: offlineInfo);
        Assert.Contains("Offline (cached)", cachedTooltip, StringComparison.Ordinal);
        Assert.True(cachedTooltip.Length <= QuotaFormatter.MaxTrayTooltipLength);
    }

    private QuotaMonitorService CreateService(
        IAgyCliRunner runner,
        INetworkConnectivityChecker connectivity,
        Func<DateTimeOffset> clock)
    {
        var store = new SettingsStore(_tempDir);
        return new QuotaMonitorService(
            runner,
            store,
            clock: clock,
            historyStore: new QuotaHistoryStore(_tempDir),
            statusExporter: new StatusJsonExporter(_tempDir),
            connectivityChecker: connectivity);
    }

    private static string BuildJson(double fiveHourFraction, DateTimeOffset nowUtc) => $$"""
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
                      "reset_time": "{{nowUtc.AddHours(4).UtcDateTime:O}}"
                    }
                  ]
                }
              ]
            }
          }
        }
        """;

    private sealed class FakeConnectivityChecker : INetworkConnectivityChecker
    {
        private bool _isOnline;

        public FakeConnectivityChecker(bool isOnline) => _isOnline = isOnline;

        public event EventHandler<bool>? ConnectivityChanged;

        public bool IsNetworkAvailable() => _isOnline;

        public void SetOnline(bool isOnline, bool raiseEvent)
        {
            _isOnline = isOnline;
            if (raiseEvent)
            {
                ConnectivityChanged?.Invoke(this, isOnline);
            }
        }

        public void Dispose()
        {
        }
    }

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
