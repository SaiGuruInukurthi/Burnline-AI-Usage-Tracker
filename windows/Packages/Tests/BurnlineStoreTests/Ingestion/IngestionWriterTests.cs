//
//  IngestionWriterTests.cs
//  Burnline (Windows port)
//
//  Copyright (C) 2026 Challapalli Harshavardhan Reddy
//  Licensed under the GNU Affero General Public License v3. See LICENSE and NOTICE.
//

using BurnlineCore.Models;
using BurnlineCore.Money;
using BurnlineCore.Pricing;
using BurnlineCore.Providers;
using BurnlineStore.Database;
using BurnlineStore.Ingestion;
using BurnlineStore.Repositories;
using BurnlineStore.Schema;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Time.Testing;
using Xunit;

namespace BurnlineStoreTests.Ingestion;

public sealed class IngestionWriterTests
{
    private static readonly DateTimeOffset OpenedAt = new(2026, 11, 21, 12, 0, 0, TimeSpan.Zero);

    private static BurnlineDatabase Open(TestDirectory scratch, FakeTimeProvider? clock = null)
    {
        var time = clock ?? new FakeTimeProvider(OpenedAt);
        return BurnlineDatabase.Open(Path.Combine(scratch.Root, "burnline.sqlite"), time);
    }

    private static ProjectCandidate Project(string name, bool exists = true) =>
        new(ProjectIdentity.GitRemote($"github.com/someone/{name}"), name,
            $@"C:\work\{name}", exists);

    private static IncomingUsage Record(long at, long input, long output, string id = "e1", string session = "s1",
                                        string? model = "alpha", ProjectCandidate? project = null,
                                        string? tier = null, long cached = 0, long write = 0) =>
        new(id, session, project, model, at, new TokenCounts(input, cached, write, 0, output), tier,
            "codex_jsonl", "rollout.jsonl", "1", at);

    /// <summary>$3 input, $0.30 cached, $3.75 five-minute write, $15 output;
    /// every figure below is hand-computed from these.</summary>
    private static TokenRates Rates => new(
        input: new Nanodollars(3_000_000_000L),
        cachedInput: new Nanodollars(300_000_000L),
        cacheWrite: new Nanodollars(3_750_000_000L),
        output: new Nanodollars(15_000_000_000L));

    /// <summary>Prices the model at standard rates from the epoch on, and
    /// returns the version id.</summary>
    private static long Price(BurnlineDatabase database, string providerKey, string rawModel)
    {
        var model = database.Models.Resolve(providerKey, rawModel, 0);
        Assert.NotNull(model.ModelId);
        var version = database.Pricing.Append(model.ModelId.Value, 0, null, ServiceTier.Standard, 0,
                                              Rates, "bundled", PricingConfidence.Exact);
        return version.Id;
    }

    private static object? Scalar(BurnlineDatabase database, string sql, params (string Name, object? Value)[] args)
    {
        return database.Read(connection =>
        {
            using var command = new SqliteCommand(sql, connection);
            foreach (var (name, value) in args)
                command.Parameters.AddWithValue(name, value ?? DBNull.Value);
            return command.ExecuteScalar();
        });
    }

    private static long Count(BurnlineDatabase database, string table) =>
        Convert.ToInt64(Scalar(database, $"SELECT COUNT(*) FROM {table}"));

