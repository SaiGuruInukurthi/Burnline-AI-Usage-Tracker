//
//  StatusServiceTests.cs
//  Burnline (Windows port)
//
//  Copyright (C) 2026 Challapalli Harshavardhan Reddy
//  Licensed under the GNU Affero General Public License v3. See LICENSE and NOTICE.
//

using BurnlineCore.Models;
using BurnlineCore.Money;
using BurnlineCore.Pricing;
using BurnlineCore.Providers;
using BurnlineCore.Time;
using BurnlineCore.Usage;
using BurnlineStore.Database;
using BurnlineStore.Ingestion;
using BurnlineServices.Aggregation;
using BurnlineServices.Status;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Time.Testing;
using Xunit;

namespace BurnlineServicesTests.Status;

/// <summary>
/// The tray's figures over a real store: today's totals from the calendar,
/// live activity from the last few minutes' events, and the heat scale from
/// this history's own busy stretches.
/// </summary>
public sealed class StatusServiceTests
{
    /// <summary>Nov 22 2026, noon UTC.</summary>
    private static readonly DateTimeOffset Now = new(2026, 11, 22, 12, 0, 0, TimeSpan.Zero);

    private const long NowSeconds = 1_795_348_800;

    /// <summary>A minute ago: inside both the live and the rate windows.</summary>
    private const long LiveAt = NowSeconds - 60;

    /// <summary>Nov 21 2026, noon UTC: outside today.</summary>
    private const long Yesterday = 1_795_262_000;

    private static (BurnlineDatabase Database, StatusService Status) Open(TestDirectory scratch)
    {
        var clock = new FakeTimeProvider(Now);
        var database = BurnlineDatabase.Open(Path.Combine(scratch.Root, "burnline.sqlite"), clock);
        var calendar = new LocalCalendar(TimeZoneInfo.Utc);
        var aggregation = new AggregationService(database, calendar, clock);
        return (database, new StatusService(aggregation, calendar, clock));
    }

    private static ProjectCandidate Project(string name) =>
        new(ProjectIdentity.GitRemote($"github.com/someone/{name}"), name, $@"C:\work\{name}", true);

    private static IncomingUsage Record(long at, long input, long output, string id, string session = "s1",
                                        string? model = "alpha", ProjectCandidate? project = null, long cached = 0,
                                        string sourceType = "codex_jsonl") =>
        new(id, session, project, model, at, new TokenCounts(input, cached, 0, 0, output), null,
            sourceType, "rollout.jsonl", "1", at);

    /// <summary>$3 input, $0.30 cached, $3.75 five-minute write, $15 output.</summary>
    private static TokenRates Rates => new(
        input: new Nanodollars(3_000_000_000L),
        cachedInput: new Nanodollars(300_000_000L),
        cacheWrite: new Nanodollars(3_750_000_000L),
        output: new Nanodollars(15_000_000_000L));

    private static void Price(BurnlineDatabase database, string rawModel)
    {
        var model = database.Models.Resolve(ProviderKeys.Codex, rawModel, 0);
        Assert.NotNull(model.ModelId);
        database.Pricing.Append(model.ModelId.Value, 0, null, ServiceTier.Standard, 0,
                                Rates, "bundled", PricingConfidence.Exact);
    }

    private static long SessionId(BurnlineDatabase database, string sourceSessionId) =>
        database.Read(connection =>
        {
            using var command = new SqliteCommand(
                "SELECT id FROM sessions WHERE source_session_id = $session", connection);
            command.Parameters.AddWithValue("$session", sourceSessionId);
            return Convert.ToInt64(command.ExecuteScalar());
        });

    [Fact(DisplayName = "Live reports the provider at work, its pace, and its sessions")]
    public void LiveReportsTheProviderAtWorkItsPaceAndItsSessions()
    {
        using var scratch = new TestDirectory();
        var (database, status) = Open(scratch);
        Price(database, "alpha");
        database.Ingestion.Ingest(
        [
            Record(LiveAt, 1_000_000, 500_000, "e1", project: Project("burnline"), cached: 100_000),
        ], [], ProviderKeys.Codex);

        var live = status.Live();

        Assert.NotNull(live);
        Assert.Equal("codex", live.Provider);
        Assert.Equal("alpha", live.Model);
        Assert.Equal("Burnline", live.Project);
        // 1.6M processed tokens and 1.5M new ones over the five-minute window.
        Assert.Equal(320_000.0, live.TokensPerMinute, 5);
        Assert.Equal(300_000.0, live.NewTokensPerMinute, 5);
        Assert.Equal(2_106_000_000L, live.CostPerMinute.Value);
        Assert.Equal(LiveAt + StatusService.LiveWindow, live.EndsAtSeconds);

        var session = Assert.Single(live.Sessions);
        Assert.Equal(SessionId(database, "s1"), session.Id);
        Assert.Equal("Burnline", session.Name);
        Assert.Equal("codex", session.Provider);
        // An hour at this minute's pace: $10.53 x 12.
        Assert.Equal(126_360_000_000L, session.CostPerHour.Value);
        Assert.Equal(126_360_000_000L, live.CostPerHour.Value);
    }

    [Fact(DisplayName = "Today carries the day's totals and its end, and not yesterday's")]
    public void TodayCarriesTheDaysTotalsAndItsEndAndNotYesterdays()
    {
        using var scratch = new TestDirectory();
        var (database, status) = Open(scratch);
        Price(database, "alpha");
        database.Ingestion.Ingest(
        [
            Record(LiveAt, 1_000_000, 500_000, "e1", project: Project("burnline"), cached: 100_000),
            Record(Yesterday, 1_000_000, 0, "e2", session: "s2"),
        ], [], ProviderKeys.Codex);

        var today = status.Today();

        Assert.NotNull(today);
        Assert.Equal(1_600_000, today.Tokens);
        Assert.Equal(10_530_000_000L, today.Cost.Value);
        Assert.Equal(1.0, today.CostCoverage!.Value, 5);
        // Nov 23 midnight UTC.
        Assert.Equal(1_795_392_000, today.EndsAtSeconds);
    }

