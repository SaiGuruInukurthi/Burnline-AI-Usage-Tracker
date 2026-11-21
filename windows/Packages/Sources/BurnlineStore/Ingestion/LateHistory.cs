//
//  LateHistory.cs
//  Burnline (Windows port)
//
//  Copyright (C) 2026 Challapalli Harshavardhan Reddy
//  Licensed under the GNU Affero General Public License v3. See LICENSE and NOTICE.
//

using BurnlineStore.Database;
using Microsoft.Data.Sqlite;

namespace BurnlineStore.Ingestion;

/// <summary>
/// Which of a provider's old events may still be inserted: every one from the
/// compaction boundary on, and before it, one whose 15-minute bucket holds
/// none of the provider's compacted history. In such a bucket the rollups
/// count exactly the provider's stored events, so a new event cannot be one
/// already counted; a bucket holding compacted history cannot tell, and
/// refuses. History read for the first time after the rest was compacted,
/// from a provider tracked later or a file found later, therefore still
/// counts, and the next pass compacts it.
///
/// A judgement holds for one transaction: inserting into a bucket without
/// compacted history keeps it without.
/// </summary>
internal sealed class LateHistory
{
    private readonly SqliteConnection connection;
    private readonly SqliteTransaction transaction;
    private readonly long boundary;
    private readonly Dictionary<long, Dictionary<long, bool>> judged = new();

    public LateHistory(SqliteConnection connection, SqliteTransaction transaction)
    {
        this.connection = connection;
        this.transaction = transaction;
        using var select = new SqliteCommand("SELECT compacted_before FROM compaction", connection, transaction);
        boundary = Convert.ToInt64(select.ExecuteScalar() ?? 0L);
    }

    public bool Accepts(long timestampSeconds, long providerId)
    {
        if (timestampSeconds >= boundary)
            return true;
        var bucket = timestampSeconds / BurnlineDatabase.BucketSeconds;
        if (judged.TryGetValue(providerId, out var byBucket) && byBucket.TryGetValue(bucket, out var known))
            return known;

        using var open = new SqliteCommand(
            """
            SELECT coalesce((SELECT sum(events) FROM usage_rollups WHERE bucket = $bucket AND provider_id = $provider), 0)
                 = (SELECT count(*) FROM usage_events
                    WHERE timestamp >= $bucket * $seconds AND timestamp < ($bucket + 1) * $seconds
                      AND provider_id = $provider)
            """,
            connection, transaction);
        open.Parameters.AddWithValue("$bucket", bucket);
        open.Parameters.AddWithValue("$provider", providerId);
        open.Parameters.AddWithValue("$seconds", BurnlineDatabase.BucketSeconds);
        var accepts = Convert.ToInt64(open.ExecuteScalar()) != 0;

        judged.TryAdd(providerId, new Dictionary<long, bool>());
        judged[providerId][bucket] = accepts;
        return accepts;
    }
}
