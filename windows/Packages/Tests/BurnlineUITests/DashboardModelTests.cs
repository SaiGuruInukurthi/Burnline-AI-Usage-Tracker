//
//  DashboardModelTests.cs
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
using BurnlineServices.Aggregation;
using BurnlineServices.Status;
using BurnlineStore.Database;
using BurnlineStore.Ingestion;
using BurnlineUI;
using Microsoft.Extensions.Time.Testing;
using Xunit;

namespace BurnlineUITests;

/// <summary>
/// The dashboard's shared state over a real store: figures read through the
/// services for the chosen range, the range narrows and widens, filters
/// narrow the figures, and a pushed change reads again.
/// </summary>
public sealed class DashboardModelTests : IDisposable
{
    private static readonly DateTimeOffset Now = new(2026, 11, 22, 12, 0, 0, TimeSpan.Zero);

    private const long NowSeconds = 1_795_348_800;

    /// <summary>Nov 21 2026, noon UTC: outside today, inside the month.</summary>
    private const long Yesterday = 1_795_262_300;

    private readonly TestDirectory scratch = new();
    private readonly FakeTimeProvider clock = new(Now);
    private readonly ChangeFeed changes = new();
    private readonly LocalCalendar calendar = new(TimeZoneInfo.Utc);

    private BurnlineDatabase OpenStore()
    {
        var database = BurnlineDatabase.Open(Path.Combine(scratch.Root, "burnline.sqlite"), clock);
        Price(database, "alpha");
        return database;
    }

    private void Seed(BurnlineDatabase database)
    {
        database.Ingestion.Ingest(
        [
            Record(NowSeconds - 100, 1_000, 200, "today-1", "s1", "alpha"),
            Record(Yesterday, 2_000, 400, "yesterday-1", "s2", "alpha"),
        ], [], ProviderKeys.Codex);
    }

    private static ProjectCandidate Project(string name) =>
        new(ProjectIdentity.GitRemote($"github.com/someone/{name}"), name, $@"C:\work\{name}", true);

    private static IncomingUsage Record(long at, long input, long output, string id,
                                        string session, string model) =>
        new(id, session, Project("Burnline"), model, at,
            new TokenCounts(input, 0, 0, 0, output), null, "codex_jsonl",
            "rollout.jsonl", "1", at);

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

    private DashboardModel Connect(BurnlineDatabase database)
    {
        var model = new DashboardModel(clock);
        model.Connect(
            new AggregationService(database, calendar, clock),
            new CatalogService(database),
            changes, calendar);
        return model;
    }

    [Fact(DisplayName = "A connected dashboard reads the range's figures, table and series")]
    public async Task connected_dashboard_reads_the_ranges_figures()
    {
        using var database = OpenStore();
        Seed(database);
        using var model = Connect(database);
        await model.RefreshAsync();

        Assert.NotNull(model.Summary);
        Assert.Equal(3_600L, model.Summary.Totals.Tokens.Processed);
        // 1,000 in at $3/M + 200 out at $15/M = $0.006, and 2,000 in + 400
        // out yesterday = $0.012: eighteen million nanodollars together.
        Assert.Equal(new Nanodollars(18_000_000L), model.Summary.Totals.Cost);
        Assert.Equal(2, model.Summary.Sessions);
        Assert.Equal(2, model.Summary.ActiveDays);

        // One model row, the whole share.
        var row = Assert.Single(model.Breakdown);
        Assert.Equal("alpha", row.Name);
        Assert.True(row.Share > 0.999, $"one priced model holds the whole share, not {row.Share}");
        Assert.NotNull(model.Series);
        Assert.NotEmpty(model.Series.Buckets);
    }

    [Fact(DisplayName = "Choosing today narrows the figures to it")]
    public async Task choosing_today_narrows_the_figures()
    {
        using var database = OpenStore();
        Seed(database);
        using var model = Connect(database);

        model.Choose(RangeChoice.Today);
        await model.RefreshAsync();

        var summary = model.Summary;
        Assert.NotNull(summary);
        Assert.Equal(1_200L, summary.Totals.Tokens.Processed);
        Assert.Equal(1, summary.ActiveDays);
    }

    [Fact(DisplayName = "Toggling a provider filters what the pages read")]
    public async Task toggling_a_provider_filters_the_pages()
    {
        using var database = OpenStore();
        // A claude event beside the codex ones; the toggle drops it.
        database.Ingestion.Ingest(
        [
            new IncomingUsage("claude-1", "c1", Project("Other"), "beta", NowSeconds - 50,
                new TokenCounts(500, 0, 0, 0, 100), null, "claude_code_jsonl",
                "transcript.jsonl", "1", NowSeconds - 50),
        ], [], ProviderKeys.ClaudeCode);
        Seed(database);
        using var model = Connect(database);
        await model.RefreshAsync();

        var summary = model.Summary;
        Assert.NotNull(summary);
        Assert.Equal(3L, summary.Totals.Events);

        model.ToggleProvider(ProviderKeys.Codex);
        await model.RefreshAsync();

        var filtered = model.Summary;
        Assert.NotNull(filtered);
        Assert.Equal(2L, filtered.Totals.Events);

        model.ToggleProvider(ProviderKeys.Codex);
        await model.RefreshAsync();

        var unfiltered = model.Summary;
        Assert.NotNull(unfiltered);
        Assert.Equal(3L, unfiltered.Totals.Events);
    }

    [Fact(DisplayName = "A pushed usage change reads the figures again")]
    public async Task pushed_usage_reads_again()
    {
        using var database = OpenStore();
        Seed(database);
        using var model = Connect(database);
        await model.RefreshAsync();

        var initial = model.Summary;
        Assert.NotNull(initial);
        Assert.Equal(2L, initial.Totals.Events);

        database.Ingestion.Ingest(
        [
            Record(NowSeconds - 50, 3_000, 600, "today-2", "s3", "alpha"),
        ], [], ProviderKeys.Codex);
        changes.Send(new StatusChange.Usage(ProviderKeys.Codex));
        await model.RefreshAsync();

        var summary = model.Summary;
        Assert.NotNull(summary);
        Assert.Equal(3L, summary.Totals.Events);
    }

    [Fact(DisplayName = "A dashboard whose database never opened says so")]
    public void failed_start_is_said()
    {
        var model = new DashboardModel(clock);

        model.Fail(new StoreFailure.NewerVersion(15, 14));

        Assert.NotNull(model.StartupFailure);
        Assert.Null(model.Summary);
    }

    public void Dispose() => scratch.Dispose();
}
