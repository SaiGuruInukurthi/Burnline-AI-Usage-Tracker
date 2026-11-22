//
//  AggregationRepositoryTests.cs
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
using BurnlineStore.Repositories;
using Microsoft.Extensions.Time.Testing;
using Xunit;

namespace BurnlineStoreTests.Repositories;

/// <summary>
/// The aggregation queries: bucket edges joined in SQL, whole days from
/// the daily rollups, part quarters from the events, merges resolved
/// through their roots, and names read the way the interface shows them.
/// </summary>
public sealed class AggregationRepositoryTests
{
    private static readonly DateTimeOffset OpenedAt = new(2026, 11, 21, 12, 0, 0, TimeSpan.Zero);

    /// <summary>A quarter-hour boundary: 1_888_889 x 900.</summary>
    private const long BucketEdge = 1_700_000_100;

    private static BurnlineDatabase Open(TestDirectory scratch, FakeTimeProvider? clock = null)
    {
        var time = clock ?? new FakeTimeProvider(OpenedAt);
        return BurnlineDatabase.Open(Path.Combine(scratch.Root, "burnline.sqlite"), time);
    }

    private static ProjectCandidate Project(string name, bool exists = true) =>
        new(ProjectIdentity.GitRemote($"github.com/someone/{name}"), name, $@"C:\work\{name}", exists);

    private static IncomingUsage Record(long at, long input, long output, string id = "e1", string session = "s1",
                                        string? model = "alpha", ProjectCandidate? project = null,
                                        string? tier = null, long cached = 0, long write = 0) =>
        new(id, session, project, model, at, new TokenCounts(input, cached, write, 0, output), tier,
            "codex_jsonl", "rollout.jsonl", "1", at);

    /// <summary>$3 input, $0.30 cached, $3.75 five-minute write, $15 output.</summary>
    private static TokenRates Rates => new(
        input: new Nanodollars(3_000_000_000L),
        cachedInput: new Nanodollars(300_000_000L),
        cacheWrite: new Nanodollars(3_750_000_000L),
        output: new Nanodollars(15_000_000_000L));

    private static long Price(BurnlineDatabase database, string providerKey, string rawModel)
    {
        var model = database.Models.Resolve(providerKey, rawModel, 0);
        Assert.NotNull(model.ModelId);
        var version = database.Pricing.Append(model.ModelId.Value, 0, null, ServiceTier.Standard, 0,
                                              Rates, "bundled", PricingConfidence.Exact);
        return version.Id;
    }

    private static void Ingest(BurnlineDatabase database, string provider, params IncomingUsage[] records) =>
        database.Ingestion.Ingest(records, [], provider);

    private static object? Scalar(BurnlineDatabase database, string sql) =>
        database.Read(connection =>
        {
            using var command = connection.CreateCommand();
            command.CommandText = sql;
            return command.ExecuteScalar();
        });

    [Fact(DisplayName = "a series reads whole quarters from the rollups, one dictionary per bucket")]
    public void a_series_reads_whole_quarters_from_the_rollups()
    {
        using var scratch = new TestDirectory();
        using var database = Open(scratch);
        Price(database, ProviderKeys.Codex, "alpha");
        Ingest(database, ProviderKeys.Codex,
            Record(BucketEdge + 10, 1_000_000, 200, id: "e1"),
            Record(BucketEdge + 20, 500_000, 100, id: "e2"),
            Record(BucketEdge + 950, 250_000, 0, id: "e3", session: "s2"));

        var buckets = new[]
        {
            new TimeWindow(BucketEdge, BucketEdge + 900),
            new TimeWindow(BucketEdge + 900, BucketEdge + 1_800),
        };
        var series = database.Aggregation.Series(buckets, Grouping.Total, UsageFilters.None, AggregationSource.Rollups);

        Assert.Equal(2, series.Count);
        var first = series[0][GroupKey.Total];
        var second = series[1][GroupKey.Total];
        Assert.Equal(2, first.Events);
        Assert.Equal(1_500_000, first.Tokens.Input);
        Assert.Equal(300, first.Tokens.Output);
        // $3 a million in, $15 a million out: $4.50 plus 300 tokens's
        // four and a half thousandths, exactly.
        Assert.Equal(4_504_500_000L, first.Cost.Value);
        Assert.Equal(1, second.Events);
        Assert.Equal(0, series[0].Count - 1 + series[1].Count - 1);
    }