    [Fact(DisplayName = "a first batch writes events, identities, pricing and rollups together")]
    public void a_first_batch_writes_events_identities_pricing_and_rollups_together()
    {
        using var scratch = new TestDirectory();
        using var database = Open(scratch);
        Price(database, ProviderKeys.Codex, "alpha");

        var at = 1_700_000_000L;
        var outcome = database.Ingestion.Ingest(
        [
            Record(at, input: 1_000_000, output: 1_000_000, id: "e1", project: Project("burnline")),
            Record(at + 10, input: 500_000, output: 0, id: "e2", project: Project("burnline")),
            Record(at + 20, input: 250_000, output: 0, id: "e3", project: Project("burnline")),
        ], [], ProviderKeys.Codex);

        Assert.Equal(new IngestionOutcome(3, 0), outcome);

        // The session spans its records, the project keeps its derived name,
        // and both ends are written from the earliest and latest time alone.
        Assert.Equal(at, Scalar(database, "SELECT started_at FROM sessions"));
        Assert.Equal(at + 20, Scalar(database, "SELECT ended_at FROM sessions"));
        Assert.Equal("github.com/someone/burnline", Scalar(database, "SELECT identity_key FROM projects"));
        Assert.Equal("burnline", Scalar(database, "SELECT display_name FROM projects"));
        Assert.Equal(at, Scalar(database, "SELECT first_seen_at FROM projects"));
        Assert.Equal(at + 20, Scalar(database, "SELECT last_seen_at FROM projects"));

        // The event: priced at its own time, tokens exact, source once.
        Assert.Equal(1_000_000L, Scalar(database, "SELECT input_tokens FROM usage_events WHERE source_event_id = 'e1'"));
        Assert.Equal(18_000_000_000L, Scalar(database, "SELECT cost_nanos FROM usage_events WHERE source_event_id = 'e1'"));
        Assert.Equal("exact", Scalar(database, "SELECT pricing_confidence FROM usage_events WHERE source_event_id = 'e1'"));
        Assert.Equal(1L, Count(database, "source_files"));

        // The rollups the triggers keep, cross-checked against the events.
        Assert.Equal(3L, Scalar(database, "SELECT events FROM usage_rollups"));
        Assert.Equal(20_250_000_000L, Scalar(database, "SELECT cost_nanos FROM usage_rollups"));
        Assert.Equal(0L, Scalar(database, "SELECT unpriced_events FROM usage_rollups"));
    }

    [Fact(DisplayName = "EC-R1 an event exactly on a price boundary takes the new price through ingestion")]
    public void EC_R1_an_event_exactly_on_a_price_boundary_takes_the_new_price_through_ingestion()
    {
        using var scratch = new TestDirectory();
        using var database = Open(scratch);
        var model = database.Models.Resolve(ProviderKeys.Codex, "alpha", 0);
        var boundary = 1_800_000_000L;
        database.Pricing.Append(model.ModelId!.Value, 0, boundary, ServiceTier.Standard, 0,
                                 new TokenRates(input: new Nanodollars(1_000_000_000L)), "bundled",
                                 PricingConfidence.Exact);
        database.Pricing.Append(model.ModelId!.Value, boundary, null, ServiceTier.Standard, 0,
                                 new TokenRates(input: new Nanodollars(2_000_000_000L)), "bundled",
                                 PricingConfidence.Exact);

        database.Ingestion.Ingest(
        [
            Record(boundary - 1, input: 1_000_000, output: 0, id: "before"),
            Record(boundary, input: 1_000_000, output: 0, id: "at"),
        ], [], ProviderKeys.Codex);

        Assert.Equal(1_000_000_000L,
            Scalar(database, "SELECT cost_nanos FROM usage_events WHERE source_event_id = 'before'"));
        Assert.Equal(2_000_000_000L,
            Scalar(database, "SELECT cost_nanos FROM usage_events WHERE source_event_id = 'at'"));
    }

    [Fact(DisplayName = "EC-U3 an unpriced event stores a null cost, never a zero")]
    public void EC_U3_an_unpriced_event_stores_a_null_cost_never_a_zero()
    {
        using var scratch = new TestDirectory();
        using var database = Open(scratch);

        var outcome = database.Ingestion.Ingest([Record(1_700_000_000L, 1_000_000, 1_000_000)],
                                                [], ProviderKeys.Codex);

        Assert.Equal(1, outcome.EventsWritten);
        Assert.Equal(DBNull.Value,
            Scalar(database, "SELECT cost_nanos FROM usage_events"));
        Assert.Equal(DBNull.Value,
            Scalar(database, "SELECT pricing_version_id FROM usage_events"));
        Assert.Equal(1L, Scalar(database, "SELECT unpriced_events FROM usage_rollups"));
    }

    [Fact(DisplayName = "a model field holding a non-model never prices, but still counts")]
    public void a_model_field_holding_a_non_model_never_prices_but_still_counts()
    {
        using var scratch = new TestDirectory();
        using var database = Open(scratch);

        database.Ingestion.Ingest([Record(1_700_000_000L, 10, 10, model: "<synthetic>")],
                                  [], ProviderKeys.Codex);

        Assert.Equal("non_model", Scalar(database, "SELECT kind FROM models"));
        Assert.Equal(DBNull.Value, Scalar(database, "SELECT cost_nanos FROM usage_events"));
        Assert.Equal(1L, Scalar(database, "SELECT events FROM usage_rollups"));
    }

