using System.IO;
using System.Text.Json.Nodes;
using QuotaBar.Clients;
using QuotaBar.Core;
using QuotaBar.UI;
using Xunit;

namespace QuotaBar.Tests;

public class UsageTests
{
    private static readonly TimeZoneInfo Tokyo = TimeZoneInfo.FindSystemTimeZoneById("Asia/Tokyo");
    private static readonly DateTimeOffset Now = new(2026, 11, 30, 15, 0, 0, TimeSpan.FromHours(9));

    [Fact]
    public void RemainingQuotaColorBoundaries()
    {
        Assert.Equal(QuotaLevel.Green, QuotaStyle.ForRemaining(26));
        Assert.Equal(QuotaLevel.Yellow, QuotaStyle.ForRemaining(25));
        Assert.Equal(QuotaLevel.Yellow, QuotaStyle.ForRemaining(11));
        Assert.Equal(QuotaLevel.Red, QuotaStyle.ForRemaining(10));
    }

    [Fact]
    public void CodexChoosesCodexBucketAndMatchesDurationInsteadOfPosition()
    {
        var result = JsonNode.Parse("""
        {"rateLimitsByLimitId":{"other":{"primary":{"usedPercent":99,"windowDurationMins":300}},
          "codex":{"primary":{"usedPercent":61,"windowDurationMins":10080,"resetsAt":1900000000},
                   "secondary":{"usedPercent":12,"windowDurationMins":300,"resetsAt":1900000000}}}}
        """)!.AsObject();
        var snapshot = UsageSnapshot.Codex(result, Now);
        Assert.Equal(12, snapshot.FiveHour!.UsedPercent);
        Assert.Equal(61, snapshot.Weekly!.UsedPercent);
    }

    [Fact]
    public void UnexpectedWindowIsNotMislabeledFiveHour()
    {
        var result = JsonNode.Parse("""{"rateLimits":{"primary":{"usedPercent":5,"windowDurationMins":60}}}""")!.AsObject();
        Assert.Throws<UsageException>(() => UsageSnapshot.Codex(result, Now));
    }

    [Theory]
    [InlineData("true")]
    [InlineData("\"5\"")]
    [InlineData("-1")]
    [InlineData("null")]
    public void MalformedPercentagesAndBooleanAreRejected(string value) =>
        Assert.Null(UsageWindow.Parse(JsonNode.Parse("{\"p\":" + value + "}"), "p", "r"));

    [Fact]
    public void ResetDoesNotShowOldPercentageOrAssumeZero()
    {
        var window = new UsageWindow(93, Now);
        Assert.Null(window.Percent(true, Now));
        Assert.Equal("—", UsageFormatting.Percentage(window, true, Now));
    }

    [Fact]
    public void RemainingAndCountdown()
    {
        var window = new UsageWindow(23.6, Now.AddHours(2));
        Assert.Equal(76, window.Percent(true, Now));
        Assert.Equal("あと2時間0分", UsageFormatting.Countdown(window.ResetsAt, Now));
        Assert.Equal("あと1日2時間", UsageFormatting.Countdown(Now.AddHours(26), Now));
    }

    [Fact]
    public void ClaudeParsesWindowsCliOutputWithCommaAndZone()
    {
        const string output = "You are currently using your subscription\r\n\r\n" +
            "Current session: 10% used · resets Nov 30, 4:39pm (Asia/Tokyo)\r\n" +
            "Current week (all models): 2% used · resets Dec 5, 8pm (Asia/Tokyo)\r\n" +
            "Current week (Fable): 50% used · resets Dec 5, 8pm (Asia/Tokyo)\r\n";
        var snapshot = ClaudeUsageParser.Parse(output, Now, Tokyo);
        Assert.Equal(10, snapshot.FiveHour!.UsedPercent);
        Assert.Equal(new DateTimeOffset(2026, 11, 30, 16, 39, 0, TimeSpan.FromHours(9)), snapshot.FiveHour.ResetsAt);
        Assert.Equal(2, snapshot.Weekly!.UsedPercent);
        Assert.Equal(new DateTimeOffset(2026, 12, 5, 20, 0, 0, TimeSpan.FromHours(9)), snapshot.Weekly.ResetsAt);
    }