    [Fact(DisplayName = "a long edge reads its whole days from the daily rollups and its ends from the quarter rollups")]
    public void a_long_edge_reads_whole_days_from_the_daily_rollups()
    {
        using var scratch = new TestDirectory();
        using var database = Open(scratch);
        Price(database, ProviderKeys.Codex, "alpha");
        var day = BucketEdge - BucketEdge % 86_400;
        Ingest(database, ProviderKeys.Codex,
            Record(day + 3_600, 1_000_000, 0, id: "e1"),
            Record(day + 86_400 + 3_600, 1_000_000, 0, id: "e2"),
            Record(day + 2 * 86_400 + 3_600, 1_000_000, 0, id: "e3"));

        // One edge spanning the three events: the middle day comes from
        // daily_rollups, the ends from usage_rollups, and all three count.
        var series = database.Aggregation.Series(
            [new TimeWindow(day, day + 3 * 86_400)], Grouping.Total, UsageFilters.None, AggregationSource.Rollups);

        var totals = series[0][GroupKey.Total];
        Assert.Equal(3, totals.Events);
        Assert.Equal(3_000_000, totals.Tokens.Input);
        Assert.Equal(9_000_000_000L, totals.Cost.Value);
    }

    [Fact(DisplayName = "a series splits by provider and by model, and a null model is its own group")]
    public void a_series_splits_by_provider_and_model()
    {
        using var scratch = new TestDirectory();
        using var database = Open(scratch);
        Price(database, ProviderKeys.Codex, "alpha");
        Price(database, ProviderKeys.ClaudeCode, "beta");
        var quarter = new TimeWindow(BucketEdge, BucketEdge + 900);
        Ingest(database, ProviderKeys.Codex, Record(BucketEdge + 10, 1_000_000, 0, id: "e1"));
        Ingest(database, ProviderKeys.ClaudeCode, Record(BucketEdge + 20, 500_000, 0, id: "e2", model: "beta"));
        Ingest(database, ProviderKeys.Codex, Record(BucketEdge + 30, 250_000, 0, id: "e3", model: null));

        var byProvider = database.Aggregation.Series([quarter], Grouping.Provider, UsageFilters.None, AggregationSource.Rollups);
        Assert.Equal(2, byProvider[0].Count);
        Assert.Equal(2, byProvider[0][new GroupKey.OfProvider(ProviderKeys.Codex)].Events);
        Assert.Equal(1, byProvider[0][new GroupKey.OfProvider(ProviderKeys.ClaudeCode)].Events);

        var byModel = database.Aggregation.Series([quarter], Grouping.Model, UsageFilters.None, AggregationSource.Rollups);
        Assert.Equal(3, byModel[0].Count);
        Assert.Equal(2, byModel[0].Keys.Count(key => key is GroupKey.OfModel(long id) && id != 0));
        // The modelless event groups under a null model, never folded into
        // a real one.
        Assert.Equal(1, byModel[0][new GroupKey.OfModel(null)].Events);
    }

    [Fact(DisplayName = "filters narrow a series, and a session filter reads events exact to the second")]
    public void filters_narrow_a_series_and_sessions_read_events()
    {
        using var scratch = new TestDirectory();
        using var database = Open(scratch);
        Price(database, ProviderKeys.Codex, "alpha");
        Price(database, ProviderKeys.ClaudeCode, "beta");
        Ingest(database, ProviderKeys.Codex,
            Record(BucketEdge + 10, 1_000_000, 0, id: "e1", session: "s1"),
            Record(BucketEdge + 20, 500_000, 0, id: "e2", session: "s2"));
        Ingest(database, ProviderKeys.ClaudeCode, Record(BucketEdge + 30, 250_000, 0, id: "e3", model: "beta"));

        var onlyCodex = new UsageFilters(
            new HashSet<string> { ProviderKeys.Codex }, new HashSet<long>(), new HashSet<long>(), new HashSet<long>());
        var quarter = new TimeWindow(BucketEdge, BucketEdge + 900);
        var providers = database.Aggregation.Series([quarter], Grouping.Total, onlyCodex, AggregationSource.Rollups);
        Assert.Equal(2, providers[0][GroupKey.Total].Events);

        // A session filter leaves the rollups, which do not know sessions,
        // and reads events: an edge in the middle of a quarter is exact.
        var session = database.Read(connection =>
        {
            using var command = connection.CreateCommand();
            command.CommandText = "SELECT id FROM sessions WHERE source_session_id = 's2'";
            return command.ExecuteScalar()!;
        });
        var onlySession = new UsageFilters(
            new HashSet<string>(), new HashSet<long>(), new HashSet<long>(),
            new HashSet<long> { (long)session });
        var sessions = database.Aggregation.Series(
            [new TimeWindow(BucketEdge + 15, BucketEdge + 25)], Grouping.Total, onlySession, AggregationSource.Rollups);
        Assert.Equal(1, sessions[0][GroupKey.Total].Events);
        Assert.Equal(500_000, sessions[0][GroupKey.Total].Tokens.Input);
    }