    [Fact(DisplayName = "an empty model field still counts the event")]
    public void an_empty_model_field_still_counts_the_event()
    {
        using var scratch = new TestDirectory();
        using var database = Open(scratch);

        database.Ingestion.Ingest([Record(1_700_000_000L, 10, 10, model: null)], [], ProviderKeys.Codex);

        Assert.Equal(DBNull.Value, Scalar(database, "SELECT model_id FROM usage_events"));
        Assert.Equal(1L, Count(database, "usage_events"));
    }

    [Fact(DisplayName = "a re-read of the same file adds nothing, whichever order it arrives in")]
    public void a_re_read_of_the_same_file_adds_nothing_whichever_order_it_arrives_in()
    {
        using var scratch = new TestDirectory();
        using var database = Open(scratch);
        var records = new[]
        {
            Record(1_700_000_000L, 1_000_000, 1_000_000, id: "e1"),
            Record(1_700_000_000L + 1, 500_000, 500_000, id: "e2"),
        };

        database.Ingestion.Ingest(records, [], ProviderKeys.Codex);
        var again = database.Ingestion.Ingest(records.Reverse().ToArray(), [], ProviderKeys.Codex);

        Assert.Equal(0, again.EventsWritten);
        Assert.Equal(2L, Count(database, "usage_events"));
        Assert.Equal(2L, Scalar(database, "SELECT events FROM usage_rollups"));
    }

    [Fact(DisplayName = "a more complete snapshot replaces the stored one, and the rollups follow it")]
    public void a_more_complete_snapshot_replaces_the_stored_one_and_the_rollups_follow_it()
    {
        using var scratch = new TestDirectory();
        using var database = Open(scratch);
        Price(database, ProviderKeys.Codex, "alpha");

        database.Ingestion.Ingest([Record(1_700_000_000L, 1_000_000, output: 100, id: "e1")],
                                  [], ProviderKeys.Codex);
        var completed = database.Ingestion.Ingest(
            [Record(1_700_000_000L, 1_000_000, output: 150, id: "e1")], [], ProviderKeys.Codex);

        Assert.Equal(1, completed.EventsWritten);
        // One event in the table, its cost the final snapshot's, the rollup
        // moved by the update trigger rather than doubled.
        Assert.Equal(1L, Count(database, "usage_events"));
        Assert.Equal(150L, Scalar(database, "SELECT output_tokens FROM usage_events"));
        // $3 of input plus 150 output tokens at $15/M.
        Assert.Equal(3_002_250_000L, Scalar(database, "SELECT cost_nanos FROM usage_events"));
        Assert.Equal(1L, Scalar(database, "SELECT events FROM usage_rollups"));
        Assert.Equal(3_002_250_000L, Scalar(database, "SELECT cost_nanos FROM usage_rollups"));
    }

    [Fact(DisplayName = "a less complete snapshot is dropped, and an equal one changes nothing")]
    public void a_less_complete_snapshot_is_dropped_and_an_equal_one_changes_nothing()
    {
        using var scratch = new TestDirectory();
        using var database = Open(scratch);
        Price(database, ProviderKeys.Codex, "alpha");

        database.Ingestion.Ingest([Record(1_700_000_000L, 1_000_000, output: 150, id: "e1")],
                                  [], ProviderKeys.Codex);
        var shrunk = database.Ingestion.Ingest(
            [Record(1_700_000_000L, 1_000_000, output: 100, id: "e1")], [], ProviderKeys.Codex);
        var equal = database.Ingestion.Ingest(
            [Record(1_700_000_000L, 900_000, output: 150, id: "e1")], [], ProviderKeys.Codex);

        Assert.Equal(0, shrunk.EventsWritten);
        Assert.Equal(0, equal.EventsWritten);
        Assert.Equal(1_000_000L, Scalar(database, "SELECT input_tokens FROM usage_events"));
        Assert.Equal(150L, Scalar(database, "SELECT output_tokens FROM usage_events"));
    }

