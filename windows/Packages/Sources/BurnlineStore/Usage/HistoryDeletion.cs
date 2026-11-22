//
//  HistoryDeletion.cs
//  Burnline (Windows port)
//
//  Copyright (C) 2026 Challapalli Harshavardhan Reddy
//  Licensed under the GNU Affero General Public License v3. See LICENSE and NOTICE.
//

using BurnlineStore.Compaction;
using BurnlineStore.Database;
using Microsoft.Data.Sqlite;

namespace BurnlineStore.Usage;

/// <summary>
/// Deletes history before a cutoff: the events of the detail window, and the
/// rollups of compacted time wholly before it. The Mac keeps this on its
/// usage repository; here it is one extension on the live database, because
/// that is where the writer and the batches live.
/// </summary>
public static class HistoryDeletion
{
    /// <summary>
    /// Deletes all history before <paramref name="cutoffSeconds"/>: events, a
    /// batch per transaction so a large deletion never holds the writer for
    /// long, and the rollups of compacted time wholly before it. The space is
    /// returned to the disk by the maintenance pass. Sessions, projects and
    /// source files stay: they are small, and other events may still point at
    /// them.
    /// </summary>
    public static long DeleteEventsBefore(this BurnlineDatabase database, long cutoffSeconds)
    {
        // Compacted history has no events left to delete, only rollups.
        database.Write((connection, transaction) =>
        {
            using var rollups = new SqliteCommand(
                """
                DELETE FROM usage_rollups
                WHERE (bucket + 1) * $bucket <= $cutoff
                  AND bucket * $bucket < (SELECT compacted_before FROM compaction)
                """,
                connection, transaction);
            rollups.Parameters.AddWithValue("$bucket", BurnlineDatabase.BucketSeconds);
            rollups.Parameters.AddWithValue("$cutoff", cutoffSeconds);
            rollups.ExecuteNonQuery();
            return 0;
        });

        long deleted = 0;
        while (true)
        {
            var batch = database.Write((connection, transaction) =>
            {
                using var events = new SqliteCommand(
                    """
                    DELETE FROM usage_events WHERE id IN (
                      SELECT id FROM usage_events WHERE timestamp < $cutoff LIMIT $batch)
                    """,
                    connection, transaction);
                events.Parameters.AddWithValue("$cutoff", cutoffSeconds);
                events.Parameters.AddWithValue("$batch", Compactor.DeletionBatch);
                return (long)events.ExecuteNonQuery();
            });
            deleted += batch;
            if (batch < Compactor.DeletionBatch)
                return deleted;
        }
    }
}
