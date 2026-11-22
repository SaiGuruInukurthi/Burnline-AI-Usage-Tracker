//
//  RepairTests.cs
//  Burnline (Windows port)
//
//  Copyright (C) 2026 Challapalli Harshavardhan Reddy
//  Licensed under the GNU Affero General Public License v3. See LICENSE and NOTICE.
//

using BurnlineCore.Models;
using BurnlineCore.Providers;
using BurnlineCore.Usage;
using BurnlineStore.Compaction;
using BurnlineStore.Database;
using BurnlineStore.Ingestion;
using BurnlineStore.Manifests;
using BurnlineStore.Repositories;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Time.Testing;
using Xunit;

namespace BurnlineStoreTests.Database;

public class RepairTests : IDisposable
{
    private const long BucketEdge = 1_700_000_100;

    private readonly TestDirectory scratch = new();
    private readonly FakeTimeProvider clock = new(new DateTimeOffset(2026, 11, 23, 9, 0, 0, TimeSpan.Zero));

    public void Dispose() => scratch.Dispose();

    private BurnlineDatabase Open() =>
        BurnlineDatabase.Open(Path.Combine(scratch.Root, "burnline.sqlite"), clock);

    private static IncomingUsage Record(string id, long at, string model = "gpt-5.1-codex") =>
        new(id, $"session-{id}", null, model, at,
            new TokenCounts(input: 1_000, output: 100),
            null, "codex_jsonl", "rollout.jsonl", "1", at);

    private void Ingest(BurnlineDatabase database, params IncomingUsage[] records) =>
        database.Ingestion.Ingest(records, [], ProviderKeys.Codex);

    [Fact]
    public void AHealthyStoreChecksClean()
    {
        using var database = Open();
        Ingest(database, Record("e1", BucketEdge + 10));

        var check = database.Check();

        Assert.True(check.IsHealthy);
        Assert.Empty(check.Problems);
    }

    [Fact]
    public void QuarterHourTotalsThatDisagreeWithTheirEventsAreReported()
    {
        using var database = Open();
        Ingest(database, Record("e1", BucketEdge + 10));
        database.Write((connection, transaction) =>
        {
            using var tamper = new SqliteCommand(
                "UPDATE usage_rollups SET input_tokens = input_tokens + 1", connection, transaction);
            tamper.ExecuteNonQuery();
        });

        var check = database.Check();

        // The disagreeing row is seen from both sides of the comparison.
        Assert.Equal(
            ["2 quarter-hour totals disagree with their events"], check.Problems);
        Assert.False(check.IsHealthy);
    }

    [Fact]
    public void DailyTotalsThatDisagreeWithTheQuarterHoursAreReported()
    {
        using var database = Open();
        Ingest(database, Record("e1", BucketEdge + 10));
        database.Write((connection, transaction) =>
        {
            using var tamper = new SqliteCommand(
                "UPDATE daily_rollups SET events = events + 1", connection, transaction);
            tamper.ExecuteNonQuery();
        });

        var check = database.Check();

        Assert.Equal(
            ["2 daily totals disagree with the quarter-hour totals"], check.Problems);
    }

    [Fact]
    public void LateHistoryMissingFromTheTotalsIsReported()
    {
        using var database = Open();
        Ingest(database, Record("e1", BucketEdge + 10), Record("e2", BucketEdge + 20));
        new Compactor(database).Compact(BucketEdge + 900);
        // Late history in its own quarter hour before the boundary, imported
        // the way only a direct write can be, and then lost from the totals.
        database.Write((connection, transaction) =>
        {
            using var source = new SqliteCommand(
                "INSERT OR IGNORE INTO source_files (provider_id, source_type, path) " +
                "VALUES (2, 'test', 'rollout.jsonl')", connection, transaction);
            source.ExecuteNonQuery();
            using var file = new SqliteCommand(
                "SELECT id FROM source_files WHERE provider_id = 2 AND path = 'rollout.jsonl'",
                connection, transaction);
            var fileId = (long)file.ExecuteScalar()!;
            using var late = new SqliteCommand(
                "INSERT INTO usage_events (provider_id, source_file_id, timestamp, input_tokens," +
                " cached_input_tokens, cache_write_tokens, cache_write_1h_tokens, output_tokens," +
                " reasoning_tokens, source_event_id, created_at) " +
                "VALUES (2, $file, $timestamp, 1, 0, 0, 0, 0, 0, 'late-1', 0)",
                connection, transaction);
            late.Parameters.AddWithValue("$file", fileId);
            late.Parameters.AddWithValue("$timestamp", BucketEdge - 800);
            late.ExecuteNonQuery();
            using var lose = new SqliteCommand(
                "DELETE FROM usage_rollups WHERE bucket = $bucket", connection, transaction);
            lose.Parameters.AddWithValue("$bucket", (BucketEdge - 800) / 900);
            lose.ExecuteNonQuery();
        });

        var check = database.Check();

        Assert.Equal(
            ["1 quarter hours of late history are missing from the totals"], check.Problems);
    }