    [Fact]
    public void ClaudeParsesOutputWithElapsedSegmentBeforeReset()
    {
        var now = new DateTimeOffset(2026, 12, 14, 23, 30, 0, TimeSpan.FromHours(9));
        const string output = "You are currently using your subscription to power your Claude Code usage\r\n\r\n" +
            "Current session: 64% used · 1h 44m of 5h · resets Dec 15, 2:30am (Asia/Tokyo)\r\n" +
            "Current week (all models): 70% used · day 6 of 7 · resets Dec 16, 9am (Asia/Tokyo)\r\n";
        var snapshot = ClaudeUsageParser.Parse(output, now, Tokyo);
        Assert.Equal(64, snapshot.FiveHour!.UsedPercent);
        Assert.Equal(new DateTimeOffset(2026, 12, 15, 2, 30, 0, TimeSpan.FromHours(9)), snapshot.FiveHour.ResetsAt);
        Assert.Equal(70, snapshot.Weekly!.UsedPercent);
        Assert.Equal(new DateTimeOffset(2026, 12, 16, 9, 0, 0, TimeSpan.FromHours(9)), snapshot.Weekly.ResetsAt);
    }

    [Fact]
    public void ClaudeParsesOutputWithElapsedSegmentAndNoReset()
    {
        const string output = "Current session: 0% used · 0m of 5h\n";
        var snapshot = ClaudeUsageParser.Parse(output, Now, Tokyo);
        Assert.Equal(0, snapshot.FiveHour!.UsedPercent);
        Assert.Null(snapshot.FiveHour.ResetsAt);
        Assert.Null(snapshot.Weekly);
    }

    [Fact]
    public void CodexRpcParserIgnoresServerRequestsWithMatchingId()
    {
        Assert.False(CodexClient.TryParseRpcResponse("""{"id":1,"method":"account/chatgptAuthTokens/refresh","params":{}}""", out _, out _, out _));
        Assert.False(CodexClient.TryParseRpcResponse("""{"method":"skills/changed","params":{}}""", out _, out _, out _));
        Assert.True(CodexClient.TryParseRpcResponse("""{"id":1,"result":{"userAgent":"quota_bar"}}""", out var id, out var result, out var error));
        Assert.Equal(1, id);
        Assert.NotNull(result);
        Assert.Null(error);
        Assert.True(CodexClient.TryParseRpcResponse("""{"id":2,"error":{"code":-32000,"message":"temporary error"}}""", out id, out result, out error));
        Assert.Equal(2, id);
        Assert.Null(result);
        Assert.NotNull(error);
        Assert.False(CodexClient.IsAuthenticationError(error));
        Assert.True(CodexClient.IsAuthenticationError(JsonNode.Parse("""{"message":"Unauthorized: login required"}""")));
    }

    [Fact]
    public void CodexRetriesTransientFailureAndFallsBackOnLaunchError()
    {
        var first = new CliCommand("first.exe");
        var second = new CliCommand("second.exe");
        var expected = new UsageSnapshot(Provider.Codex, Now) { FiveHour = new(10, Now.AddHours(2)) };

        var calls = 0;
        var recovered = CodexClient.ExecuteWithRetry([first], _ =>
        {
            calls++;
            if (calls == 1) throw new CodexClient.CodexTransientException("eof");
            return expected;
        }, TimeSpan.Zero);
        Assert.Equal(2, calls);
        Assert.Equal(expected, recovered);

        var tried = new List<string>();
        var fallback = CodexClient.ExecuteWithRetry([first, second], cmd =>
        {
            tried.Add(cmd.Path);
            if (cmd == first) throw new CodexClient.CodexTransientException("launch failed", skipRemainingAttemptsForCandidate: true);
            return expected;
        }, TimeSpan.Zero);
        Assert.Equal(["first.exe", "second.exe"], tried);
        Assert.Equal(expected, fallback);

        var authCalls = 0;
        Assert.Throws<UsageException>(() => CodexClient.ExecuteWithRetry([first, second], _ =>
        {
            authCalls++;
            throw new UsageException("login required");
        }, TimeSpan.Zero));
        Assert.Equal(1, authCalls);
    }

