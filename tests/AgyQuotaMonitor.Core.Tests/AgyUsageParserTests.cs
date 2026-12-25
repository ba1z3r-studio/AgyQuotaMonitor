using AgyQuotaMonitor.Core.Models;
using AgyQuotaMonitor.Core.Parsing;

namespace AgyQuotaMonitor.Core.Tests;

public sealed class AgyUsageParserTests
{
    private const string SampleLiveJson = """
        {"conversation_id":"","status":"SUCCESS","response":"Gemini Models\tWeekly Limit Remaining\t92%\t2026-12-20T00:44:33Z\nGemini Models\tFive Hour Limit Remaining\t78%\t2026-12-13T07:41:44Z\nClaude and GPT models\tWeekly Limit Remaining\t100%\t\nClaude and GPT models\tFive Hour Limit Remaining\t100%\t\n","duration_seconds":0,"num_turns":0,"usage":{"input_tokens":0,"output_tokens":0,"thinking_tokens":0,"cache_read_tokens":0,"total_tokens":0},"command":{"name":"usage","data":{"description":"Within each group, models share a weekly limit and a 5-hour limit.","groups":[{"name":"Gemini Models","description":"Models within this group: Gemini 4 Neon, Gemini 4 Carbon","buckets":[{"id":"gemini-weekly","name":"Weekly Limit Remaining","description":"You have used some of your weekly limit.","window":"weekly","remaining_fraction":0.9246,"reset_time":"2026-12-20T00:44:33Z"},{"id":"gemini-5h","name":"Five Hour Limit Remaining","description":"You have used some of your 5-hour limit.","window":"5h","remaining_fraction":0.7814,"reset_time":"2026-12-13T07:41:44Z"}]},{"name":"Claude and GPT models","description":"Models within this group: Claude Opus 5.5, Claude Sonnet 5.5","buckets":[{"id":"3p-weekly","name":"Weekly Limit Remaining","window":"weekly","remaining_fraction":1},{"id":"3p-5h","name":"Five Hour Limit Remaining","window":"5h","remaining_fraction":1}]}]}}}
        """;

    [Fact]
    public void Parse_ValidLiveJson_ExtractsGroupsBucketsAndSorts5hFirst()
    {
        var now = new DateTimeOffset(2026, 12, 13, 3, 30, 0, TimeSpan.Zero);
        var result = AgyUsageParser.Parse(SampleLiveJson, now);

        Assert.True(result.IsSuccess);
        Assert.NotNull(result.Snapshot);
        Assert.Equal(2, result.Snapshot.Groups.Count);

        var gemini = result.Snapshot.Groups[0];
        Assert.Equal("Gemini Models", gemini.Name);
        Assert.Equal(2, gemini.Buckets.Count);
        Assert.Equal("5h", gemini.Buckets[0].Window);
        Assert.Equal(78, gemini.Buckets[0].RemainingPercent);
        Assert.Equal(QuotaHealthStatus.Healthy, gemini.Buckets[0].HealthStatus);
        Assert.NotNull(gemini.Buckets[0].ResetTimeUtc);

        Assert.Equal("weekly", gemini.Buckets[1].Window);
        Assert.Equal(92, gemini.Buckets[1].RemainingPercent);

        var claude = result.Snapshot.Groups[1];
        Assert.Equal(100, claude.Buckets[0].RemainingPercent);
        Assert.Null(claude.Buckets[0].ResetTimeUtc);
    }

    [Fact]
    public void Parse_TsvFallback_ParsesWithoutCommandData()
    {
        var tsv = "Gemini Models\tWeekly Limit Remaining\t45%\t2026-12-20T00:44:33Z\nGemini Models\tFive Hour Limit Remaining\t15%\t2026-12-13T07:41:44Z\n";
        var result = AgyUsageParser.Parse(tsv, DateTimeOffset.UtcNow);

        Assert.True(result.IsSuccess);
        Assert.NotNull(result.Snapshot);
        var buckets = result.Snapshot.Groups[0].Buckets;
        Assert.Equal("5h", buckets[0].Window);
        Assert.Equal(15, buckets[0].RemainingPercent);
        Assert.Equal(QuotaHealthStatus.Critical, buckets[0].HealthStatus);
        Assert.Equal(QuotaHealthStatus.Low, buckets[1].HealthStatus);
    }

    [Fact]
    public void Parse_NotLoggedInOutput_ReturnsActionableAuthMessage()
    {
        var result = AgyUsageParser.Parse("Error: user is not logged in. Please run agy login.", DateTimeOffset.UtcNow);

        Assert.False(result.IsSuccess);
        Assert.Contains("agy login", result.ErrorMessage, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Parse_EmptyOrInvalidJson_ReturnsFailure()
    {
        var emptyResult = AgyUsageParser.Parse("   ", DateTimeOffset.UtcNow);
        Assert.False(emptyResult.IsSuccess);

        var badJsonResult = AgyUsageParser.Parse("{not-valid-json", DateTimeOffset.UtcNow);
        Assert.False(badJsonResult.IsSuccess);
    }

    [Fact]
    public void Parse_ValidJsonMentioningAgyLoginInDescription_StillSucceeds()
    {
        const string json = """
            {"status":"SUCCESS","command":{"name":"usage","data":{"description":"Run agy login only if expired.","groups":[{"name":"Gemini Models","buckets":[{"id":"gemini-5h","name":"Five Hour Limit","window":"5h","remaining_fraction":0.64,"reset_time":"2026-12-13T07:41:44Z"}]}]}}}
            """;

        var result = AgyUsageParser.Parse(json, DateTimeOffset.UtcNow);
        Assert.True(result.IsSuccess);
        Assert.NotNull(result.Snapshot);
        Assert.Equal(64, result.Snapshot.GetLowestFiveHourBucket()!.RemainingPercent);
    }

    [Fact]
    public void Parse_LogNoiseWithBracesBeforeJson_ExtractsValidPayload()
    {
        const string noisyOutput = """
            [debug] context={session:123}
            {"status":"SUCCESS","command":{"name":"usage","data":{"groups":[{"name":"Gemini Models","buckets":[{"id":"gemini-5h","name":"Five Hour Limit","window":"5h","remaining_fraction":0.55}]}]}}}
            [debug] done={ok:true}
            """;

        var result = AgyUsageParser.Parse(noisyOutput, DateTimeOffset.UtcNow);
        Assert.True(result.IsSuccess);
        Assert.NotNull(result.Snapshot);
        Assert.Equal(55, result.Snapshot.GetLowestFiveHourBucket()!.RemainingPercent);
    }

    [Fact]
    public void Parse_MissingRemainingFraction_ReturnsFailureInsteadOfZeroPercent()
    {
        const string missingFractionJson = """
            {"status":"SUCCESS","command":{"name":"usage","data":{"groups":[{"name":"Gemini Models","buckets":[{"id":"gemini-5h","name":"Five Hour Limit","window":"5h"}]}]}}}
            """;

        var result = AgyUsageParser.Parse(missingFractionJson, DateTimeOffset.UtcNow);
        Assert.False(result.IsSuccess);
        Assert.Contains("remaining_fraction", result.ErrorMessage, StringComparison.OrdinalIgnoreCase);
    }
}