    [Fact(DisplayName = "a merged project's usage groups under the one it joined")]
    public void a_merged_projects_usage_groups_under_its_root()
    {
        using var scratch = new TestDirectory();
        using var database = Open(scratch);
        Price(database, ProviderKeys.Codex, "alpha");
        Ingest(database, ProviderKeys.Codex,
            Record(BucketEdge + 10, 1_000_000, 0, id: "e1", project: Project("keep")),
            Record(BucketEdge + 20, 500_000, 0, id: "e2", project: Project("gone")));
        var keep = (long)Scalar(database, "SELECT id FROM projects WHERE display_name = 'keep'")!;
        var gone = (long)Scalar(database, "SELECT id FROM projects WHERE display_name = 'gone'")!;
        database.Write((connection, transaction) =>
        {
            using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = "UPDATE projects SET merged_into_id = $root WHERE id = $merged";
            command.Parameters.AddWithValue("$root", keep);
            command.Parameters.AddWithValue("$merged", gone);
            command.ExecuteNonQuery();
        });

        var quarter = new TimeWindow(BucketEdge, BucketEdge + 900);
        var byProject = database.Aggregation.Series([quarter], Grouping.Project, UsageFilters.None, AggregationSource.Rollups);

        // The merged project's row is gone; its usage counts under the root.
        Assert.Equal(1, byProject[0].Count);
        Assert.Equal(2, byProject[0][new GroupKey.OfProject(keep)].Events);
        Assert.Equal(1_500_000, byProject[0][new GroupKey.OfProject(keep)].Tokens.Input);
    }

    [Fact(DisplayName = "a model breakdown names its rows, ranks by cost, and separates tools from models")]
    public void a_model_breakdown_names_ranks_and_separates_tools()
    {
        using var scratch = new TestDirectory();
        using var database = Open(scratch);
        // The tool is ingested first, so its model row is the cheaper one
        // that also comes first naturally: only the ranking can put the
        // expensive model ahead of it.
        Ingest(database, ProviderKeys.Codex,
            Record(BucketEdge + 5, 3_000_000, 0, id: "e0", model: "<synthetic>"));
        Price(database, ProviderKeys.Codex, "alpha");
        Ingest(database, ProviderKeys.Codex,
            Record(BucketEdge + 10, 1_000_000, 1_000_000, id: "e1", model: "alpha"),
            Record(BucketEdge + 20, 2_000_000, 0, id: "e2", model: "alpha"));

        var rows = database.Aggregation.Breakdown(
            new TimeWindow(BucketEdge, BucketEdge + 900), BreakdownKey.Model, UsageFilters.None);

        Assert.Equal(2, rows.Count);
        // $18 of alpha outranks $9 of the tool; alpha is a model, the tool is not.
        Assert.Equal("alpha", rows[0].Name);
        Assert.Equal(ProviderKeys.Codex, rows[0].Provider);
        Assert.True(rows[0].IsModel);
        Assert.Equal("<synthetic>", rows[1].Name);
        Assert.False(rows[1].IsModel);
        Assert.Equal(2, rows[0].Totals.Events);
        // Rollup-sourced last use is the covered quarter's end minus a second.
        Assert.Equal(BucketEdge + 899, rows[0].LastUsedUtcSeconds);
    }

    [Fact(DisplayName = "a project breakdown shows the alias, else the derived name made readable")]
    public void a_project_breakdown_shows_the_alias_else_the_readable_name()
    {
        using var scratch = new TestDirectory();
        using var database = Open(scratch);
        Price(database, ProviderKeys.Codex, "alpha");
        Ingest(database, ProviderKeys.Codex,
            Record(BucketEdge + 10, 1_000_000, 0, id: "e1", project: Project("crop_recommendation")),
            Record(BucketEdge + 20, 1_000_000, 0, id: "e2", project: Project("named-by-user")));
        database.Write((connection, transaction) =>
        {
            using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText =
                "UPDATE projects SET user_alias = 'The Farm' WHERE display_name = 'named-by-user'";
            command.ExecuteNonQuery();
        });

        var rows = database.Aggregation.Breakdown(
            new TimeWindow(BucketEdge, BucketEdge + 900), BreakdownKey.Project, UsageFilters.None);

        // Both projects cost the same, so their order between themselves
        // is not specified; their names are.
        Assert.Equal(2, rows.Count);
        Assert.Contains(rows, row => row.Name == "Crop Recommendation");
        Assert.Contains(rows, row => row.Name == "The Farm");
        Assert.All(rows, row => Assert.Null(row.Provider));
    }