    [Fact]
    public void ClaudeResetFormats()
    {
        Assert.Equal(new DateTimeOffset(2026, 12, 1, 9, 0, 0, TimeSpan.Zero),
            ClaudeUsageParser.ResetDate("Dec 1 at 9am (UTC)", Now));
        // Time only and already past today -> tomorrow.
        Assert.Equal(new DateTimeOffset(2026, 12, 1, 14, 0, 0, TimeSpan.FromHours(9)),
            ClaudeUsageParser.ResetDate("2pm", Now, Tokyo));
        // Year rollover.
        var late = new DateTimeOffset(2026, 12, 30, 12, 0, 0, TimeSpan.FromHours(9));
        Assert.Equal(2027, ClaudeUsageParser.ResetDate("Jan 2, 1am (Asia/Tokyo)", late)!.Value.Year);
        Assert.Null(ClaudeUsageParser.ResetDate("13pm", Now, Tokyo));
        Assert.Null(ClaudeUsageParser.ResetDate("Mar 1, 1am", Now, Tokyo)); // too far ahead
    }

    [Fact]
    public void ClaudeWithoutQuotaFails() =>
        Assert.Throws<UsageException>(() => ClaudeUsageParser.Parse("Not logged in", Now));

    [Fact]
    public void ClaudeAuthenticationStatus()
    {
        Assert.Equal(ClaudeAuthentication.LoggedIn, ClaudeCli.ParseAuthentication("""{"loggedIn": true}"""));
        Assert.Equal(ClaudeAuthentication.LoggedOut, ClaudeCli.ParseAuthentication("""{"loggedIn": false}"""));
        Assert.Equal(ClaudeAuthentication.Unavailable, ClaudeCli.ParseAuthentication("oops"));
    }

    [Fact]
    public void AntigravityGroupsAndRemaining()
    {
        const string output = "Gemini Models\tFive Hour Limit Remaining\t84%\t2026-11-30T10:00:00Z\r\n" +
                              "Gemini Models\tWeekly Limit Remaining\t66%\t2026-12-05T00:00:00Z\n" +
                              "Claude/GPT Models\tFive Hour Limit Remaining\t100%\t\n" +
                              "garbage line\n";
        var snapshot = AntigravityCli.Parse(output, Now);
        Assert.Equal(2, snapshot.Groups!.Count);
        Assert.Equal(16, snapshot.FiveHour!.UsedPercent, 3);
        Assert.Equal(34, snapshot.Weekly!.UsedPercent, 3);
        var other = snapshot.SelectingGroup("Claude/GPT Models");
        Assert.Equal(0, other.FiveHour!.UsedPercent);
        Assert.Null(other.FiveHour.ResetsAt);
        Assert.Null(other.Weekly);
    }

    [Fact]
    public void StoreRoundTripsOnlyQuota()
    {
        var directory = Path.Combine(Path.GetTempPath(), "qb-test-" + Guid.NewGuid());
        try
        {
            var store = new UsageStore(directory);
            store.Write(new UsageSnapshot(Provider.Claude, DateTimeOffset.Now) { FiveHour = new(35, Now) });
            Assert.Equal(35, store.Read(Provider.Claude)!.FiveHour!.UsedPercent);
            Assert.Null(store.Read(Provider.Codex));
        }
        finally { Directory.Delete(directory, true); }
    }
}

