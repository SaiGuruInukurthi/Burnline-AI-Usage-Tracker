//
//  StoreMaintenanceTests.cs
//  Burnline (Windows port)
//
//  Copyright (C) 2026 Challapalli Harshavardhan Reddy
//  Licensed under the GNU Affero General Public License v3. See LICENSE and NOTICE.
//

using BurnlineCore.Models;
using BurnlineServices.Ingestion;
using BurnlineStore.Compaction;
using BurnlineStore.Database;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Time.Testing;
using Xunit;

namespace BurnlineServicesTests.Ingestion;

public sealed class StoreMaintenanceTests : IDisposable
{
    private static readonly DateTimeOffset Now = new(2026, 11, 21, 12, 0, 0, TimeSpan.Zero);

    private readonly TestDirectory scratch = new();

    private static BurnlineDatabase Open(TestDirectory scratch, FakeTimeProvider? clock = null) =>
        BurnlineDatabase.Open(Path.Combine(scratch.Root, "burnline.sqlite"), clock ?? new FakeTimeProvider(Now));

    private static long Count(BurnlineDatabase database, string sql) =>
        Convert.ToInt64(database.Read(connection => new SqliteCommand(sql, connection).ExecuteScalar()));

    private static long SeedSourceFile(BurnlineDatabase database, string path) =>
        database.Write((connection, transaction) =>
        {
            using var file = new SqliteCommand(
                "INSERT INTO source_files (provider_id, source_type, path) VALUES (1, 'test', $path)",
                connection, transaction);
            file.Parameters.AddWithValue("$path", path);
            file.ExecuteNonQuery();
            using var last = new SqliteCommand("SELECT last_insert_rowid()", connection, transaction);
            return Convert.ToInt64(last.ExecuteScalar());
        });

    private static void InsertEvent(BurnlineDatabase database, long fileId, long timestamp, string eventId)
    {
        database.Write((connection, transaction) =>
        {
            using var insert = new SqliteCommand(
                """
                INSERT INTO usage_events (provider_id, timestamp, input_tokens, output_tokens,
                  source_file_id, source_event_id, created_at)
                VALUES (1, $timestamp, 1_000, 200, $file, $id, $now)
                """,
                connection, transaction);
            insert.Parameters.AddWithValue("$timestamp", timestamp);
            insert.Parameters.AddWithValue("$file", fileId);
            insert.Parameters.AddWithValue("$id", eventId);
            insert.Parameters.AddWithValue("$now", Now.ToUnixTimeSeconds());
            insert.ExecuteNonQuery();
        });
    }

    private static void InsertParserError(BurnlineDatabase database, long occurredAt)
    {
        database.Write((connection, transaction) =>
        {
            using var insert = new SqliteCommand(
                """
                INSERT INTO parser_errors (provider_id, line_number, reason, occurred_at)
                VALUES (1, 7, 'made up for the test', $at)
                """,
                connection, transaction);
            insert.Parameters.AddWithValue("$at", occurredAt);
            insert.ExecuteNonQuery();
        });
    }

    private static long CompactedBefore(BurnlineDatabase database) =>
        Count(database, "SELECT compacted_before FROM compaction");

    [Fact(DisplayName = "A pass with both windows at forever prunes only old parser errors")]
    public void APassWithBothWindowsAtForeverPrunesOnlyOldParserErrors()
    {
        using var database = Open(scratch);
        var file = SeedSourceFile(database, @"C:\a.jsonl");
        InsertEvent(database, file, Now.ToUnixTimeSeconds() - 1_000 * 86_400, "ancient");
        InsertParserError(database, Now.ToUnixTimeSeconds() - 91 * 86_400);
        InsertParserError(database, Now.ToUnixTimeSeconds() - 86_400);
        var maintenance = new StoreMaintenance(database, DetailRetention.Forever, HistoryRetention.Forever,
                                               new FakeTimeProvider(Now));

        maintenance.Pass();

        Assert.Equal(1, Count(database, "SELECT COUNT(*) FROM usage_events"));
        Assert.Equal(1, Count(database, "SELECT COUNT(*) FROM parser_errors"));
        Assert.Equal(0, CompactedBefore(database));
    }