    [Fact(DisplayName = "an equal output with more prompt tokens completes the stored snapshot")]
    public void an_equal_output_with_more_prompt_tokens_completes_the_stored_snapshot()
    {
        using var scratch = new TestDirectory();
        using var database = Open(scratch);
        Price(database, ProviderKeys.Codex, "alpha");

        database.Ingestion.Ingest([Record(1_700_000_000L, 1_000_000, output: 150, id: "e1")],
                                  [], ProviderKeys.Codex);
        var completed = database.Ingestion.Ingest(
            [Record(1_700_000_000L, 1_000_000, output: 150, cached: 500_000, id: "e1")], [], ProviderKeys.Codex);

        Assert.Equal(1, completed.EventsWritten);
        Assert.Equal(500_000L, Scalar(database, "SELECT cached_input_tokens FROM usage_events"));
    }

    [Fact(DisplayName = "a vanished directory joins the session's project instead of splitting it")]
    public void a_vanished_directory_joins_the_session_s_project_instead_of_splitting_it()
    {
        using var scratch = new TestDirectory();
        using var database = Open(scratch);
        var at = 1_700_000_000L;

        database.Ingestion.Ingest(
            [Record(at, 10, 10, id: "e1", project: Project("burnline"))], [], ProviderKeys.Codex);
        database.Ingestion.Ingest(
            [Record(at + 1, 10, 10, id: "e2", project: Project("moved-away", exists: false))],
            [], ProviderKeys.Codex);

        // The stale path never became a project; the session's own project took it.
        Assert.Equal(1L, Count(database, "projects"));
        Assert.Equal(2L, Count(database, "usage_events"));
        Assert.Equal(2L,
            Scalar(database, "SELECT COUNT(*) FROM usage_events WHERE project_id = (SELECT id FROM projects)"));
        Assert.Equal(at + 1, Scalar(database, "SELECT last_seen_at FROM projects"));
    }

    [Fact(DisplayName = "a vanished directory with no session project yet still names its candidate")]
    public void a_vanished_directory_with_no_session_project_yet_still_names_its_candidate()
    {
        using var scratch = new TestDirectory();
        using var database = Open(scratch);

        database.Ingestion.Ingest(
            [Record(1_700_000_000L, 10, 10, id: "e1", project: Project("moved-away", exists: false))],
            [], ProviderKeys.Codex);

        Assert.Equal(1L, Count(database, "projects"));
        Assert.Equal("github.com/someone/moved-away", Scalar(database, "SELECT identity_key FROM projects"));
    }

    [Fact(DisplayName = "the priority tier is honoured when the model prices it, exactly as recorded")]
    public void the_priority_tier_is_honoured_when_the_model_prices_it_exactly_as_recorded()
    {
        using var scratch = new TestDirectory();
        using var database = Open(scratch);
        var model = database.Models.Resolve(ProviderKeys.Codex, "alpha", 0);
        database.Pricing.Append(model.ModelId!.Value, 0, null, ServiceTier.Standard, 0, Rates,
                                "bundled", PricingConfidence.Exact);
        database.Pricing.Append(model.ModelId!.Value, 0, null, ServiceTier.Priority, 0,
                                new TokenRates(input: new Nanodollars(6_000_000_000L)), "bundled",
                                PricingConfidence.Exact);

        database.Ingestion.Ingest([Record(1_700_000_000L, 1_000_000, 0, tier: "priority")],
                                  [], ProviderKeys.Codex);

        Assert.Equal(6_000_000_000L, Scalar(database, "SELECT cost_nanos FROM usage_events"));
        Assert.Equal("exact", Scalar(database, "SELECT pricing_confidence FROM usage_events"));
    }

    [Fact(DisplayName = "the codex fast tier bills at priority")]
    public void the_codex_fast_tier_bills_at_priority()
    {
        using var scratch = new TestDirectory();
        using var database = Open(scratch);
        var model = database.Models.Resolve(ProviderKeys.Codex, "alpha", 0);
        database.Pricing.Append(model.ModelId!.Value, 0, null, ServiceTier.Standard, 0, Rates,
                                "bundled", PricingConfidence.Exact);
        database.Pricing.Append(model.ModelId!.Value, 0, null, ServiceTier.Priority, 0,
                                new TokenRates(input: new Nanodollars(6_000_000_000L)), "bundled",
                                PricingConfidence.Exact);

        database.Ingestion.Ingest([Record(1_700_000_000L, 1_000_000, 0, tier: "fast")],
                                  [], ProviderKeys.Codex);

        Assert.Equal(6_000_000_000L, Scalar(database, "SELECT cost_nanos FROM usage_events"));
    }

