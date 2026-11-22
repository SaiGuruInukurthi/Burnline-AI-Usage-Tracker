//
//  Deletion.cs
//  Burnline (Windows port)
//
//  Copyright (C) 2026 Challapalli Harshavardhan Reddy
//  Licensed under the GNU Affero General Public License v3. See LICENSE and NOTICE.
//

using BurnlineCore.Models;
using BurnlineCore.Time;
using BurnlineStore.Compaction;
using BurnlineStore.Repositories;
using Microsoft.Data.Sqlite;

namespace BurnlineStore.Database;

/// <summary>
/// The user's deletions of Burnline's own copy of their history.
/// </summary>
public static class Deletion
{
    /// <summary>
    /// Deletes the scope's usage: compacted totals first, then events a batch
    /// per transaction so ingestion keeps writing meanwhile. The rollup
    /// triggers subtract every deleted event, so every figure that remains
    /// stays exact. Sessions and projects left with nothing go too; a
    /// provider's quota history goes with it. Source file positions are kept,
    /// so deleted usage is not imported again unless the user re-scans from
    /// the start.
    /// </summary>
    public static DeletionReport Delete(this BurnlineDatabase database, DeletionScope scope)
    {
        var filter = ScopeFilterOf(database, scope);
        database.Write((connection, transaction) =>
        {
            using (var rollups = new SqliteCommand(
                       $"DELETE FROM usage_rollups WHERE bucket * {BurnlineDatabase.BucketSeconds} < " +
                       "(SELECT compacted_before FROM compaction) AND " + filter.Rollups, connection, transaction))
            {
                Bind(rollups, filter.Arguments);
                rollups.ExecuteNonQuery();
            }
        });

        var events = 0L;
        while (true)
        {
            var batch = database.Write<long>((connection, transaction) =>
            {
                using var command = new SqliteCommand(
                    "DELETE FROM usage_events WHERE id IN (SELECT id FROM usage_events WHERE " +
                    $"{filter.Events} LIMIT {Compactor.DeletionBatch})", connection, transaction);
                Bind(command, filter.Arguments);
                return command.ExecuteNonQuery();
            });
            events += batch;
            if (batch < Compactor.DeletionBatch)
                break;
        }

        return database.Write((connection, transaction) =>
        {
            long sessions;
            using (var command = new SqliteCommand(
                       "DELETE FROM sessions WHERE " + filter.Sessions +
                       " AND id NOT IN (SELECT session_id FROM usage_events WHERE session_id IS NOT NULL)",
                       connection, transaction))
            {
                Bind(command, filter.Arguments);
                sessions = command.ExecuteNonQuery();
            }
            RemoveOrphans(connection, transaction, scope, filter);
            return new DeletionReport(events, sessions);
        });
    }

    /// <summary>
    /// The scope as predicates on events, rollups and sessions, sharing one
    /// argument list.
    /// </summary>
    private static ScopeFilter ScopeFilterOf(BurnlineDatabase database, DeletionScope scope)
    {
        return scope switch
        {
            DeletionScope.ProviderScope provider => new ScopeFilter(
                "provider_id = $p", "provider_id = $p", "provider_id = $p",
                [("$p", database.ProviderId(provider.ProviderKey))]),
            DeletionScope.ProjectScope project => new ScopeFilter(
                "project_id IN (SELECT value FROM json_each($ids))",
                "project_id IN (SELECT value FROM json_each($ids))",
                "project_id IN (SELECT value FROM json_each($ids))",
                [("$ids", AggregationRepository.Json(ProjectIds(database, project.ProjectId)))]),
            DeletionScope.RangeScope range => new ScopeFilter(
                "timestamp >= $start AND timestamp < $end",
                $"bucket * {BurnlineDatabase.BucketSeconds} >= $start AND " +
                $"(bucket + 1) * {BurnlineDatabase.BucketSeconds} <= $end",
                "started_at >= $start AND coalesce(ended_at, started_at) < $end",
                [("$start", range.Window.StartUtcSeconds), ("$end", range.Window.EndUtcSeconds)]),
            DeletionScope.EverythingScope => new ScopeFilter("1", "1", "1", []),
            _ => throw new StoreException($"unknown deletion scope '{scope}'"),
        };
    }

