//
//  Compactor.cs
//  Burnline (Windows port)
//
//  Copyright (C) 2026 Challapalli Harshavardhan Reddy
//  Licensed under the GNU Affero General Public License v3. See LICENSE and NOTICE.
//

using BurnlineStore.Database;
using Microsoft.Data.Sqlite;

namespace BurnlineStore.Compaction;

/// <summary>
/// Compacting history older than the user's detail window into the rollups it
/// already has. Lifetime tokens, cost and charts are unchanged; what goes is
/// per-event detail, such as a session's individual replies.
/// </summary>
public sealed class Compactor
{
    /// <summary>Rows deleted per transaction, so a large deletion never holds
    /// the writer for long.</summary>
    public const int DeletionBatch = 10_000;

    /// <summary>The share of stored events a compaction must remove before the
    /// file is rewritten. Deleting events leaves the dedup index's pages part
    /// empty (its keys are random), space incremental vacuum cannot return;
    /// only a VACUUM repacks it. Past this share the file left is small
    /// enough to rewrite in seconds, and the space recovered is worth it.
    /// Daily passes remove a day's worth and never reach it.</summary>
    public const double VacuumShare = 0.25;

    /// <summary>Free pages returned to the disk per transaction. At 4 KB pages
    /// this is 8 MB, a few milliseconds of the writer's time.</summary>
    public const int ReclaimPagesPerStep = 2_048;

    private readonly BurnlineDatabase database;

    public Compactor(BurnlineDatabase database) => this.database = database;

    /// <summary>Events before this instant have been compacted away.</summary>
    public long CompactedBefore() =>
        database.Read(connection =>
        {
            using var select = new SqliteCommand("SELECT compacted_before FROM compaction", connection);
            return Convert.ToInt64(select.ExecuteScalar() ?? 0L);
        });

    /// <summary>
    /// Compacts every event before <paramref name="cutoffSeconds"/>, rounded
    /// down to a whole bucket so no bucket is part compacted. The boundary
    /// moves first and only forward, so ingestion stops accepting older
    /// events before any is deleted; a crash midway leaves events whose
    /// rollups are already safe, and the next pass finishes them. Freed
    /// space returns to the disk, and a compaction that removes a large
    /// share is followed by a VACUUM.
    ///
    /// The boundary moves only as far as the end of the bucket holding the
    /// newest stored event before the cutoff: it marks history that is in
    /// the rollups, never time nothing was imported for.
    /// </summary>
    public int Compact(long cutoffSeconds)
    {
        var requested = cutoffSeconds
            - ((cutoffSeconds % BurnlineDatabase.BucketSeconds) + BurnlineDatabase.BucketSeconds)
            % BurnlineDatabase.BucketSeconds;

        database.Write((connection, transaction) =>
        {
            using var move = new SqliteCommand(
                """
                UPDATE compaction SET compacted_before = max(compacted_before, coalesce(
                  (SELECT min($requested, (max(timestamp) / $seconds + 1) * $seconds)
                   FROM usage_events WHERE timestamp < $requested),
                  0))
                """,
                connection, transaction);
            move.Parameters.AddWithValue("$requested", requested);
            move.Parameters.AddWithValue("$seconds", BurnlineDatabase.BucketSeconds);
            move.ExecuteNonQuery();
        });

        var current = CompactedBefore();
        var stored = CountEvents();
        var removed = 0;
        while (true)
        {
            var batch = database.Write((connection, transaction) =>
            {
                using var delete = new SqliteCommand(
                    """
                    DELETE FROM usage_events WHERE id IN (
                      SELECT id FROM usage_events WHERE timestamp < $before LIMIT $batch)
                    """,
                    connection, transaction);
                delete.Parameters.AddWithValue("$before", current);
                delete.Parameters.AddWithValue("$batch", DeletionBatch);
                return delete.ExecuteNonQuery();
            });
            removed += batch;
            if (batch < DeletionBatch)
                break;
        }

        if (removed > 0)
            ReclaimSpace();
        if (ShouldVacuum(stored, removed))
            Vacuum();
        return removed;
    }

