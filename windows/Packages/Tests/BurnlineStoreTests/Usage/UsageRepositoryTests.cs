//
//  UsageRepositoryTests.cs
//  Burnline (Windows port)
//
//  Copyright (C) 2026 Challapalli Harshavardhan Reddy
//  Licensed under the GNU Affero General Public License v3. See LICENSE and NOTICE.
//

using BurnlineCore.Money;
using BurnlineCore.Providers;
using BurnlineCore.Usage;
using BurnlineStore.Schema;
using BurnlineStore.Usage;
using Microsoft.Data.Sqlite;
using Xunit;

namespace BurnlineStoreTests.Usage;

public sealed class UsageRepositoryTests
{
    private static void Execute(SqliteConnection connection, string sql)
    {
        using var command = new SqliteCommand(sql, connection);
        command.ExecuteNonQuery();
    }

    /// <summary>A database at v14 carrying three events with hand-pinned values.</summary>
    private static string Migrated(string directory)
    {
        var database = Path.Combine(directory, "burnline.sqlite");
        new SchemaRunner(SchemaBundle.Default(), TimeProvider.System)
            .Migrate(database, Path.Combine(directory, "backups"));

        using var connection = new SqliteConnection(
            new SqliteConnectionStringBuilder { DataSource = database, Pooling = false }.ToString());
        connection.Open();
        Execute(connection,
            """
            INSERT INTO providers (id, key, display_name, enabled, created_at) VALUES
              (1, 'claude_code', 'Claude Code', 1, 1760000000),
              (2, 'codex', 'Codex', 1, 1760000000);
            INSERT INTO models (id, provider_id, canonical_name, display_name, family, kind, created_at) VALUES
              (1, 1, 'claude-sonnet-4-5', 'Claude Sonnet 4.5', 'claude', 'model', 1760000000);
            INSERT INTO source_files (id, provider_id, source_type, path) VALUES
              (1, 1, 'claude_code_jsonl', '/home/u/.claude/projects/one.jsonl'),
              (2, 2, 'codex_jsonl', '/home/u/.codex/sessions/one.jsonl');
            """);
        Execute(connection,
            """
            INSERT INTO usage_events (
              id, provider_id, model_id, session_id, project_id, timestamp,
              input_tokens, cached_input_tokens, cache_write_tokens, cache_write_1h_tokens,
              output_tokens, reasoning_tokens, service_tier, pricing_version_id, cost_nanos,
              pricing_confidence, source_file_id, source_event_id, source_schema_version,
              source_offset, created_at)
            VALUES
              (1, 1, 1, NULL, NULL, 1000, 11, 22, 33, 21, 44, 55, NULL, NULL, 1234567890,
               'exact', 1, 'evt-1', 'test-1', 42, 1760000000),
              (2, 2, NULL, NULL, NULL, 1000, 66, 0, 0, 0, 77, 0, 'priority', NULL, NULL,
               NULL, 2, 'evt-2', NULL, NULL, 1760000000),
              (3, 1, NULL, NULL, NULL, 2000, 1, 0, 0, 0, 2, 0, NULL, NULL, 5,
               'exact', 1, 'evt-3', 'test-1', 84, 1760000000);
            """);
        connection.Close();
        return database;
    }

    private static UsageEvent ExpectedFirstEvent => new(
        Id: 1, ProviderKey: ProviderKeys.ClaudeCode, ProviderId: 1, ModelId: 1, SessionId: null, ProjectId: null,
        TimestampUtcSeconds: 1000, InputTokens: 11, CachedInputTokens: 22, CacheWriteTokens: 33,
        CacheWrite1hTokens: 21, OutputTokens: 44, ReasoningTokens: 55, ServiceTier: null,
        PricingVersionId: null, Cost: new Nanodollars(1_234_567_890), PricingConfidence: "exact",
        CacheSavings: null, SourceFileId: 1, SourceEventId: "evt-1", SourceSchemaVersion: "test-1",
        SourceOffset: 42);

    [Fact(DisplayName = "an event reads back exactly as stored, every field")]
    public void an_event_reads_back_exactly_as_stored()
    {
        using var scratch = new TestDirectory();
        var repository = new UsageRepository(Migrated(scratch.Root));

        var events = repository.ReadEvents(0, 3000);

        var first = Assert.Single(events, usage => usage.Id == 1);
        Assert.Equal(ExpectedFirstEvent, first);
    }

