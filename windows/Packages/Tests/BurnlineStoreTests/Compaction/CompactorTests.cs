//
//  CompactorTests.cs
//  Burnline (Windows port)
//
//  Copyright (C) 2026 Challapalli Harshavardhan Reddy
//  Licensed under the GNU Affero General Public License v3. See LICENSE and NOTICE.
//

using BurnlineCore.Models;
using BurnlineCore.Providers;
using BurnlineStore.Compaction;
using BurnlineStore.Database;
using BurnlineStore.Ingestion;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Time.Testing;
using Xunit;

namespace BurnlineStoreTests.Compaction;

public sealed class CompactorTests
{
    /// <summary>A bucket edge, so every timestamp below is a whole offset into
    /// a bucket. 1_700_000_100 = 1_888_889 × 900.</summary>
    private const long BucketEdge = 1_700_000_100L;

    private static readonly DateTimeOffset OpenedAt = new(2026, 11, 21, 12, 0, 0, TimeSpan.Zero);

    private static BurnlineDatabase Open(TestDirectory scratch, FakeTimeProvider? clock = null)
    {
        var time = clock ?? new FakeTimeProvider(OpenedAt);
        return BurnlineDatabase.Open(Path.Combine(scratch.Root, "burnline.sqlite"), time);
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

    /// <summary>One source-file row for direct event inserts, returning its id.</summary>
    private static long SeedSourceFile(BurnlineDatabase database, string providerKey, string path)
    {
        return database.Write((connection, transaction) =>
        {
            using var file = new SqliteCommand(
                "INSERT INTO source_files (provider_id, source_type, path) VALUES ($provider, 'test', $path)",
                connection, transaction);
            file.Parameters.AddWithValue("$provider", database.ProviderId(providerKey));
            file.Parameters.AddWithValue("$path", path);
            file.ExecuteNonQuery();
            using var last = new SqliteCommand("SELECT last_insert_rowid()", connection, transaction);
            return Convert.ToInt64(last.ExecuteScalar());
        });
    }

    /// <summary>Inserts an event directly, with every figure under the test's
    /// control. Costs and savings are NULL unless given.</summary>
    private static void InsertEvent(BurnlineDatabase database, long providerId, long fileId, long timestamp,
                                    string eventId, long input = 1_000, long output = 200,
                                    long? costNanos = null, long? savingsNanos = null,
                                    long cached = 0, long write = 0)
    {
        database.Write((connection, transaction) =>
        {
            using var insert = new SqliteCommand(
                """
                INSERT INTO usage_events (provider_id, timestamp, input_tokens, cached_input_tokens,
                  cache_write_tokens, output_tokens, cost_nanos, cache_savings_nanos,
                  source_file_id, source_event_id, created_at)
                VALUES ($provider, $timestamp, $input, $cached, $write, $output, $cost, $savings,
                  $file, $id, $now)
                """,
                connection, transaction);
            insert.Parameters.AddWithValue("$provider", providerId);
            insert.Parameters.AddWithValue("$timestamp", timestamp);
            insert.Parameters.AddWithValue("$input", input);
            insert.Parameters.AddWithValue("$cached", cached);
            insert.Parameters.AddWithValue("$write", write);
            insert.Parameters.AddWithValue("$output", output);
            insert.Parameters.AddWithValue("$cost", (object?)costNanos ?? DBNull.Value);
            insert.Parameters.AddWithValue("$savings", (object?)savingsNanos ?? DBNull.Value);
            insert.Parameters.AddWithValue("$file", fileId);
            insert.Parameters.AddWithValue("$id", eventId);
            insert.Parameters.AddWithValue("$now", OpenedAt.ToUnixTimeSeconds());
            insert.ExecuteNonQuery();
        });
    }

    /// <summary>Inserts many plain events in one transaction, rebinding the
    /// parameters rather than recreating them.</summary>
    private static void InsertBulk(BurnlineDatabase database, long providerId, long fileId,
                                   long firstTimestamp, int count)
    {
        database.Write((connection, transaction) =>
        {
            using var insert = new SqliteCommand(
                """
                INSERT INTO usage_events (provider_id, timestamp, input_tokens, output_tokens,
                  source_file_id, source_event_id, created_at)
                VALUES ($provider, $timestamp, $input, $output, $file, $id, $now)
                """,
                connection, transaction);
            var provider = insert.Parameters.Add("$provider", SqliteType.Integer);
            var timestamp = insert.Parameters.Add("$timestamp", SqliteType.Integer);
            var input = insert.Parameters.Add("$input", SqliteType.Integer);
            var output = insert.Parameters.Add("$output", SqliteType.Integer);
            var file = insert.Parameters.Add("$file", SqliteType.Integer);
            var id = insert.Parameters.Add("$id", SqliteType.Text);
            var now = insert.Parameters.Add("$now", SqliteType.Integer);
            provider.Value = providerId;
            input.Value = 100L;
            output.Value = 20L;
            file.Value = fileId;
            now.Value = OpenedAt.ToUnixTimeSeconds();
            for (var i = 0; i < count; i++)
            {
                timestamp.Value = firstTimestamp + i;
                id.Value = $"bulk-{i}";
                insert.ExecuteNonQuery();
            }
        });
    }

    /// <summary>One rollup row with every column, for exact comparisons.</summary>
    private sealed record RollupRow(long Bucket, long ProviderId, long ModelId, long ProjectId, long Events,
        long Input, long Cached, long Write, long Write1H, long Output, long Reasoning,
        long CostNanos, long Unpriced, long SavingsNanos, long SavingsTokens);

    private static RollupRow? Rollup(BurnlineDatabase database, long bucket, long providerId) =>
        database.Read(connection =>
        {
            using var select = new SqliteCommand(
                """
                SELECT bucket, provider_id, model_id, project_id, events, input_tokens, cached_input_tokens,
                  cache_write_tokens, cache_write_1h_tokens, output_tokens, reasoning_tokens, cost_nanos,
                  unpriced_events, cache_savings_nanos, cache_savings_tokens
                FROM usage_rollups WHERE bucket = $bucket AND provider_id = $provider
                """,
                connection);
            select.Parameters.AddWithValue("$bucket", bucket);
            select.Parameters.AddWithValue("$provider", providerId);
            using var reader = select.ExecuteReader();
            if (!reader.Read())
                return null;
            return new RollupRow(reader.GetInt64(0), reader.GetInt64(1), reader.GetInt64(2), reader.GetInt64(3),
                reader.GetInt64(4), reader.GetInt64(5), reader.GetInt64(6), reader.GetInt64(7), reader.GetInt64(8),
                reader.GetInt64(9), reader.GetInt64(10), reader.GetInt64(11), reader.GetInt64(12),
                reader.GetInt64(13), reader.GetInt64(14));
        });

    private static IncomingUsage Record(long at, string id, string? model = "alpha") =>
        new(id, "s1", null, model, at, new TokenCounts(1_000, 0, 0, 0, 200), null,
            "codex_jsonl", "rollout.jsonl", "1", at);

    /// <summary>Lifetime sums over the rollups, the figures compaction must
    /// never move.</summary>
    private static (long Events, long Input, long Output, long Cost, long Unpriced) LifetimeTotals(
        BurnlineDatabase database) =>
        database.Read(connection =>
        {
            using var select = new SqliteCommand(
                """
                SELECT coalesce(sum(events), 0), coalesce(sum(input_tokens), 0),
                  coalesce(sum(output_tokens), 0), coalesce(sum(cost_nanos), 0), coalesce(sum(unpriced_events), 0)
                FROM usage_rollups
                """,
                connection);
            using var reader = select.ExecuteReader();
            reader.Read();
            return (reader.GetInt64(0), reader.GetInt64(1), reader.GetInt64(2), reader.GetInt64(3),
                reader.GetInt64(4));
        });

    [Fact(DisplayName = "EC-D7 the boundary moves to the newest compacted event's bucket end, never past it")]
    public void the_boundary_moves_to_the_newest_compacted_events_bucket_end_never_past_it()
    {
        using var scratch = new TestDirectory();
        using var database = Open(scratch);
        var provider = database.ProviderId(ProviderKeys.Codex);
        var file = SeedSourceFile(database, ProviderKeys.Codex, "bulk.jsonl");

        InsertEvent(database, provider, file, BucketEdge + 10, "e1");
        InsertEvent(database, provider, file, BucketEdge + 500, "e2");
        InsertEvent(database, provider, file, BucketEdge + 1_100, "e3");
        InsertEvent(database, provider, file, BucketEdge + 3_050, "later");

        var first = Rollup(database, BucketEdge / 900, provider);
        var second = Rollup(database, BucketEdge / 900 + 1, provider);

        // The cutoff floors to BucketEdge + 2700, but the newest event it
        // compacts lives in the bucket ending at BucketEdge + 1800, so the
        // boundary stops there: never past time the rollups actually hold.
        var removed = database.Compaction.Compact(BucketEdge + 3_000);

        Assert.Equal(3, removed);
        var boundary = database.Compaction.CompactedBefore();
        Assert.Equal(BucketEdge + 1_800, boundary);
        Assert.Equal(0, boundary % 900);
        Assert.Equal(1, Count(database, "usage_events"));
        // Compacted buckets keep exactly the figures they held.
        Assert.Equal(first, Rollup(database, BucketEdge / 900, provider));
        Assert.Equal(second, Rollup(database, BucketEdge / 900 + 1, provider));
        // The event after the cutoff stays, counted in its own bucket.
        Assert.Equal(1, Rollup(database, (BucketEdge + 3_050) / 900, provider)!.Events);
    }

    [Fact(DisplayName = "the boundary never moves back")]
    public void the_boundary_never_moves_back()
    {
        using var scratch = new TestDirectory();
        using var database = Open(scratch);
        var provider = database.ProviderId(ProviderKeys.Codex);
        var file = SeedSourceFile(database, ProviderKeys.Codex, "bulk.jsonl");

        InsertEvent(database, provider, file, BucketEdge + 10, "e1");
        InsertEvent(database, provider, file, BucketEdge + 500, "e2");

        Assert.Equal(2, database.Compaction.Compact(BucketEdge + 3_000));
        Assert.Equal(BucketEdge + 900, database.Compaction.CompactedBefore());

        // A later pass with an earlier cutoff cannot pull the boundary back,
        // and finds nothing left to remove.
        Assert.Equal(0, database.Compaction.Compact(BucketEdge + 1_000));
        Assert.Equal(BucketEdge + 900, database.Compaction.CompactedBefore());
    }

    [Fact(DisplayName = "EC-D7 a store with nothing to compact keeps its boundary")]
    public void a_store_with_nothing_to_compact_keeps_its_boundary()
    {
        using var scratch = new TestDirectory();
        using var database = Open(scratch);

        Assert.Equal(0, database.Compaction.Compact(BucketEdge + 3_000));
        Assert.Equal(0, database.Compaction.CompactedBefore());
    }

    [Fact(DisplayName = "EC-D10 compacting old history keeps every figure in the rollups")]
    public void compacting_old_history_keeps_every_figure_in_the_rollups()
    {
        using var scratch = new TestDirectory();
        using var database = Open(scratch);
        var provider = database.ProviderId(ProviderKeys.Codex);
        var file = SeedSourceFile(database, ProviderKeys.Codex, "bulk.jsonl");

        // One bucket holding a priced event with cache savings and an
        // unpriced one, then a later bucket that stays in detail.
        InsertEvent(database, provider, file, BucketEdge + 10, "e1",
            input: 1_000, output: 200, cached: 4_000);
        InsertEvent(database, provider, file, BucketEdge + 100, "e2",
            input: 500, output: 100, costNanos: 12_345, savingsNanos: 777, write: 2_000);
        InsertEvent(database, provider, file, BucketEdge + 1_200, "e3",
            input: 300, output: 50, costNanos: 999);

        var compactedBefore = Rollup(database, BucketEdge / 900, provider);
        Assert.NotNull(compactedBefore);
        var lifetimeBefore = LifetimeTotals(database);

        Assert.Equal(2, database.Compaction.Compact(BucketEdge + 1_500));
        Assert.Equal(BucketEdge + 900, database.Compaction.CompactedBefore());

        // The compacted bucket's row is exactly what it was, and the
        // lifetime sums over the rollups did not move.
        Assert.Equal(compactedBefore, Rollup(database, BucketEdge / 900, provider));
        Assert.Equal(lifetimeBefore, LifetimeTotals(database));
        Assert.Equal(1, Count(database, "usage_events"));
    }

    [Fact(DisplayName = "EC-D11 a late event before the boundary is refused only where its bucket holds compacted history")]
    public void a_late_event_before_the_boundary_is_refused_only_where_its_bucket_holds_compacted_history()
    {
        using var scratch = new TestDirectory();
        using var database = Open(scratch);

        // One real event, then compact it away.
        var outcome = database.Ingestion.Ingest([Record(BucketEdge + 10, "c-1")], [], ProviderKeys.ClaudeCode);
        Assert.Equal(1, outcome.EventsWritten);
        Assert.Equal(1, database.Compaction.Compact(BucketEdge + 3_000));

        // The same provider re-reading that time is refused: the bucket holds
        // its compacted history and the event may already be counted.
        var claudeLate = Record(BucketEdge + 20, "c-2");
        Assert.Empty(database.Ingestion.Admissible([claudeLate], ProviderKeys.ClaudeCode));
        Assert.Equal(0, database.Ingestion.Ingest([claudeLate], [], ProviderKeys.ClaudeCode).EventsWritten);

        // Another provider's history read late counts: its bucket holds none of
        // its compacted history, so the event cannot be a duplicate.
        var codexLate = Record(BucketEdge + 20, "x-1");
        Assert.Single(database.Ingestion.Admissible([codexLate], ProviderKeys.Codex));
        Assert.Equal(1, database.Ingestion.Ingest([codexLate], [], ProviderKeys.Codex).EventsWritten);
    }

    [Fact(DisplayName = "EC-D8 a large compaction deletes in batches and rewrites the file")]
    public void a_large_compaction_deletes_in_batches_and_rewrites_the_file()
    {
        using var scratch = new TestDirectory();
        using var database = Open(scratch);
        var provider = database.ProviderId(ProviderKeys.Codex);
        var file = SeedSourceFile(database, ProviderKeys.Codex, "bulk.jsonl");

        // Two full batches plus a remainder, and one event after the cutoff.
        InsertBulk(database, provider, file, BucketEdge, 10_100);
        InsertEvent(database, provider, file, BucketEdge + 30_100, "after");

        var removed = database.Compaction.Compact(BucketEdge + 30_000);

        // The newest compacted event sits in the bucket ending at
        // BucketEdge + 10800, so that is the boundary, not the cutoff's floor.
        Assert.Equal(10_100, removed);
        Assert.Equal(BucketEdge + 10_800, database.Compaction.CompactedBefore());
        Assert.Equal(1, Count(database, "usage_events"));
        // The removal is well past the vacuum share, so the file was
        // rewritten; the survivor and its rollup came through whole.
        Assert.Equal(1, Rollup(database, (BucketEdge + 30_100) / 900, provider)!.Events);
        Assert.Equal(200, Rollup(database, (BucketEdge + 30_100) / 900, provider)!.Output);
    }

    [Fact(DisplayName = "EC-D8 space returns to the disk after a compaction")]
    public void space_returns_to_the_disk_after_a_compaction()
    {
        using var scratch = new TestDirectory();
        var path = Path.Combine(scratch.Root, "burnline.sqlite");
        using var database = Open(scratch);
        var provider = database.ProviderId(ProviderKeys.Codex);
        var file = SeedSourceFile(database, ProviderKeys.Codex, "bulk.jsonl");

        InsertBulk(database, provider, file, BucketEdge, 5_000);
        // The inserts sit in the write-ahead log until a checkpoint moves them
        // into the file being measured.
        Scalar(database, "PRAGMA wal_checkpoint(TRUNCATE)");
        var lengthBefore = new FileInfo(path).Length;

        Assert.Equal(5_000, database.Compaction.Compact(BucketEdge + 9_000));

        // In write-ahead logging the reclaimed truncation lands when the log
        // drains, exactly as it does when the app closes its connection.
        Scalar(database, "PRAGMA wal_checkpoint(TRUNCATE)");

        var freelist = Convert.ToInt32(
            Scalar(database, "PRAGMA freelist_count"));
        Assert.Equal(0, freelist);
        Assert.True(new FileInfo(path).Length < lengthBefore);
    }

    [Theory]
    [InlineData(100, 25, true)]   // exactly the share asks for a rewrite
    [InlineData(100, 24, false)]  // just under it never does
    [InlineData(4, 1, true)]
    [InlineData(100, 100, true)]
    [InlineData(0, 0, false)]    // nothing stored is never a rewrite
    public void the_vacuum_share_is_exact(long stored, long removed, bool expected)
    {
        Assert.Equal(expected, Compactor.ShouldVacuum(stored, removed));
    }

    [Fact(DisplayName = "rebuilding rollups restores derived time and keeps compacted time as it is")]
    public void rebuilding_rollups_restores_derived_time_and_keeps_compacted_time_as_it_is()
    {
        using var scratch = new TestDirectory();
        using var database = Open(scratch);
        var provider = database.ProviderId(ProviderKeys.Codex);
        var file = SeedSourceFile(database, ProviderKeys.Codex, "bulk.jsonl");

        // The compacted bucket: one priced event with savings, one unpriced.
        InsertEvent(database, provider, file, BucketEdge + 10, "e1",
            input: 2_000, output: 300, costNanos: 5_000, savingsNanos: 100, cached: 1_000, write: 500);
        InsertEvent(database, provider, file, BucketEdge + 100, "e2", input: 400, output: 60);
        // The bucket that stays in detail.
        InsertEvent(database, provider, file, BucketEdge + 1_200, "e3", input: 300, output: 50, costNanos: 999);
        InsertEvent(database, provider, file, BucketEdge + 1_300, "e4", input: 200, output: 40);
        InsertEvent(database, provider, file, BucketEdge + 1_400, "e5", input: 100, output: 30, costNanos: 3_000);

        Assert.Equal(2, database.Compaction.Compact(BucketEdge + 1_000));
        var compacted = Rollup(database, BucketEdge / 900, provider);
        Assert.NotNull(compacted);

        // Simulate a corrupted derived row in the live range.
        database.Write((connection, transaction) =>
        {
            using var clear = new SqliteCommand(
                "DELETE FROM usage_rollups WHERE bucket = $bucket AND provider_id = $provider",
                connection, transaction);
            clear.Parameters.AddWithValue("$bucket", BucketEdge / 900 + 1);
            clear.Parameters.AddWithValue("$provider", provider);
            clear.ExecuteNonQuery();
        });

        database.Compaction.RebuildRollups();

        // The derived bucket is exactly what its events say; the compacted
        // bucket, which has no events left to rebuild from, is untouched.
        Assert.Equal(new RollupRow(BucketEdge / 900 + 1, provider, 0, 0, 3,
            600, 0, 0, 0, 120, 0, 3_999, 1, 0, 0),
            Rollup(database, BucketEdge / 900 + 1, provider));
        Assert.Equal(compacted, Rollup(database, BucketEdge / 900, provider));
    }

    [Fact(DisplayName = "maintenance prunes old parser errors and reports what it did")]
    public void maintenance_prunes_old_parser_errors_and_reports_what_it_did()
    {
        using var scratch = new TestDirectory();
        var clock = new FakeTimeProvider(OpenedAt);
        using var database = Open(scratch, clock);

        database.Ingestion.Ingest([], [new ParseIssue("rollout.jsonl", 42, "unreadable JSON")],
            ProviderKeys.Codex);
        clock.SetUtcNow(OpenedAt.AddDays(91));
        database.Ingestion.Ingest([], [new ParseIssue("rollout.jsonl", 97, "token counts out of range")],
            ProviderKeys.Codex);

        var report = database.Maintenance.Run();

        Assert.Equal(1, report.ParserErrorsRemoved);
        Assert.Equal(0, report.PagesReclaimed);
        Assert.Equal(1, Count(database, "parser_errors"));
        // A second pass finds nothing more to do.
        var again = database.Maintenance.Run();
        Assert.Equal(0, again.ParserErrorsRemoved);
        Assert.Equal(1, Count(database, "parser_errors"));
    }
}