    [Fact]
    public void RemapModelsMovesOnlyLiveEventsToTheModelTheirNameNowResolvesTo()
    {
        using var database = Open();
        Ingest(database, Record("live", BucketEdge + 1_000, "gpt-5.5-2026-06"));
        // Both events start on the model the raw name created for itself.
        var unknownName = database.Read(connection => (long)new SqliteCommand(
            "SELECT id FROM models WHERE canonical_name = 'gpt-5.5-2026-06'", connection).ExecuteScalar()!);
        // A boundary to be below: a throwaway event moves compaction past the
        // morning and is deleted by it.
        Ingest(database, Record("setter", BucketEdge - 800));
        new Compactor(database).Compact(BucketEdge);
        // An event that arrived before the boundary, the way only a direct
        // write can put one there: compacted time keeps the model it was
        // recorded with.
        database.Write((connection, transaction) =>
        {
            using var source = new SqliteCommand(
                "INSERT OR IGNORE INTO source_files (provider_id, source_type, path) " +
                "VALUES (2, 'test', 'rollout.jsonl')", connection, transaction);
            source.ExecuteNonQuery();
            using var file = new SqliteCommand(
                "SELECT id FROM source_files WHERE provider_id = 2 AND path = 'rollout.jsonl'",
                connection, transaction);
            var fileId = (long)file.ExecuteScalar()!;
            using var late = new SqliteCommand(
                "INSERT INTO usage_events (provider_id, source_file_id, model_id, timestamp, input_tokens," +
                " cached_input_tokens, cache_write_tokens, cache_write_1h_tokens, output_tokens," +
                " reasoning_tokens, source_event_id, created_at) " +
                "VALUES (2, $file, $model, $timestamp, 1, 0, 0, 0, 0, 0, 'late-1', 0)",
                connection, transaction);
            late.Parameters.AddWithValue("$file", fileId);
            late.Parameters.AddWithValue("$model", unknownName);
            late.Parameters.AddWithValue("$timestamp", BucketEdge - 800);
            late.ExecuteNonQuery();
        });
        var manifestPath = Path.Combine(scratch.Root, "aliases.json");
        File.WriteAllText(manifestPath, """
            {
              "schemaVersion": 1,
              "providers": {
                "codex": {
                  "models": [
                    {
                      "canonical": "gpt-5.5", "display": "GPT-5.5", "family": "gpt",
                      "aliases": [{"raw": "gpt-5.5-2026-06"}]
                    }
                  ],
                  "nonModels": []
                }
              }
            }
            """);
        database.Models.Sync(ModelAliasManifest.Load(manifestPath));
        var canonical = database.Read(connection => (long)new SqliteCommand(
            "SELECT id FROM models WHERE canonical_name = 'gpt-5.5'", connection).ExecuteScalar()!);

        var moved = database.RemapModels();

        Assert.Equal(1L, moved);
        // The live event now reads as the known model; the one before the
        // boundary keeps the model it was recorded with.
        Assert.Equal(canonical, database.Read(connection => (long)new SqliteCommand(
            "SELECT model_id FROM usage_events WHERE source_event_id = 'live'", connection).ExecuteScalar()!));
        Assert.Equal(unknownName, database.Read(connection => (long)new SqliteCommand(
            "SELECT model_id FROM usage_events WHERE source_event_id = 'late-1'", connection).ExecuteScalar()!));
    }

    [Fact]
    public void DiagnosticCountsListEveryTable()
    {
        using var database = Open();
        Ingest(database, Record("e1", BucketEdge + 10));

        var counts = database.DiagnosticCounts();

        Assert.Equal(
        [
            "achievements", "models", "parser_errors", "pending_repricing", "pricing_versions",
            "projects", "quota_snapshots", "sessions", "source_states", "usage_events", "usage_rollups",
        ], counts.Keys.Order(StringComparer.Ordinal));
        Assert.Equal(1L, counts["usage_events"]);
        Assert.Equal(1L, counts["usage_rollups"]);
        Assert.Equal(1L, counts["models"]);
    }
}