    [Fact(DisplayName = "A pass with a detail window compacts what fell outside it")]
    public void APassWithADetailWindowCompactsWhatFellOutsideIt()
    {
        using var database = Open(scratch);
        var file = SeedSourceFile(database, @"C:\a.jsonl");
        // now minus 100 days sits in the bucket ending 1_786_623_300.
        var old = Now.ToUnixTimeSeconds() - 100 * 86_400;
        InsertEvent(database, file, old, "old");
        InsertEvent(database, file, Now.ToUnixTimeSeconds() - 86_400, "new");
        var maintenance = new StoreMaintenance(database, DetailRetention.NinetyDays, HistoryRetention.Forever,
                                               new FakeTimeProvider(Now));

        maintenance.Pass();

        Assert.Equal(1, Count(database, "SELECT COUNT(*) FROM usage_events"));
        Assert.Equal(0, Count(database, "SELECT COUNT(*) FROM usage_events WHERE source_event_id = 'old'"));
        // The compacted event's rollup carries the figure; the live event's
        // bucket is its own row, so the assert names the bucket.
        Assert.Equal(1, Count(database, "SELECT events FROM usage_rollups WHERE bucket = 1_985_136"));
        Assert.Equal(1_786_623_300, CompactedBefore(database));
        Assert.Equal(0, CompactedBefore(database) % 900);
    }

    [Fact(DisplayName = "Shrinking the detail window compacts at once; growing it does not")]
    public void ShrinkingTheDetailWindowCompactsAtOnceGrowingItDoesNot()
    {
        using var database = Open(scratch);
        var file = SeedSourceFile(database, @"C:\a.jsonl");
        var old = Now.ToUnixTimeSeconds() - 100 * 86_400;
        InsertEvent(database, file, old, "old");
        var maintenance = new StoreMaintenance(database, DetailRetention.Forever, HistoryRetention.Forever,
                                               new FakeTimeProvider(Now));
        Assert.Equal(0, CompactedBefore(database));

        maintenance.ChangeTo(DetailRetention.NinetyDays);

        Assert.Equal(1_786_623_300, CompactedBefore(database));
        Assert.Equal(0, Count(database, "SELECT COUNT(*) FROM usage_events"));

        var boundary = CompactedBefore(database);
        // Growing to a longer, still-finite window must not compact either:
        // only a shrink compacts at once.
        maintenance.ChangeTo(DetailRetention.Year);
        Assert.Equal(boundary, CompactedBefore(database));
        maintenance.ChangeTo(DetailRetention.Forever);
        Assert.Equal(boundary, CompactedBefore(database));
    }

    [Fact(DisplayName = "Shrinking the history span deletes what falls outside it at once")]
    public void ShrinkingTheHistorySpanDeletesWhatFallsOutsideItAtOnce()
    {
        using var database = Open(scratch);
        var file = SeedSourceFile(database, @"C:\a.jsonl");
        InsertEvent(database, file, Now.ToUnixTimeSeconds() - 400 * 86_400, "old");
        InsertEvent(database, file, Now.ToUnixTimeSeconds() - 86_400, "new");
        var maintenance = new StoreMaintenance(database, DetailRetention.Forever, HistoryRetention.Forever,
                                               new FakeTimeProvider(Now));

        maintenance.ChangeHistory(HistoryRetention.OneYear);

        Assert.Equal(1, Count(database, "SELECT COUNT(*) FROM usage_events"));
        Assert.Equal(0, Count(database, "SELECT COUNT(*) FROM usage_events WHERE source_event_id = 'old'"));
        // The rows other events may point at stay.
        Assert.Equal(1, Count(database, "SELECT COUNT(*) FROM source_files"));
    }

    [Fact(DisplayName = "The daily loop passes once per sleep, and stops on cancellation")]
    public async Task TheDailyLoopPassesOncePerSleepAndStopsOnCancellation()
    {
        using var database = Open(scratch);
        InsertParserError(database, Now.ToUnixTimeSeconds() - 91 * 86_400);
        var maintenance = new StoreMaintenance(database, DetailRetention.Forever, HistoryRetention.Forever,
                                               new FakeTimeProvider(Now));
        using var cancellation = new CancellationTokenSource();
        var steps = 0;

        // The sleeper answers the loop's own token, not the host's:
        // cancelling that token is what this test exercises.
#pragma warning disable xUnit1051
        var running = Task.Run(() => maintenance.RunAsync(cancellation.Token,
            (_, token) => { steps++; cancellation.Cancel(); return Task.Delay(Timeout.Infinite, token); }));
#pragma warning restore xUnit1051
        await running;

        Assert.Equal(1, steps);
        Assert.Equal(0, Count(database, "SELECT COUNT(*) FROM parser_errors"));
    }

    [Fact(DisplayName = "The quit hook is quick and never throws")]
    public void TheQuitHookIsQuickAndNeverThrows()
    {
        using var database = Open(scratch);
        var maintenance = new StoreMaintenance(database, DetailRetention.Forever, HistoryRetention.Forever,
                                               new FakeTimeProvider(Now));

        maintenance.AtQuit();

        // Both seeded providers: the count proves the store is alive, not a
        // claim about how many providers exist.
        Assert.Equal(2, Count(database, "SELECT COUNT(*) FROM providers"));
    }

    public void Dispose() => scratch.Dispose();
}