    [Fact(DisplayName = "a cost the database never priced reads back null, never zero")]
    public void a_cost_the_database_never_priced_reads_back_null()
    {
        using var scratch = new TestDirectory();
        var repository = new UsageRepository(Migrated(scratch.Root));

        var unpriced = Assert.Single(repository.ReadEvents(0, 3000), usage => usage.Id == 2);

        Assert.Null(unpriced.Cost);
        Assert.Null(unpriced.PricingConfidence);
        Assert.Equal("priority", unpriced.ServiceTier);
        // The tokens are still facts, so the unpriced event still counts.
        Assert.Equal(66, unpriced.InputTokens);
        Assert.Equal(77, unpriced.OutputTokens);
        var totals = UsageTotals.Sum(repository.ReadEvents(0, 3000));
        Assert.Equal(3, totals.Events);
        Assert.Equal(1_234_567_895L, totals.Cost.Value);
        Assert.Equal(1, totals.UnpricedEvents);
    }

    [Fact(DisplayName = "the range is half-open: an event on the end edge is the next range's")]
    public void the_range_is_half_open()
    {
        using var scratch = new TestDirectory();
        var repository = new UsageRepository(Migrated(scratch.Root));

        Assert.Equal(new[] { 1L, 2L }, repository.ReadEvents(0, 2000).Select(usage => usage.Id));
        Assert.Equal(new long[] { 3 }, repository.ReadEvents(2000, 3000).Select(usage => usage.Id));
        Assert.Empty(repository.ReadEvents(0, 1000));
    }

    [Fact(DisplayName = "events on one timestamp order by id, so re-reading is stable")]
    public void events_on_one_timestamp_order_by_id()
    {
        using var scratch = new TestDirectory();
        var repository = new UsageRepository(Migrated(scratch.Root));

        Assert.Equal(new[] { 1L, 2L }, repository.ReadEvents(1000, 1001).Select(usage => usage.Id));
    }

    [Fact(DisplayName = "a provider filter reads that provider's rows alone")]
    public void a_provider_filter_reads_that_providers_rows_alone()
    {
        using var scratch = new TestDirectory();
        var repository = new UsageRepository(Migrated(scratch.Root));

        Assert.Equal(new[] { 1L, 3L },
            repository.ReadEvents(0, 3000, ProviderKeys.ClaudeCode).Select(usage => usage.Id));
        Assert.Equal(new long[] { 2 },
            repository.ReadEvents(0, 3000, ProviderKeys.Codex).Select(usage => usage.Id));
    }

    [Fact(DisplayName = "a provider that does not exist is refused, not read as empty")]
    public void a_provider_that_does_not_exist_is_refused()
    {
        using var scratch = new TestDirectory();
        var repository = new UsageRepository(Migrated(scratch.Root));

        Assert.Throws<ArgumentException>(() => repository.ReadEvents(0, 3000, "cursor"));
    }

    [Fact(DisplayName = "EC-D6 a database newer than the build is refused by the reader too")]
    public void EC_D6_a_database_newer_than_the_build_is_refused_by_the_reader()
    {
        using var scratch = new TestDirectory();
        var database = Migrated(scratch.Root);
        using (var connection = new SqliteConnection(
                   new SqliteConnectionStringBuilder { DataSource = database, Pooling = false }.ToString()))
        {
            connection.Open();
            Execute(connection, "PRAGMA user_version = 15");
        }

        var error = Assert.Throws<SchemaTooNewException>(
            () => new UsageRepository(database).ReadEvents(0, 3000));
        Assert.Equal(15, error.FoundVersion);
        Assert.Equal(14, error.UnderstoodVersion);
    }

    [Fact(DisplayName = "a file with no Burnline schema is refused with its reason")]
    public void a_file_with_no_burnline_schema_is_refused_with_its_reason()
    {
        using var scratch = new TestDirectory();
        var database = Path.Combine(scratch.Root, "empty.sqlite");
        File.WriteAllText(database, "");

        var error = Assert.Throws<SchemaException>(() => new UsageRepository(database).ReadEvents(0, 3000));
        Assert.Contains("no Burnline schema", error.Message);
    }

    [Fact(DisplayName = "the schema's triggers keep the rollups exact for every event written")]
    public void the_schemas_triggers_keep_the_rollups_exact()
    {
        using var scratch = new TestDirectory();
        var database = Migrated(scratch.Root);
        using var connection = new SqliteConnection(
            new SqliteConnectionStringBuilder { DataSource = database, Pooling = false }.ToString());
        connection.Open();
        using var command = new SqliteCommand(
            "SELECT sum(events), sum(input_tokens), sum(cost_nanos), sum(unpriced_events) FROM usage_rollups",
            connection);
        using var reader = command.ExecuteReader();
        Assert.True(reader.Read());
        Assert.Equal(3L, reader.GetInt64(0));
        Assert.Equal(78L, reader.GetInt64(1));
        Assert.Equal(1_234_567_895L, reader.GetInt64(2));
        Assert.Equal(1L, reader.GetInt64(3));
    }
}
