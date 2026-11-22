//
//  AggregationServiceTests.cs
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
using Microsoft.Extensions.Time.Testing;
using Xunit;

namespace BurnlineServicesTests.Aggregation;

/// <summary>
/// The aggregation service over a real store: ranges resolve on the
/// calendar, whole quarters come from the rollups, part-quarter edges from
/// the events exact to the second, compacted edges are left out rather
/// than overcounted, and a series always sums to its range's summary.
/// </summary>
public sealed class AggregationServiceTests
{
    /// <summary>A quarter-hour boundary: 1_888_889 x 900.</summary>
    private const long BucketEdge = 1_700_000_100;

    private static readonly DateTimeOffset Now = new(2026, 11, 22, 12, 0, 0, TimeSpan.Zero);

    private static (BurnlineDatabase Database, AggregationService Service, FakeTimeProvider Clock) Open(TestDirectory scratch)
    {
        var clock = new FakeTimeProvider(Now);
        var database = BurnlineDatabase.Open(Path.Combine(scratch.Root, "burnline.sqlite"), clock);
        var calendar = new LocalCalendar(TimeZoneInfo.Utc);
        return (database, new AggregationService(database, calendar, clock), clock);
    }

    private static ProjectCandidate Project(string name) =>
        new(ProjectIdentity.GitRemote($"github.com/someone/{name}"), name, $@"C:\work\{name}", true);

    private static IncomingUsage Record(long at, long input, long output, string id, string session = "s1",
                                        string? model = "alpha", ProjectCandidate? project = null, long cached = 0) =>
        new(id, session, project, model, at, new TokenCounts(input, cached, 0, 0, output), null,
            "codex_jsonl", "rollout.jsonl", "1", at);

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

    // Two instants inside the service's "today", and one the day before.
    private const long TodayLate = 1_795_348_000;
    private const long TodayEarly = 1_795_310_000;
    private const long Yesterday = 1_795_262_000;

    [Fact(DisplayName = "a summary carries the window's totals, its sessions and its active days")]
    public void a_summary_carries_totals_sessions_and_active_days()
    {
        using var scratch = new TestDirectory();
        var (database, service, _) = Open(scratch);
        Price(database, "alpha");
        database.Ingestion.Ingest(
        [
            Record(TodayEarly, 1_000_000, 500_000, "e1", project: Project("burnline")),
            Record(TodayLate, 1_000_000, 500_000, "e2", session: "s2", cached: 100_000),
            Record(Yesterday, 1_000_000, 0, "e3", session: "s3", project: Project("burnline")),
        ], [], ProviderKeys.Codex);

        var today = service.Summary(RangePreset.Today);

        Assert.Equal(2, today.Totals.Events);
        // 3 + 7.5 for the first, 3 + 0.03 + 7.5 for the second: $21.03,
        // all priced, and 100k of the second read from cache.
        Assert.Equal(21_030_000_000L, today.Totals.Cost.Value);
        Assert.Equal(2, today.Sessions);
        Assert.Equal(1, today.ActiveDays);
        // The cache read saved $0.27: 100k tokens at the $2.70 a million
        // difference between the input and cache rates.
        Assert.Equal(270_000_000L, today.Totals.CacheSavings.Saved.Value);
        Assert.Equal(100_000, today.Totals.CacheSavings.CoveredCacheTokens);
        Assert.Equal(1.0, today.Totals.CostCoverage!.Value, 5);

        var week = service.Summary(RangePreset.Last7Days);
        Assert.Equal(3, week.Totals.Events);
        Assert.Equal(3, week.Sessions);
        Assert.Equal(2, week.ActiveDays);

        // Yesterday's event is outside today and today's are outside a
        // range that stops before them: half-open both sides.
        var beforeToday = service.Summary(
            new RangePreset.Custom(new TimeWindow(Yesterday, TodayEarly)));
        Assert.Equal(1, beforeToday.Totals.Events);
    }