    [Fact(DisplayName = "An empty day reports zero figures and an unknown coverage")]
    public void AnEmptyDayReportsZeroFiguresAndAnUnknownCoverage()
    {
        using var scratch = new TestDirectory();
        var (_, status) = Open(scratch);

        var today = status.Today();

        Assert.NotNull(today);
        Assert.Equal(0, today.Tokens);
        Assert.Equal(0L, today.Cost.Value);
        Assert.Null(today.CostCoverage);
        Assert.Equal(1_795_392_000, today.EndsAtSeconds);
    }

    [Fact(DisplayName = "The provider that reported last is the live one")]
    public void TheProviderThatReportedLastIsTheLiveOne()
    {
        using var scratch = new TestDirectory();
        var (database, status) = Open(scratch);
        database.Ingestion.Ingest(
        [
            Record(LiveAt, 1_000_000, 100_000, "e1", model: "claude-model",
                   sourceType: "claude_code_jsonl"),
        ], [], ProviderKeys.ClaudeCode);
        database.Ingestion.Ingest(
        [
            Record(LiveAt - 30, 1_000_000, 100_000, "e2", model: "beta"),
        ], [], ProviderKeys.Codex);

        var live = status.Live();

        Assert.NotNull(live);
        Assert.Equal("claude_code", live.Provider);
    }

    [Fact(DisplayName = "Nothing is live once the last event is older than the live window")]
    public void NothingIsLiveOnceTheLastEventIsOlderThanTheLiveWindow()
    {
        using var scratch = new TestDirectory();
        var (database, status) = Open(scratch);
        database.Ingestion.Ingest(
        [
            // Inside the five-minute rate window, outside the two-minute live one.
            Record(NowSeconds - 200, 1_000_000, 100_000, "e1"),
        ], [], ProviderKeys.Codex);

        Assert.Null(status.Live());
    }

    [Fact(DisplayName = "Sessions older than the live window are left out of the live figure")]
    public void SessionsOlderThanTheLiveWindowAreLeftOut()
    {
        using var scratch = new TestDirectory();
        var (database, status) = Open(scratch);
        Price(database, "alpha");
        database.Ingestion.Ingest(
        [
            Record(LiveAt, 1_000_000, 500_000, "e1", session: "s1", project: Project("burnline")),
            Record(NowSeconds - 200, 1_000_000, 0, "e2", session: "s2"),
        ], [], ProviderKeys.Codex);

        var live = status.Live();

        Assert.NotNull(live);
        var session = Assert.Single(live.Sessions);
        Assert.Equal("Burnline", session.Name);
    }

    [Fact(DisplayName = "With no busy stretches the heat scale starts at its defaults")]
    public void WithNoBusyStretchesTheHeatScaleStartsAtItsDefaults()
    {
        using var scratch = new TestDirectory();
        var (_, status) = Open(scratch);

        var scale = status.Scale();

        // $5, $15 and $40 an hour until the history says otherwise.
        Assert.Equal(5_000_000_000L, scale.Typical.Value);
        Assert.Equal(15_000_000_000L, scale.Busy.Value);
        Assert.Equal(40_000_000_000L, scale.Peak.Value);
    }

    [Fact(DisplayName = "The scale is read from this history's own busy stretches")]
    public void TheScaleIsReadFromThisHistorysOwnBusyStretches()
    {
        using var scratch = new TestDirectory();
        var (database, status) = Open(scratch);
        Price(database, "alpha");
        var records = Enumerable.Range(1, 24).Select(index =>
            Record(NowSeconds - index * 900 - 10, index * 100_000, 0, $"e{index}",
                   session: $"s{index}")).ToArray();
        database.Ingestion.Ingest(records, [], ProviderKeys.Codex);

        var scale = status.Scale();

        // Each five-minute stretch costs $0.30 x i, so $3.60 x i an hour;
        // the 12th, 18th and 22nd of the 24 sorted stretches are the median,
        // 75th and 95th percentiles.
        Assert.Equal(43_200_000_000L, scale.Typical.Value);
        Assert.Equal(64_800_000_000L, scale.Busy.Value);
        Assert.Equal(79_200_000_000L, scale.Peak.Value);
    }

    [Fact(DisplayName = "Usage answers for one provider until now or a sooner end")]
    public void UsageAnswersForOneProviderUntilNowOrASoonerEnd()
    {
        using var scratch = new TestDirectory();
        var (database, status) = Open(scratch);
        Price(database, "alpha");
        database.Ingestion.Ingest(
        [
            Record(LiveAt, 1_000_000, 500_000, "e1", cached: 100_000),
        ], [], ProviderKeys.Codex);

        var lastHour = status.Usage("codex", NowSeconds - 3_600, null);
        Assert.NotNull(lastHour);
        Assert.Equal(1, lastHour.Events);

        // A window that stops before the live event counts nothing after it.
        var beforeLive = status.Usage("codex", NowSeconds - 3_600, NowSeconds - 300);
        Assert.NotNull(beforeLive);
        Assert.Equal(0, beforeLive.Events);

        Assert.Null(status.Usage("codex", NowSeconds, NowSeconds - 100));

        var claude = status.Usage("claude_code", NowSeconds - 3_600, null);
        Assert.NotNull(claude);
        Assert.Equal(0, claude.Events);
    }
}