    [Fact(DisplayName = "cache savings are stored with the priced event and summed into the rollups")]
    public void cache_savings_are_stored_with_the_priced_event_and_summed_into_the_rollups()
    {
        using var scratch = new TestDirectory();
        using var database = Open(scratch);
        Price(database, ProviderKeys.Codex, "alpha");

        database.Ingestion.Ingest(
            [Record(1_700_000_000L, 1_000_000, 1_000_000, cached: 500_000, write: 200_000)],
            [], ProviderKeys.Codex);

        // Reads save $1.35 per the priced version's own rates; writes cost more than input.
        Assert.Equal(1_200_000_000L, Scalar(database, "SELECT cache_savings_nanos FROM usage_events"));
        Assert.Equal(700_000L, Scalar(database, "SELECT cache_savings_tokens FROM usage_rollups"));
    }

    [Fact(DisplayName = "parser errors record their reason, and nothing of the line")]
    public void parser_errors_record_their_reason_and_nothing_of_the_line()
    {
        using var scratch = new TestDirectory();
        using var database = Open(scratch);

        var outcome = database.Ingestion.Ingest(
            [],
            [new ParseIssue("rollout.jsonl", 42, "token counts out of range"),
             new ParseIssue("rollout.jsonl", 97, "unreadable JSON")],
            ProviderKeys.Codex);

        Assert.Equal(0, outcome.EventsWritten);
        Assert.Equal(2, outcome.IssuesRecorded);
        Assert.Equal(2L, Count(database, "parser_errors"));
        Assert.Equal("token counts out of range",
            Scalar(database, "SELECT reason FROM parser_errors WHERE line_number = 42"));
        Assert.Equal(OpenedAt.ToUnixTimeSeconds(),
            Scalar(database, "SELECT occurred_at FROM parser_errors WHERE line_number = 42"));
    }

    [Fact(DisplayName = "the source state saves with the batch and reads back exactly")]
    public void the_source_state_saves_with_the_batch_and_reads_back_exactly()
    {
        using var scratch = new TestDirectory();
        using var database = Open(scratch);

        database.Ingestion.Ingest([Record(1_700_000_000L, 10, 10)],
            [], ProviderKeys.Codex,
            new SourceState(ProviderKeys.Codex, "rollout.jsonl", inode: 17, fileSize: 4096,
                            lastModifiedAtSeconds: 1_700_000_000, lastOffset: 2048,
                            lastEventIdentifier: "e1", lastScanAtSeconds: OpenedAt.ToUnixTimeSeconds(),
                            resumeState: """{"session":"s1"}""", lastModifiedNanoseconds: 500));

        var state = database.SourceStates.State(ProviderKeys.Codex, "rollout.jsonl");
        Assert.NotNull(state);
        Assert.Equal(17L, state!.Inode);
        Assert.Equal(4096L, state.FileSize);
        Assert.Equal(2048L, state.LastOffset);
        Assert.Equal("e1", state.LastEventIdentifier);
        Assert.Equal("""{"session":"s1"}""", state.ResumeState);
        Assert.Equal(500L, state.LastModifiedNanoseconds);
    }

