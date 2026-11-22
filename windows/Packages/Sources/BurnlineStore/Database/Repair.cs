//
//  Repair.cs
//  Burnline (Windows port)
//
//  Copyright (C) 2026 Challapalli Harshavardhan Reddy
//  Licensed under the GNU Affero General Public License v3. See LICENSE and NOTICE.
//

using BurnlineCore.Models;
using Microsoft.Data.Sqlite;

namespace BurnlineStore.Database;

/// <summary>
/// The store's own doctor: the checks a bug report runs, the repairs the
/// settings page offers.
/// </summary>
public static class Repair
{
    /// <summary>
    /// Checks the file and Burnline's own invariants: SQLite's integrity and
    /// foreign keys, rollups agreeing with the events behind them, daily
    /// totals agreeing with the rollups, and no event before the compaction
    /// boundary. Reads only.
    /// </summary>
    public static DatabaseCheck Check(this BurnlineDatabase database) =>
        database.Read(connection =>
        {
            var problems = new List<string>();

            var integrity = new List<string>();
            using (var reader = new SqliteCommand("PRAGMA integrity_check", connection).ExecuteReader())
            {
                while (reader.Read())
                    integrity.Add(reader.IsDBNull(0) ? "" : reader.GetString(0));
            }
            if (integrity is not ["ok"])
                problems.Add("SQLite integrity check: " + string.Join("; ", integrity.Take(5)));

            long keys;
            using (var reader = new SqliteCommand("PRAGMA foreign_key_check", connection).ExecuteReader())
            {
                keys = 0;
                while (reader.Read())
                    keys++;
            }
            if (keys > 0)
                problems.Add($"{keys} rows point at rows that no longer exist");

            const string rollupColumns =
                """
                bucket, provider_id, model_id, project_id, events, input_tokens, cached_input_tokens,
                cache_write_tokens, cache_write_1h_tokens, output_tokens, reasoning_tokens, cost_nanos,
                unpriced_events, cache_savings_nanos, cache_savings_tokens
                """;
            var stored =
                "SELECT " + rollupColumns + " FROM usage_rollups WHERE bucket * " +
                BurnlineDatabase.BucketSeconds + " >= (SELECT compacted_before FROM compaction)";
            var drift = ScalarLong(connection,
                "SELECT (SELECT count(*) FROM (" + RepairSql.RollupsFromEvents + " EXCEPT " + stored + "))" +
                " + (SELECT count(*) FROM (" + stored + " EXCEPT " + RepairSql.RollupsFromEvents + "))");
            if (drift > 0)
                problems.Add($"{drift} quarter-hour totals disagree with their events");

            var fromRollups =
                """
                SELECT bucket / 96, provider_id, model_id, project_id, sum(events), sum(input_tokens),
                  sum(cached_input_tokens), sum(cache_write_tokens), sum(cache_write_1h_tokens), sum(output_tokens),
                  sum(reasoning_tokens), sum(cost_nanos), sum(unpriced_events), sum(cache_savings_nanos),
                  sum(cache_savings_tokens)
                FROM usage_rollups GROUP BY 1, 2, 3, 4
                """;
            var daily =
                "SELECT day, provider_id, model_id, project_id, events, input_tokens, cached_input_tokens," +
                " cache_write_tokens, cache_write_1h_tokens, output_tokens, reasoning_tokens, cost_nanos," +
                " unpriced_events, cache_savings_nanos, cache_savings_tokens FROM daily_rollups";
            var dailyDrift = ScalarLong(connection,
                "SELECT (SELECT count(*) FROM (" + fromRollups + " EXCEPT " + daily + "))" +
                " + (SELECT count(*) FROM (" + daily + " EXCEPT " + fromRollups + "))");
            if (dailyDrift > 0)
                problems.Add($"{dailyDrift} daily totals disagree with the quarter-hour totals");

            // Events before the boundary are history imported late, waiting
            // for the next pass. Their rollups must count each of them; a
            // bucket counting fewer has lost track of one.
            var early = ScalarLong(connection,
                """
                SELECT count(*) FROM (
                  SELECT timestamp / 900 AS bucket, provider_id, coalesce(model_id, 0) AS model,
                         coalesce(project_id, 0) AS project, count(*) AS events
                  FROM usage_events WHERE timestamp < (SELECT compacted_before FROM compaction)
                  GROUP BY 1, 2, 3, 4) e
                LEFT JOIN usage_rollups r ON r.bucket = e.bucket AND r.provider_id = e.provider_id
                  AND r.model_id = e.model AND r.project_id = e.project
                WHERE coalesce(r.events, 0) < e.events
                """);
            if (early > 0)
                problems.Add($"{early} quarter hours of late history are missing from the totals");

            return new DatabaseCheck(problems);
        });