    [Fact(DisplayName = "a day series fills the range's empty days and always sums to its summary")]
    public void a_day_series_fills_empty_days_and_sums_to_its_summary()
    {
        using var scratch = new TestDirectory();
        var (database, service, _) = Open(scratch);
        Price(database, "alpha");
        database.Ingestion.Ingest(
        [
            Record(TodayEarly, 1_000_000, 0, "e1", project: Project("burnline")),
            Record(TodayLate, 500_000, 0, "e2", session: "s2"),
            Record(Yesterday, 250_000, 0, "e3", session: "s3"),
        ], [], ProviderKeys.Codex);

        var series = service.Aggregate(RangePreset.Last7Days, BucketWidth.Day, Grouping.Total);
        var summary = service.Summary(RangePreset.Last7Days);

        Assert.Equal(7, series.Buckets.Count);
        // Every day of the range is present, the empty ones as zeroes.
        Assert.Equal(2, series.Buckets.Count(bucket => bucket.Total.Events > 0));
        Assert.Equal(0, series.Buckets[0].Total.Events);
        // A total grouping carries no per-group map: there is nothing to
        // pivot into rows.
        Assert.Empty(series.Buckets[0].Groups);

        var sum = series.Buckets.Aggregate(UsageTotals.Zero, (running, bucket) => running.Add(bucket.Total));
        Assert.Equal(summary.Totals.Events, sum.Events);
        Assert.Equal(summary.Totals.Cost, sum.Cost);
        Assert.Equal(summary.Totals.Tokens.Input, sum.Tokens.Input);

        // Grouped by provider, every bucket with usage carries one group.
        var byProvider = service.Aggregate(RangePreset.Last7Days, BucketWidth.Day, Grouping.Provider);
        Assert.All(
            byProvider.Buckets.Where(bucket => bucket.Total.Events > 0),
            bucket => Assert.Equal(new GroupKey.OfProvider(ProviderKeys.Codex),
                Assert.Single(bucket.Groups.Keys)));
    }

    [Fact(DisplayName = "a window that starts and ends inside quarters counts its edges exactly to the second")]
    public void a_window_inside_quarters_counts_its_edges_exactly()
    {
        using var scratch = new TestDirectory();
        var (database, service, _) = Open(scratch);
        Price(database, "alpha");
        database.Ingestion.Ingest(
        [
            Record(BucketEdge + 5, 1_000_000, 0, "e0"),          // before the window
            Record(BucketEdge + 10, 1_000_000, 0, "e1"),          // the first edge
            Record(BucketEdge + 950, 1_000_000, 0, "e2"),         // a whole quarter
            Record(BucketEdge + 1_804, 1_000_000, 0, "e3"),        // the last edge
            Record(BucketEdge + 1_810, 1_000_000, 0, "e4"),        // after the window
        ], [], ProviderKeys.Codex);

        var window = new RangePreset.Custom(new TimeWindow(BucketEdge + 10, BucketEdge + 1_805));
        var summary = service.Summary(window);

        Assert.Equal(3, summary.Totals.Events);
        Assert.Equal(3_000_000, summary.Totals.Tokens.Input);
        Assert.Equal(9_000_000_000L, summary.Totals.Cost.Value);
    }

    [Fact(DisplayName = "an edge inside compacted history is left out rather than overcounted")]
    public void an_edge_inside_compacted_history_is_left_out()
    {
        using var scratch = new TestDirectory();
        var (database, service, _) = Open(scratch);
        Price(database, "alpha");
        database.Ingestion.Ingest(
        [
            Record(BucketEdge + 10, 1_000_000, 0, "e1"),
            Record(BucketEdge + 950, 1_000_000, 0, "e2"),
            Record(BucketEdge + 1_804, 1_000_000, 0, "e3"),
        ], [], ProviderKeys.Codex);
        database.Compaction.Compact(BucketEdge + 900);

        // The compacted edge's event is gone from the series; the whole
        // quarter and the live edge still count. Undercounting one edge
        // beats reaching into history the store no longer has.
        var window = new RangePreset.Custom(new TimeWindow(BucketEdge + 10, BucketEdge + 1_805));
        var summary = service.Summary(window);
        Assert.Equal(2, summary.Totals.Events);

        // A range wholly after the boundary is untouched by all this.
        var after = service.Summary(new RangePreset.Custom(
            new TimeWindow(BucketEdge + 900, BucketEdge + 2_700)));
        Assert.Equal(2, after.Totals.Events);
    }

    [Fact(DisplayName = "minute buckets need events, so a compacted range widens to quarter hours")]
    public void minute_buckets_widen_to_quarter_hours_over_compacted_history()
    {
        using var scratch = new TestDirectory();
        var (database, service, _) = Open(scratch);
        Price(database, "alpha");
        database.Ingestion.Ingest(
        [
            Record(BucketEdge + 10, 1_000_000, 0, "e1"),
            Record(BucketEdge + 100, 1_000_000, 0, "e2"),
        ], [], ProviderKeys.Codex);

        var live = new RangePreset.Custom(new TimeWindow(BucketEdge, BucketEdge + 120));
        Assert.Equal(BucketWidth.Minute, service.Aggregate(live, BucketWidth.Minute, Grouping.Total).Width);
        Assert.Equal(2, service.Aggregate(live, BucketWidth.Minute, Grouping.Total).Buckets.Count);

        database.Compaction.Compact(BucketEdge + 900);
        Assert.Equal(BucketWidth.QuarterHour, service.Aggregate(live, BucketWidth.Minute, Grouping.Total).Width);
    }