    [Fact(DisplayName = "a session breakdown reads events, names each for its project, and falls back to its source id")]
    public void a_session_breakdown_reads_events_and_names_for_its_project()
    {
        using var scratch = new TestDirectory();
        using var database = Open(scratch);
        Price(database, ProviderKeys.Codex, "alpha");
        Ingest(database, ProviderKeys.Codex,
            Record(BucketEdge + 10, 1_000_000, 0, id: "e1", session: "s1", project: Project("burnline")),
            Record(BucketEdge + 20, 1_000_000, 0, id: "e2", session: "s2", project: null));

        var rows = database.Aggregation.Breakdown(
            new TimeWindow(BucketEdge, BucketEdge + 900), BreakdownKey.Session, UsageFilters.None);

        Assert.Equal(2, rows.Count);
        // The session's project reads by its derived name, made readable.
        Assert.Equal("Burnline", rows[0].Name);
        Assert.Equal(ProviderKeys.Codex, rows[0].Provider);
        Assert.Equal("s2", rows[1].Name);
        // Events know the second; rollups would only know the quarter.
        Assert.Equal(BucketEdge + 10, rows[0].LastUsedUtcSeconds);
        Assert.Equal(BucketEdge + 20, rows[1].LastUsedUtcSeconds);
    }

    [Fact(DisplayName = "sessions count the ones active in a window, under every filter")]
    public void sessions_count_the_ones_active_in_a_window()
    {
        using var scratch = new TestDirectory();
        using var database = Open(scratch);
        Price(database, ProviderKeys.Codex, "alpha");
        Price(database, ProviderKeys.ClaudeCode, "beta");
        Ingest(database, ProviderKeys.Codex,
            Record(BucketEdge + 10, 1_000_000, 0, id: "e1", session: "s1", project: Project("keep")),
            Record(BucketEdge + 30, 1_000_000, 0, id: "e4", session: "s1", project: Project("keep")),
            Record(BucketEdge + 20, 1_000_000, 0, id: "e2", session: "s2", project: Project("gone")));
        Ingest(database, ProviderKeys.ClaudeCode, Record(BucketEdge + 30, 500_000, 0, id: "e3", session: "s3", model: "beta"));

        var codex = database.ProviderId(ProviderKeys.Codex);
        var beta = (long)Scalar(database, "SELECT id FROM models WHERE display_name = 'beta'")!;
        var gone = (long)Scalar(database, "SELECT id FROM projects WHERE display_name = 'gone'")!;
        var keep = (long)Scalar(database, "SELECT id FROM projects WHERE display_name = 'keep'")!;
        database.Write((connection, transaction) =>
        {
            using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = "UPDATE projects SET merged_into_id = $root WHERE id = $merged";
            command.Parameters.AddWithValue("$root", keep);
            command.Parameters.AddWithValue("$merged", gone);
            command.ExecuteNonQuery();
        });

        var window = new TimeWindow(BucketEdge, BucketEdge + 900);
        Assert.Equal(3, database.Aggregation.Sessions(window, UsageFilters.None));

        var byProvider = new UsageFilters(
            new HashSet<string> { ProviderKeys.ClaudeCode }, new HashSet<long>(), new HashSet<long>(), new HashSet<long>());
        Assert.Equal(1, database.Aggregation.Sessions(window, byProvider));

        var byModel = new UsageFilters(
            new HashSet<string>(), new HashSet<long> { beta }, new HashSet<long>(), new HashSet<long>());
        Assert.Equal(1, database.Aggregation.Sessions(window, byModel));

        // Filtering by the kept project counts the merged one's session too.
        var byProject = new UsageFilters(
            new HashSet<string>(), new HashSet<long>(), new HashSet<long> { keep }, new HashSet<long>());
        Assert.Equal(2, database.Aggregation.Sessions(window, byProject));

        // A window between a session's events still counts it: the span
        // reaches across it even though no event sits inside it.
        Assert.Equal(1, database.Aggregation.Sessions(
            new TimeWindow(BucketEdge + 15, BucketEdge + 16), UsageFilters.None));

        // Codex's own id, unused above, still round-trips through the map.
        Assert.Equal(codex, database.ProviderId(ProviderKeys.Codex));
    }