    /// <summary>
    /// Points events at the model their raw name now resolves to, for names
    /// the manifest learned after the events arrived: an unrecognised name
    /// was kept as its own unpriced model, and an alias added since maps it
    /// to a known one. Time-bounded aliases apply by each event's time.
    /// Compacted history keeps its models, having no events. Returns how
    /// many events moved; the caller re-prices them.
    /// </summary>
    public static long RemapModels(this BurnlineDatabase database)
    {
        const string alias =
            """
            SELECT a.model_id FROM model_aliases a JOIN models m ON m.id = usage_events.model_id
            WHERE a.provider_id = usage_events.provider_id AND a.raw_model_name = m.canonical_name
              AND (a.valid_from IS NULL OR a.valid_from <= usage_events.timestamp)
              AND (a.valid_until IS NULL OR usage_events.timestamp < a.valid_until)
            ORDER BY a.valid_from IS NULL, a.valid_from DESC LIMIT 1
            """;
        return database.Write((connection, transaction) =>
        {
            using var command = new SqliteCommand(
                "UPDATE usage_events SET model_id = (" + alias + ")" +
                " WHERE model_id IS NOT NULL AND coalesce((" + alias + "), model_id) != model_id" +
                " AND timestamp >= (SELECT compacted_before FROM compaction)",
                connection, transaction);
            return command.ExecuteNonQuery();
        });
    }

    /// <summary>How many rows each table holds, for diagnostics: counts only.</summary>
    public static IReadOnlyDictionary<string, long> DiagnosticCounts(this BurnlineDatabase database)
    {
        var tables = new[]
        {
            "usage_events", "usage_rollups", "sessions", "projects", "models", "pricing_versions",
            "quota_snapshots", "source_states", "parser_errors", "pending_repricing", "achievements",
        };
        return database.Read(connection =>
        {
            var counts = new Dictionary<string, long>(tables.Length);
            foreach (var table in tables)
                counts[table] = ScalarLong(connection, $"SELECT count(*) FROM {table}");
            return (IReadOnlyDictionary<string, long>)counts;
        });
    }

    private static long ScalarLong(SqliteConnection connection, string sql)
    {
        using var command = new SqliteCommand(sql, connection);
        return command.ExecuteScalar() is long value ? value : 0;
    }
}

/// <summary>The rollups as events say they should be, for every bucket not
/// yet compacted. Triggers keep them so; this is for repair and tests.</summary>
internal static class RepairSql
{
    internal const string RollupsFromEvents =
        """
        SELECT timestamp / 900, provider_id, coalesce(model_id, 0), coalesce(project_id, 0),
               count(*), sum(input_tokens), sum(cached_input_tokens), sum(cache_write_tokens),
               sum(cache_write_1h_tokens), sum(output_tokens), sum(reasoning_tokens),
               coalesce(sum(cost_nanos), 0), sum(cost_nanos IS NULL), coalesce(sum(cache_savings_nanos), 0),
               coalesce(sum(CASE WHEN cache_savings_nanos IS NULL THEN 0
                                 ELSE cached_input_tokens + cache_write_tokens END), 0)
        FROM usage_events WHERE timestamp >= (SELECT compacted_before FROM compaction)
        GROUP BY 1, 2, 3, 4
        """;
}