    [Fact(DisplayName = "the automatic width follows the range's length")]
    public void the_automatic_width_follows_the_range()
    {
        using var scratch = new TestDirectory();
        var (_, service, _) = Open(scratch);

        var hour = service.Aggregate(
            new RangePreset.Custom(new TimeWindow(TodayEarly, TodayEarly + 3_600)), null, Grouping.Total);
        Assert.Equal(BucketWidth.Minute, hour.Width);

        var twoDays = service.Aggregate(
            new RangePreset.Custom(new TimeWindow(Yesterday, TodayLate)), null, Grouping.Total);
        Assert.Equal(BucketWidth.Hour, twoDays.Width);
    }

    [Fact(DisplayName = "the previous period stops where the running one stops counting")]
    public void the_previous_period_stops_where_the_running_one_stops()
    {
        using var scratch = new TestDirectory();
        var (_, service, _) = Open(scratch);

        var previous = service.Previous(RangePreset.Today);

        Assert.NotNull(previous);
        var window = ((RangePreset.Custom)previous!).Window;
        // Yesterday midnight to yesterday noon: today-until-now compares
        // with the same point in its own period.
        Assert.Equal(1_795_219_200L, window.StartUtcSeconds);
        Assert.Equal(1_795_262_400L, window.EndUtcSeconds);

        // All time has nothing before it.
        Assert.Null(service.Previous(RangePreset.All));
    }

    [Fact(DisplayName = "tracking starts on the day of the oldest usage, compacted history included")]
    public void tracking_starts_on_the_day_of_the_oldest_usage()
    {
        using var scratch = new TestDirectory();
        var (database, service, _) = Open(scratch);
        Assert.Null(service.TrackingStart());
        Assert.Equal(1_795_305_600L, service.Window(RangePreset.All).StartUtcSeconds);

        Price(database, "alpha");
        database.Ingestion.Ingest([Record(Yesterday, 1_000_000, 0, "e1")], [], ProviderKeys.Codex);

        Assert.Equal(1_795_219_200L, service.TrackingStart());
        Assert.Equal(1_795_219_200L, service.Window(RangePreset.All).StartUtcSeconds);
    }

    [Fact(DisplayName = "the day ledger's range covers exactly the days asked for")]
    public void the_day_ledgers_range_covers_exactly_the_days_asked_for()
    {
        using var scratch = new TestDirectory();
        var (_, service, _) = Open(scratch);

        var lastTwo = service.LastDays(2);
        var window = ((RangePreset.Custom)lastTwo).Window;

        Assert.Equal(1_795_219_200L, window.StartUtcSeconds);
        Assert.Equal(1_795_392_000L, window.EndUtcSeconds);
    }

    [Fact(DisplayName = "a breakdown through the service ranks by cost and carries names and providers")]
    public void a_breakdown_through_the_service_ranks_by_cost()
    {
        using var scratch = new TestDirectory();
        var (database, service, _) = Open(scratch);
        Price(database, "alpha");
        database.Ingestion.Ingest(
        [
            Record(TodayEarly, 1_000_000, 1_000_000, "e1", project: Project("burnline")),
            Record(TodayLate, 2_000_000, 0, "e2", session: "s2"),
        ], [], ProviderKeys.Codex);

        var rows = service.Breakdown(RangePreset.Today, BreakdownKey.Model);

        var top = Assert.Single(rows);
        Assert.Equal("alpha", top.Name);
        Assert.Equal(ProviderKeys.Codex, top.Provider);
        Assert.Equal(24_000_000_000L, top.Totals.Cost.Value);
        Assert.Equal(2, top.Totals.Events);
        // Rollup-sourced last use is the covered quarter's end minus a second.
        Assert.Equal(1_795_348_799L, top.LastUsedUtcSeconds);
    }

    [Fact(DisplayName = "busy span costs and session counts pass straight through")]
    public void busy_span_costs_and_session_counts_pass_straight_through()
    {
        using var scratch = new TestDirectory();
        var (database, service, _) = Open(scratch);
        Price(database, "alpha");
        database.Ingestion.Ingest(
        [
            Record(TodayEarly, 1_000_000, 0, "e1", project: Project("burnline")),
            Record(TodayLate, 1_000_000, 0, "e2", session: "s2"),
        ], [], ProviderKeys.Codex);

        var today = service.Window(RangePreset.Today);
        Assert.Equal(2, service.BusySpanCosts(today, 900).Count);
        Assert.Equal(2, service.Sessions(RangePreset.Today));
    }
}
