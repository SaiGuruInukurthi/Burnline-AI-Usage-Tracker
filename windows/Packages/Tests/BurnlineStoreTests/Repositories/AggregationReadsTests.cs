//
//  AggregationReadsTests.cs
//  Burnline (Windows port)
//
//  Copyright (C) 2026 Challapalli Harshavardhan Reddy
//  Licensed under the GNU Affero General Public License v3. See LICENSE and NOTICE.
//

using BurnlineCore.Providers;
using BurnlineStore.Database;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Time.Testing;
using Xunit;

namespace BurnlineStoreTests.Repositories;

public sealed class AggregationReadsTests
{
    /// <summary>A bucket edge, so every timestamp below is a whole offset into
    /// a quarter. 1_700_000_100 = 1_888_889 × 900.</summary>
    private const long BucketEdge = 1_700_000_100L;

    private static readonly DateTimeOffset OpenedAt = new(2026, 11, 22, 12, 0, 0, TimeSpan.Zero);

    private static BurnlineDatabase Open(TestDirectory scratch) =>
        BurnlineDatabase.Open(Path.Combine(scratch.Root, "burnline.sqlite"), new FakeTimeProvider(OpenedAt));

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

    private static void InsertEvent(BurnlineDatabase database, long providerId, long fileId, long timestamp,
        string eventId, long input = 1_000, long output = 200, long? costNanos = null,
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
            insert.Parameters.AddWithValue("$savings", DBNull.Value);
            insert.Parameters.AddWithValue("$file", fileId);
            insert.Parameters.AddWithValue("$id", eventId);
            insert.Parameters.AddWithValue("$now", OpenedAt.ToUnixTimeSeconds());
            insert.ExecuteNonQuery();
        });
    }

    private static void SetCompactedBefore(BurnlineDatabase database, long boundary)
    {
        database.Write((connection, transaction) =>
        {
            using var update = new SqliteCommand(
                "UPDATE compaction SET compacted_before = $boundary", connection, transaction);
            update.Parameters.AddWithValue("$boundary", boundary);
            update.ExecuteNonQuery();
        });
    }

    [Fact]
    public void a_window_inside_one_quarter_reads_its_events_exactly()
    {
        using var scratch = new TestDirectory();
        using var database = Open(scratch);
        var file = SeedSourceFile(database, ProviderKeys.Codex, "a.jsonl");
        var provider = database.ProviderId(ProviderKeys.Codex);
        InsertEvent(database, provider, file, BucketEdge + 10, "e1", input: 1_000, output: 200,
            costNanos: 1_000_000_000, cached: 100);
        InsertEvent(database, provider, file, BucketEdge + 20, "e2", input: 1_000, output: 200);

        var totals = database.Aggregation.TotalsIn(BucketEdge, BucketEdge + 30);

        Assert.Equal(2L, totals.Events);
        Assert.Equal(2_000L, totals.InputTokens);
        Assert.Equal(100L, totals.CachedInputTokens);
        Assert.Equal(400L, totals.OutputTokens);
        // One event priced, one unpriced: the cost is the priced one only.
        Assert.Equal(1_000_000_000L, totals.Cost.Value);
        Assert.Equal(2_500L, totals.ProcessedTokens);
    }

    [Fact]
    public void a_window_spanning_quarters_reads_whole_ones_from_the_rollups_and_its_edges_from_the_events()
    {
        using var scratch = new TestDirectory();
        using var database = Open(scratch);
        var file = SeedSourceFile(database, ProviderKeys.Codex, "a.jsonl");
        var provider = database.ProviderId(ProviderKeys.Codex);
        InsertEvent(database, provider, file, BucketEdge + 10, "e1");
        InsertEvent(database, provider, file, BucketEdge + 950, "e2");
        InsertEvent(database, provider, file, BucketEdge + 1_850, "e3");

        // [BucketEdge, BucketEdge + 1900): two whole quarters through the
        // rollups, the last partial one from the events.
        var totals = database.Aggregation.TotalsIn(BucketEdge, BucketEdge + 1_900);
        Assert.Equal(3L, totals.Events);
        Assert.Equal(3_000L, totals.InputTokens);
        Assert.Equal(600L, totals.OutputTokens);
    }

    [Fact]
    public void an_edge_inside_compacted_history_is_left_out_rather_than_overcounted()
    {
        using var scratch = new TestDirectory();
        using var database = Open(scratch);
        var file = SeedSourceFile(database, ProviderKeys.Codex, "a.jsonl");
        var provider = database.ProviderId(ProviderKeys.Codex);
        InsertEvent(database, provider, file, BucketEdge + 10, "e1");
        InsertEvent(database, provider, file, BucketEdge + 950, "e2");
        InsertEvent(database, provider, file, BucketEdge + 1_850, "e3");
        SetCompactedBefore(database, BucketEdge + 1_800);

        // The quarter from BucketEdge + 900 falls inside compacted history:
        // its events are gone in a really compacted store, and the read
        // honours the boundary rather than counting what may remain.
        var compactedEdge = database.Aggregation.TotalsIn(BucketEdge + 900, BucketEdge + 1_000);
        Assert.Equal(0L, compactedEdge.Events);

        // The whole-quarter part above the boundary still counts, through
        // the rollups, which compaction leaves in place.
        var whole = database.Aggregation.TotalsIn(BucketEdge, BucketEdge + 1_800);
        Assert.Equal(2L, whole.Events);

        // And the quarter after the boundary reads its events.
        var live = database.Aggregation.TotalsIn(BucketEdge + 1_800, BucketEdge + 1_900);
        Assert.Equal(1L, live.Events);
    }

    [Fact]
    public void the_earliest_tracked_instant_is_the_first_rollup_bucket()
    {
        using var scratch = new TestDirectory();
        using var database = Open(scratch);
        Assert.Null(database.Aggregation.Earliest());

        // The insert trigger writes the event's rollup row at once, so the
        // earliest instant is the first bucket's start, before any event
        // of the quarter is even read.
        var file = SeedSourceFile(database, ProviderKeys.Codex, "a.jsonl");
        var provider = database.ProviderId(ProviderKeys.Codex);
        InsertEvent(database, provider, file, BucketEdge + 10, "e1");
        Assert.Equal(BucketEdge, database.Aggregation.Earliest());

        // Compaction removed the event; the rollup keeps the history.
        SetCompactedBefore(database, BucketEdge + 900);
        database.Write((connection, transaction) =>
        {
            using var delete = new SqliteCommand(
                "DELETE FROM usage_events WHERE timestamp < $boundary", connection, transaction);
            delete.Parameters.AddWithValue("$boundary", BucketEdge + 900);
            delete.ExecuteNonQuery();
        });
        Assert.Equal(BucketEdge, database.Aggregation.Earliest());
    }

    [Fact]
    public void an_empty_or_inverted_window_reads_zero()
    {
        using var scratch = new TestDirectory();
        using var database = Open(scratch);
        var empty = database.Aggregation.TotalsIn(0, 86_400);
        Assert.Equal(0L, empty.Events);
        Assert.Equal(0L, empty.ProcessedTokens);

        var inverted = database.Aggregation.TotalsIn(86_400, 0);
        Assert.Equal(0L, inverted.Events);
    }
}
