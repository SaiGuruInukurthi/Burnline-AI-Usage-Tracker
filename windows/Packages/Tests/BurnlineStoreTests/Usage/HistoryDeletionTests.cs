//
//  HistoryDeletionTests.cs
//  Burnline (Windows port)
//
//  Copyright (C) 2026 Challapalli Harshavardhan Reddy
//  Licensed under the GNU Affero General Public License v3. See LICENSE and NOTICE.
//

using BurnlineStore.Compaction;
using BurnlineStore.Database;
using BurnlineStore.Usage;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Time.Testing;
using Xunit;

namespace BurnlineStoreTests.Usage;

public sealed class HistoryDeletionTests : IDisposable
{
    /// <summary>A bucket edge, so the timestamps below sit at whole offsets
    /// into buckets. 1_700_000_100 = 1_888_889 × 900.</summary>
    private const long BucketEdge = 1_700_000_100L;

    private readonly TestDirectory scratch = new();

    private static BurnlineDatabase Open(TestDirectory scratch) =>
        BurnlineDatabase.Open(Path.Combine(scratch.Root, "burnline.sqlite"),
                             new FakeTimeProvider(new DateTimeOffset(2026, 11, 21, 12, 0, 0, TimeSpan.Zero)));

    private static long SeedSourceFile(BurnlineDatabase database, string path)
    {
        return database.Write((connection, transaction) =>
        {
            using var file = new SqliteCommand(
                "INSERT OR IGNORE INTO source_files (provider_id, source_type, path) VALUES (1, 'test', $path)",
                connection, transaction);
            file.Parameters.AddWithValue("$path", path);
            file.ExecuteNonQuery();
            using var find = new SqliteCommand(
                "SELECT id FROM source_files WHERE provider_id = 1 AND path = $path", connection, transaction);
            find.Parameters.AddWithValue("$path", path);
            return Convert.ToInt64(find.ExecuteScalar());
        });
    }

    private static void InsertEvent(BurnlineDatabase database, long fileId, long timestamp, string eventId)
    {
        database.Write((connection, transaction) =>
        {
            using var insert = new SqliteCommand(
                """
                INSERT INTO usage_events (provider_id, timestamp, input_tokens, cached_input_tokens,
                  cache_write_tokens, output_tokens, source_file_id, source_event_id, created_at)
                VALUES (1, $timestamp, 1_000, 0, 0, 200, $file, $id, $now)
                """,
                connection, transaction);
            insert.Parameters.AddWithValue("$timestamp", timestamp);
            insert.Parameters.AddWithValue("$file", fileId);
            insert.Parameters.AddWithValue("$id", eventId);
            insert.Parameters.AddWithValue("$now", 1_795_262_400L);
            insert.ExecuteNonQuery();
        });
    }

    private static long Count(BurnlineDatabase database, string sql) =>
        Convert.ToInt64(database.Read(connection => new SqliteCommand(sql, connection).ExecuteScalar()));

    [Fact(DisplayName = "Deletion removes the rollups of compacted time wholly before the cutoff")]
    public void DeletionRemovesTheRollupsOfCompactedTimeWhollyBeforeTheCutoff()
    {
        using var database = Open(scratch);
        var file = SeedSourceFile(database, @"C:\a.jsonl");
        InsertEvent(database, file, BucketEdge + 10, "e1");
        InsertEvent(database, file, BucketEdge + 20, "e2");
        // The bucket ending B+900 holds both events; compacting to B+900
        // leaves the rollup row and deletes the events.
        new Compactor(database).Compact(BucketEdge + 900);
        InsertEvent(database, file, BucketEdge + 1_000, "live");
        Assert.Equal(1, Count(database, "SELECT COUNT(*) FROM usage_events"));
        Assert.Equal(2, Count(database, "SELECT COUNT(*) FROM usage_rollups"));

        // The cutoff at B+1_800 is the end of the compacted bucket's day:
        // the compacted rollup is wholly before it and goes; the live bucket's
        // rollup is not compacted time and stays.
        var deleted = database.DeleteEventsBefore(BucketEdge + 1_800);

        Assert.Equal(1, deleted);
        Assert.Equal(0, Count(database, "SELECT COUNT(*) FROM usage_events"));
        Assert.Equal(0, Count(database,
            "SELECT COUNT(*) FROM usage_rollups WHERE bucket = 1_888_889"));
    }

    [Fact(DisplayName = "Deletion batches so a large history never holds the writer for long")]
    public void DeletionBatchesSoALargeHistoryNeverHoldsTheWriter()
    {
        using var database = Open(scratch);
        var file = SeedSourceFile(database, @"C:\bulk.jsonl");
        for (var index = 0; index < 10_100; index++)
            InsertEvent(database, file, BucketEdge + (long)(index % 800), $"e{index}");
        Assert.Equal(10_100, Count(database, "SELECT COUNT(*) FROM usage_events"));

        var deleted = database.DeleteEventsBefore(BucketEdge + 10_000);

        Assert.Equal(10_100, deleted);
        Assert.Equal(0, Count(database, "SELECT COUNT(*) FROM usage_events"));
    }

    [Fact(DisplayName = "Deletion keeps sessions, projects and source files, which other events point at")]
    public void DeletionKeepsSessionsProjectsAndSourceFiles()
    {
        using var database = Open(scratch);
        var file = SeedSourceFile(database, @"C:\a.jsonl");
        database.Write((connection, transaction) =>
        {
            using var project = new SqliteCommand(
                """
                INSERT INTO projects (identity_kind, identity_key, display_name,
                  first_seen_at, last_seen_at) VALUES ('path', 'p', 'P', 1, 2)
                """,
                connection, transaction);
            project.ExecuteNonQuery();
            using var session = new SqliteCommand(
                """
                INSERT INTO sessions (provider_id, source_session_id, project_id, started_at, ended_at)
                VALUES (1, 's', 1, 1, 2)
                """,
                connection, transaction);
            session.ExecuteNonQuery();
            return 0;
        });
        InsertEvent(database, file, BucketEdge + 10, "e1");

        database.DeleteEventsBefore(BucketEdge + 900);

        Assert.Equal(0, Count(database, "SELECT COUNT(*) FROM usage_events"));
        Assert.Equal(1, Count(database, "SELECT COUNT(*) FROM source_files"));
        Assert.Equal(1, Count(database, "SELECT COUNT(*) FROM projects"));
        Assert.Equal(1, Count(database, "SELECT COUNT(*) FROM sessions"));
    }

    public void Dispose() => scratch.Dispose();
}