    /// <summary>The project and every project merged into it.</summary>
    private static IReadOnlyList<long> ProjectIds(BurnlineDatabase database, long projectId) =>
        database.Read(connection =>
        {
            using var command = new SqliteCommand(
                AggregationRepository.ProjectRoots + " SELECT id FROM roots WHERE root = $id", connection);
            command.Parameters.AddWithValue("$id", projectId);
            using var reader = command.ExecuteReader();
            var ids = new List<long>();
            while (reader.Read())
                ids.Add(reader.GetInt64(0));
            return (IReadOnlyList<long>)ids;
        });

    /// <summary>What deleting the usage leaves pointing at nothing.</summary>
    private static void RemoveOrphans(
        SqliteConnection connection, SqliteTransaction transaction, DeletionScope scope, ScopeFilter filter)
    {
        const string unused =
            """
            id NOT IN (SELECT project_id FROM usage_events WHERE project_id IS NOT NULL)
              AND id NOT IN (SELECT project_id FROM sessions WHERE project_id IS NOT NULL)
              AND id NOT IN (SELECT project_id FROM usage_rollups)
            """;
        switch (scope)
        {
            case DeletionScope.ProviderScope:
                foreach (var table in new[] { "pending_quota_resets", "quota_snapshots", "banked_resets",
                             "notification_events", "parser_errors" })
                {
                    using var command = new SqliteCommand(
                        $"DELETE FROM {table} WHERE provider_id = $p", connection, transaction);
                    Bind(command, filter.Arguments);
                    command.ExecuteNonQuery();
                }
                break;
            case DeletionScope.ProjectScope:
                // The project and those merged into it, which first point
                // nowhere so that none blocks another's deletion.
                using (var unmerge = new SqliteCommand(
                           "UPDATE projects SET merged_into_id = NULL WHERE id IN (SELECT value FROM json_each($ids))",
                           connection, transaction))
                {
                    Bind(unmerge, filter.Arguments);
                    unmerge.ExecuteNonQuery();
                }
                using (var projects = new SqliteCommand(
                           "DELETE FROM projects WHERE id IN (SELECT value FROM json_each($ids)) AND " + unused,
                           connection, transaction))
                {
                    Bind(projects, filter.Arguments);
                    projects.ExecuteNonQuery();
                }
                break;
            case DeletionScope.RangeScope range:
                {
                    using var snapshots = new SqliteCommand(
                        "DELETE FROM quota_snapshots WHERE timestamp >= $start AND timestamp < $end",
                        connection, transaction);
                    snapshots.Parameters.AddWithValue("$start", range.Window.StartUtcSeconds);
                    snapshots.Parameters.AddWithValue("$end", range.Window.EndUtcSeconds);
                    snapshots.ExecuteNonQuery();
                    break;
                }
            case DeletionScope.EverythingScope:
                foreach (var table in new[] { "pending_quota_resets", "quota_snapshots", "banked_resets",
                             "notification_events", "parser_errors", "achievements" })
                    new SqliteCommand($"DELETE FROM {table}", connection, transaction).ExecuteNonQuery();
                new SqliteCommand("UPDATE projects SET merged_into_id = NULL", connection, transaction)
                    .ExecuteNonQuery();
                new SqliteCommand("DELETE FROM projects WHERE " + unused, connection, transaction)
                    .ExecuteNonQuery();
                // No compacted history is left, so nothing needs the boundary: a
                // later re-scan may import whatever the providers still keep.
                new SqliteCommand("UPDATE compaction SET compacted_before = 0", connection, transaction)
                    .ExecuteNonQuery();
                break;
        }
    }

    private static void Bind(SqliteCommand command, (string Name, object Value)[] arguments)
    {
        foreach (var (name, value) in arguments)
            command.Parameters.AddWithValue(name, value);
    }

    private readonly record struct ScopeFilter(
        string Events, string Rollups, string Sessions, (string Name, object Value)[] Arguments);
}