    [Fact(DisplayName = "history from a compacted quarter hour is refused, together with its shared id")]
    public void history_from_a_compacted_quarter_hour_is_refused_together_with_its_shared_id()
    {
        using var scratch = new TestDirectory();
        using var database = Open(scratch);
        var boundary = 900_000_000L;
        var occupied = (boundary - 900) / 900;

        database.Write((connection, transaction) =>
        {
            using var move = new SqliteCommand(
                "UPDATE compaction SET compacted_before = $boundary", connection, transaction);
            move.Parameters.AddWithValue("$boundary", boundary);
            move.ExecuteNonQuery();

            // A bucket the rollups count but the events no longer hold: the
            // footprint compaction leaves behind.
            using var rollup = new SqliteCommand(
                """
                INSERT INTO usage_rollups (
                  bucket, provider_id, model_id, project_id, events, input_tokens, cached_input_tokens,
                  cache_write_tokens, cache_write_1h_tokens, output_tokens, reasoning_tokens, cost_nanos,
                  unpriced_events, cache_savings_nanos, cache_savings_tokens)
                VALUES ($bucket, (SELECT id FROM providers WHERE key = 'codex'), 0, 0, 2, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0)
                """,
                connection, transaction);
            rollup.Parameters.AddWithValue("$bucket", occupied);
            rollup.ExecuteNonQuery();
            return 0;
        });

        var before = occupied * 900 + 1;
        var refused = database.Ingestion.Ingest(
        [
            Record(before, 10, 10, id: "shared"),
            Record(before + 60, 10, 10, id: "shared"),
            Record(boundary + 1, 10, 10, id: "fresh"),
        ], [], ProviderKeys.Codex);

        // The occupied quarter hour takes the whole shared id with it; the
        // event after the boundary counts.
        Assert.Equal(1, refused.EventsWritten);
        Assert.Equal(1L, Count(database, "usage_events"));
        Assert.Equal("fresh", Scalar(database, "SELECT source_event_id FROM usage_events"));
    }

    [Fact(DisplayName = "history read after the rest was compacted still counts, when its bucket holds none")]
    public void history_read_after_the_rest_was_compacted_still_counts_when_its_bucket_holds_none()
    {
        using var scratch = new TestDirectory();
        using var database = Open(scratch);
        var boundary = 900_000_000L;

        database.Write((connection, transaction) =>
        {
            using var move = new SqliteCommand(
                "UPDATE compaction SET compacted_before = $boundary", connection, transaction);
            move.Parameters.AddWithValue("$boundary", boundary);
            move.ExecuteNonQuery();
            return 0;
        });

        // A bucket with no compacted history in it: the rollups there count
        // exactly the stored events, of which there are none.
        var late = boundary - 450;
        var outcome = database.Ingestion.Ingest([Record(late, 10, 10)], [], ProviderKeys.Codex);

        Assert.Equal(1, outcome.EventsWritten);
        Assert.Equal(1L, Count(database, "usage_events"));
    }

    [Fact(DisplayName = "providers are seeded at open, and an unknown key is refused")]
    public void providers_are_seeded_at_open_and_an_unknown_key_is_refused()
    {
        using var scratch = new TestDirectory();
        using var database = Open(scratch);

        Assert.Equal(2L, Count(database, "providers"));
        Assert.Equal(1L, database.ProviderId(ProviderKeys.ClaudeCode));
        Assert.Equal(2L, database.ProviderId(ProviderKeys.Codex));
        Assert.Throws<StoreException>(() => database.ProviderId("cursor"));
    }

    [Fact(DisplayName = "EC-D6 a newer database is refused before the file is touched")]
    public void EC_D6_a_newer_database_is_refused_before_the_file_is_touched()
    {
        using var scratch = new TestDirectory();
        var database = Path.Combine(scratch.Root, "burnline.sqlite");
        new SchemaRunner(SchemaBundle.Default(), TimeProvider.System).Migrate(database,
            Path.Combine(scratch.Root, "backups"));

        using (var open = new SqliteConnection(
                   new SqliteConnectionStringBuilder { DataSource = database, Pooling = false }.ToString()))
        {
            open.Open();
            using var bump = new SqliteCommand("PRAGMA user_version = 15", open);
            bump.ExecuteNonQuery();
        }

        Assert.Throws<SchemaTooNewException>(() => BurnlineDatabase.Open(database, TimeProvider.System));
    }

    [Fact(DisplayName = "a file that is not a database is refused with its reason")]
    public void a_file_that_is_not_a_database_is_refused_with_its_reason()
    {
        using var scratch = new TestDirectory();
        var database = Path.Combine(scratch.Root, "burnline.sqlite");
        File.WriteAllText(database, "not a database at all, just text");

        Assert.Throws<SchemaException>(() => BurnlineDatabase.Open(database, TimeProvider.System));
    }
}