    /// <summary>Whether a compaction that removed <paramref name="removed"/>
    /// of <paramref name="stored"/> events is worth a full file rewrite.
    /// Exactly the share and above asks for one; below it never does.</summary>
    public static bool ShouldVacuum(long stored, long removed) =>
        stored > 0 && (double)removed >= VacuumShare * stored;

    /// <summary>Rewrites the file packed tight. Holds the writer for the
    /// rewrite, which is why only a large compaction asks for it.</summary>
    public void Vacuum()
    {
        using var vacuum = new SqliteCommand("VACUUM", database.Connection);
        vacuum.ExecuteNonQuery();
    }

    /// <summary>Returns the file's free pages to the disk a step at a time.
    /// Free pages appear when rows are deleted; without this the file never
    /// shrinks.</summary>
    public int ReclaimSpace()
    {
        var reclaimed = 0;
        while (true)
        {
            var step = database.Write((connection, transaction) =>
            {
                var free = FreelistCount(connection, transaction);
                if (free == 0)
                    return 0;
                using var vacuum = new SqliteCommand(
                    $"PRAGMA incremental_vacuum({ReclaimPagesPerStep})", connection, transaction);
                vacuum.ExecuteNonQuery();
                return free - FreelistCount(connection, transaction);
            });
            if (step <= 0)
                return reclaimed;
            reclaimed += step;
        }
    }

    /// <summary>
    /// Rebuilds the rollups of time not yet compacted from its events. They
    /// are derived, so this loses nothing; compacted buckets have no events
    /// left and are kept as they are.
    /// </summary>
    public void RebuildRollups()
    {
        database.Write((connection, transaction) =>
        {
            using var clear = new SqliteCommand(
                """
                DELETE FROM usage_rollups WHERE bucket * $seconds >= (SELECT compacted_before FROM compaction)
                """,
                connection, transaction);
            clear.Parameters.AddWithValue("$seconds", BurnlineDatabase.BucketSeconds);
            clear.ExecuteNonQuery();

            using var rebuild = new SqliteCommand(
                """
                INSERT INTO usage_rollups (bucket, provider_id, model_id, project_id, events, input_tokens,
                  cached_input_tokens, cache_write_tokens, cache_write_1h_tokens, output_tokens, reasoning_tokens,
                  cost_nanos, unpriced_events, cache_savings_nanos, cache_savings_tokens)
                SELECT timestamp / $seconds, provider_id, coalesce(model_id, 0), coalesce(project_id, 0),
                  count(*), sum(input_tokens), sum(cached_input_tokens), sum(cache_write_tokens),
                  sum(cache_write_1h_tokens), sum(output_tokens), sum(reasoning_tokens),
                  coalesce(sum(cost_nanos), 0), sum(cost_nanos IS NULL), coalesce(sum(cache_savings_nanos), 0),
                  coalesce(sum(CASE WHEN cache_savings_nanos IS NULL THEN 0
                                    ELSE cached_input_tokens + cache_write_tokens END), 0)
                FROM usage_events WHERE timestamp >= (SELECT compacted_before FROM compaction)
                GROUP BY 1, 2, 3, 4
                """,
                connection, transaction);
            rebuild.Parameters.AddWithValue("$seconds", BurnlineDatabase.BucketSeconds);
            rebuild.ExecuteNonQuery();
        });
    }

    private static int FreelistCount(SqliteConnection connection, SqliteTransaction transaction)
    {
        using var count = new SqliteCommand("PRAGMA freelist_count", connection, transaction);
        return Convert.ToInt32(count.ExecuteScalar() ?? 0);
    }

    private long CountEvents() =>
        database.Read(connection =>
        {
            using var count = new SqliteCommand("SELECT count(*) FROM usage_events", connection);
            return Convert.ToInt64(count.ExecuteScalar() ?? 0L);
        });
}