public class PollingAndPlacementTests
{
    [Fact]
    public void ScheduleRespectsIntervalVisibilityAndInFlight()
    {
        var schedule = new PollingSchedule();
        var now = DateTimeOffset.Now;
        var config = new PollingConfiguration { IntervalMinutes = 5 };
        Assert.True(schedule.IsDue(Provider.Codex, config, new HashSet<Provider>(), now));
        schedule.DidStart(Provider.Codex, now);
        Assert.False(schedule.IsDue(Provider.Codex, config, new HashSet<Provider>(), now.AddMinutes(4)));
        Assert.True(schedule.IsDue(Provider.Codex, config, new HashSet<Provider>(), now.AddMinutes(5)));
        Assert.False(schedule.IsDue(Provider.Codex, config, new HashSet<Provider> { Provider.Codex }, now.AddMinutes(9)));
        Assert.False(schedule.IsDue(Provider.Claude, config with { IsEnabled = false }, new HashSet<Provider>(), now));
    }

    [Fact]
    public void ScheduleUsesShortBackoffAfterFailureAndResetsOnSuccess()
    {
        var schedule = new PollingSchedule();
        var now = DateTimeOffset.Now;
        var config = new PollingConfiguration { IntervalMinutes = 15 };
        var none = new HashSet<Provider>();

        schedule.DidStart(Provider.Codex, now);
        schedule.DidFail(Provider.Codex);
        Assert.False(schedule.IsDue(Provider.Codex, config, none, now.AddSeconds(20)));
        Assert.True(schedule.IsDue(Provider.Codex, config, none, now.AddSeconds(30)));

        schedule.DidStart(Provider.Codex, now.AddSeconds(30));
        schedule.DidFail(Provider.Codex);
        Assert.False(schedule.IsDue(Provider.Codex, config, none, now.AddSeconds(90)));
        Assert.True(schedule.IsDue(Provider.Codex, config, none, now.AddSeconds(150)));

        schedule.DidStart(Provider.Codex, now.AddSeconds(150));
        schedule.DidSucceed(Provider.Codex);
        Assert.False(schedule.IsDue(Provider.Codex, config, none, now.AddMinutes(10)));
        Assert.True(schedule.IsDue(Provider.Codex, config, none, now.AddSeconds(150).AddMinutes(15)));
    }

    [Fact]
    public void ScheduleRefreshesSoonAfterWindowExpires()
    {
        var schedule = new PollingSchedule();
        var now = DateTimeOffset.Now;
        var config = new PollingConfiguration { IntervalMinutes = 15 };
        var none = new HashSet<Provider>();
        var snapshot = new UsageSnapshot(Provider.Codex, now) { FiveHour = new(80, now.AddSeconds(90)) };

        schedule.DidStart(Provider.Codex, now);
        schedule.DidSucceed(Provider.Codex);
        Assert.False(schedule.IsDue(Provider.Codex, config, none, now.AddSeconds(80), snapshot));
        Assert.True(schedule.IsDue(Provider.Codex, config, none, now.AddSeconds(95), snapshot));
    }

    [Fact]
    public void InvalidIntervalFallsBackToTenMinutes() =>
        Assert.Equal(10, new PollingConfiguration { IntervalMinutes = 7 }.Validated.IntervalMinutes);

    [Fact]
    public void PanelStaysOnScreenAboveBottomTaskbar()
    {
        var work = new Native.RECT { Left = 0, Top = 0, Right = 1920, Bottom = 1032 };
        var anchor = new Native.RECT { Left = 1800, Top = 1038, Right = 1900, Bottom = 1074 };
        var frame = DetailsWindow.Placement(anchor, 414, 2000, work, below: false, margin: 8, gap: 6);
        Assert.True(frame.Right <= 1912 && frame.Top >= 8 && frame.Bottom <= 1024);
    }

    [Fact]
    public void BandPrefersTraySideThenWidestGap()
    {
        var layout = new TaskbarLayout.Snapshot(
            [new(6, 158), new(584, 629), new(631, 851), new(897, 1337)], 1611);
        // 369px does not fit in the 274px gap beside the tray -> widest gap, after the widget.
        Assert.Equal(164, TaskbarLayout.ChooseX(layout, 0, 1611, 369, 6));
        // A narrow band fits beside the tray.
        Assert.Equal(1611 - 120 - 6, TaskbarLayout.ChooseX(layout, 0, 1611, 120, 6));
    }
}
