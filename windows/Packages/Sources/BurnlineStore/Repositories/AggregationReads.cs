//
//  AggregationReads.cs
//  Burnline (Windows port)
//
//  Copyright (C) 2026 Challapalli Harshavardhan Reddy
//  Licensed under the GNU Affero General Public License v3. See LICENSE and NOTICE.
//

using BurnlineCore.Money;
using BurnlineStore.Database;
using Microsoft.Data.Sqlite;

namespace BurnlineStore.Repositories;

/// <summary>
/// A window's headline figures, exactly as the aggregation service on the
/// Mac derives them: whole quarter hours from the rollups, and any
/// part-quarter at an edge from the events, exact to the second. An edge
/// that falls in compacted history, whose events are gone, is left out
/// rather than overcounted. The cost is the sum over priced events only;
/// the processed tokens are input plus cached input plus output.
/// </summary>
internal sealed record UsageTotalsRead(
    long Events,
    long InputTokens,
    long CachedInputTokens,
    long OutputTokens,
    Nanodollars Cost)
{
    public static UsageTotalsRead Zero { get; } = new(0, 0, 0, 0, Nanodollars.Zero);

    /// <summary>Tokens a model processed: the input it read plus the output it wrote.</summary>
    public long ProcessedTokens => checked(InputTokens + CachedInputTokens + OutputTokens);
}

/// <summary>
/// The reads the notification service needs before the dashboard's
/// aggregation service exists. Totals over a window, honouring the
/// compaction boundary.
/// </summary>
internal sealed class AggregationReads(BurnlineDatabase database)
{
    /// <summary>
    /// The oldest instant anything is tracked from, compacted history
    /// included. Null before anything is tracked.
    /// </summary>
    public long? Earliest()
    {
        return database.Read(connection =>
        {
            // Both columns, read separately: SQLite's multi-argument min()
            // returns NULL when either input is NULL, so an empty events
            // table must not hide the rollups that outlive it.
            using var command = new SqliteCommand(
                """
                SELECT (SELECT min(timestamp) FROM usage_events),
                       (SELECT min(bucket) * $bucket FROM usage_rollups)
                """,
                connection);
            command.Parameters.AddWithValue("$bucket", BurnlineDatabase.BucketSeconds);
            using var reader = command.ExecuteReader();
            if (!reader.Read()) return (long?)null;
            long? events = reader.IsDBNull(0) ? null : reader.GetInt64(0);
            long? rollups = reader.IsDBNull(1) ? null : reader.GetInt64(1);
            return events is null ? rollups : rollups is null ? events : Math.Min(events.Value, rollups.Value);
        });
    }

    /// <summary>The totals of usage whose timestamp lies in the half-open
    /// window [start, end).</summary>
    public UsageTotalsRead TotalsIn(long startUtcSeconds, long endUtcSeconds)
    {
        if (endUtcSeconds <= startUtcSeconds) return UsageTotalsRead.Zero;

        var quarter = BurnlineDatabase.BucketSeconds;
        long Down(long instant) => instant - (instant % quarter + quarter) % quarter;
        long Up(long instant)
        {
            var floor = Down(instant);
            return floor == instant ? instant : floor + quarter;
        }

        var first = Up(startUtcSeconds);
        var last = Down(endUtcSeconds);
        var compacted = database.Compaction.CompactedBefore();

        var totals = UsageTotalsRead.Zero;
        if (first < last)
        {
            totals = totals.Add(Rollups(first, last));
            if (startUtcSeconds < first) totals = totals.Add(Events(startUtcSeconds, first, compacted));
            if (last < endUtcSeconds) totals = totals.Add(Events(last, endUtcSeconds, compacted));
        }
        else
        {
            // Within one quarter: nothing whole to read from the rollups.
            totals = totals.Add(Events(startUtcSeconds, endUtcSeconds, compacted));
        }
        return totals;
    }

    private UsageTotalsRead Rollups(long startUtcSeconds, long endUtcSeconds)
    {
        return database.Read(connection =>
        {
            using var command = new SqliteCommand(
                """
                SELECT coalesce(sum(events), 0), coalesce(sum(input_tokens), 0),
                       coalesce(sum(cached_input_tokens), 0), coalesce(sum(output_tokens), 0),
                       coalesce(sum(cost_nanos), 0)
                FROM usage_rollups
                WHERE bucket * $bucket >= $start AND bucket * $bucket < $end
                """,
                connection);
            command.Parameters.AddWithValue("$bucket", BurnlineDatabase.BucketSeconds);
            command.Parameters.AddWithValue("$start", startUtcSeconds);
            command.Parameters.AddWithValue("$end", endUtcSeconds);
            using var reader = command.ExecuteReader();
            if (!reader.Read()) return UsageTotalsRead.Zero;
            return new UsageTotalsRead(
                reader.GetInt64(0), reader.GetInt64(1), reader.GetInt64(2), reader.GetInt64(3),
                new Nanodollars(reader.GetInt64(4)));
        });
    }

    private UsageTotalsRead Events(long startUtcSeconds, long endUtcSeconds, long compactedBefore)
    {
        // An edge in compacted history has no events left to read; it is
        // left out rather than overcounted from the rollups.
        if (startUtcSeconds < compactedBefore) return UsageTotalsRead.Zero;
        return database.Read(connection =>
        {
            using var command = new SqliteCommand(
                """
                SELECT count(*),
                       coalesce(sum(input_tokens), 0), coalesce(sum(cached_input_tokens), 0),
                       coalesce(sum(output_tokens), 0), coalesce(sum(cost_nanos), 0)
                FROM usage_events
                WHERE timestamp >= $start AND timestamp < $end
                """,
                connection);
            command.Parameters.AddWithValue("$start", startUtcSeconds);
            command.Parameters.AddWithValue("$end", endUtcSeconds);
            using var reader = command.ExecuteReader();
            if (!reader.Read()) return UsageTotalsRead.Zero;
            return new UsageTotalsRead(
                reader.GetInt64(0), reader.GetInt64(1), reader.GetInt64(2), reader.GetInt64(3),
                new Nanodollars(reader.GetInt64(4)));
        });
    }
}

file static class UsageTotalsReadMath
{
    public static UsageTotalsRead Add(this UsageTotalsRead left, UsageTotalsRead right) => new(
        checked(left.Events + right.Events),
        checked(left.InputTokens + right.InputTokens),
        checked(left.CachedInputTokens + right.CachedInputTokens),
        checked(left.OutputTokens + right.OutputTokens),
        left.Cost + right.Cost);
}