    [Fact(DisplayName = "session counts, project tokens and model counts come back one per window")]
    public void session_counts_project_tokens_and_model_counts_come_back_per_window()
    {
        using var scratch = new TestDirectory();
        using var database = Open(scratch);
        Price(database, ProviderKeys.Codex, "alpha");
        Ingest(database, ProviderKeys.Codex,
            Record(BucketEdge + 10, 1_000_000, 200, id: "e1", session: "s1", project: Project("one")),
            Record(BucketEdge + 950, 500_000, 0, id: "e2", session: "s2", project: Project("two")),
            Record(BucketEdge + 960, 250_000, 0, id: "e3", session: "s1", project: Project("one")));

        var windows = new[]
        {
            new TimeWindow(BucketEdge, BucketEdge + 900),
            new TimeWindow(BucketEdge + 900, BucketEdge + 1_800),
        };

        var sessionCounts = database.Aggregation.SessionCounts(windows);
        Assert.Equal(1, sessionCounts[0]);
        Assert.Equal(2, sessionCounts[1]);

        var one = (long)Scalar(database, "SELECT id FROM projects WHERE display_name = 'one'")!;
        var two = (long)Scalar(database, "SELECT id FROM projects WHERE display_name = 'two'")!;
        var projectTokens = database.Aggregation.ProjectTokens(windows);
        // Processed tokens, cache reads included: a million in and 200 out.
        Assert.Equal(1_000_200, projectTokens[0][one]);
        Assert.Equal(250_000, projectTokens[1][one]);
        Assert.Equal(500_000, projectTokens[1][two]);

        var modelCounts = database.Aggregation.ModelCounts(windows);
        Assert.Equal(1, modelCounts[0]);
        Assert.Equal(1, modelCounts[1]);
    }

    [Fact(DisplayName = "first uses and active quarter hours read from the rollups, so compacted history counts")]
    public void first_uses_and_active_quarter_hours_read_from_the_rollups()
    {
        using var scratch = new TestDirectory();
        using var database = Open(scratch);
        Price(database, ProviderKeys.Codex, "alpha");
        Ingest(database, ProviderKeys.Codex,
            Record(BucketEdge + 10, 1_000_000, 0, id: "e1", project: Project("one")),
            Record(BucketEdge + 950, 500_000, 0, id: "e2", project: Project("one")));

        var (models, projects) = database.Aggregation.FirstUses();
        Assert.Equal(BucketEdge, Assert.Single(models));
        Assert.Equal(BucketEdge, Assert.Single(projects));

        var windows = new[]
        {
            new TimeWindow(BucketEdge, BucketEdge + 900),
            new TimeWindow(BucketEdge + 900, BucketEdge + 1_800),
        };
        Assert.Equal(new long[] { 1, 1 }, database.Aggregation.ActiveQuarterHours(windows));

        // Compaction deletes the events behind the boundary; the one after
        // it survives, and every figure above lives on the rollups alone.
        database.Compaction.Compact(BucketEdge + 900);
        Assert.Equal(1L, database.Read(connection =>
        {
            using var command = connection.CreateCommand();
            command.CommandText = "SELECT count(*) FROM usage_events";
            return command.ExecuteScalar()!;
        }));
        Assert.Equal(BucketEdge, database.Aggregation.Earliest());
        var (afterModels, afterProjects) = database.Aggregation.FirstUses();
        Assert.Equal(BucketEdge, Assert.Single(afterModels));
        Assert.Equal(BucketEdge, Assert.Single(afterProjects));
    }

    [Fact(DisplayName = "busy span costs list only the priced stretches that hold usage")]
    public void busy_span_costs_list_only_the_priced_stretches()
    {
        using var scratch = new TestDirectory();
        using var database = Open(scratch);
        Price(database, ProviderKeys.Codex, "alpha");
        Ingest(database, ProviderKeys.Codex,
            Record(BucketEdge + 10, 1_000_000, 0, id: "e1"),
            Record(BucketEdge + 950, 2_000_000, 0, id: "e2", model: null));

        var costs = database.Aggregation.BusySpanCosts(
            new TimeWindow(BucketEdge, BucketEdge + 1_800), 900);

        // The unpriced event's stretch is absent, not zero: it never held
        // priced usage.
        Assert.Equal(new long[] { 3_000_000_000L }, costs);
    }

    [Fact(DisplayName = "earliest is null before anything is tracked")]
    public void earliest_is_null_before_anything_is_tracked()
    {
        using var scratch = new TestDirectory();
        using var database = Open(scratch);

        Assert.Null(database.Aggregation.Earliest());
    }
}
