//
//  ProjectRepository.cs
//  Burnline (Windows port)
//
//  Copyright (C) 2026 Challapalli Harshavardhan Reddy
//  Licensed under the GNU Affero General Public License v3. See LICENSE and NOTICE.
//

using BurnlineStore.Database;
using BurnlineStore.Ingestion;
using Microsoft.Data.Sqlite;

namespace BurnlineStore.Repositories;

/// <summary>Projects, identified by how they were found, because the
/// fallbacks carry different stability: a git remote survives the directory
/// moving, a path hash does not.</summary>
public sealed class ProjectRepository(BurnlineDatabase database)
{
    public long FindOrCreate(ProjectCandidate candidate, long seenAtSeconds) =>
        database.Write((connection, transaction) =>
            FindOrCreate(connection, transaction, candidate, seenAtSeconds));

    /// <summary>Inside a transaction the caller holds. Returns the project's
    /// id. Every sighting refreshes when it was last seen, where, and the name
    /// it derived; the user's alias is theirs and never touched.</summary>
    internal static long FindOrCreate(SqliteConnection connection, SqliteTransaction transaction,
                                      ProjectCandidate candidate, long seenAtSeconds)
    {
        using (var upsert = new SqliteCommand(
                   """
                   INSERT INTO projects (identity_kind, identity_key, display_name, last_known_path,
                                         first_seen_at, last_seen_at)
                   VALUES ($kind, $key, $display, $path, $seen, $seen)
                   ON CONFLICT (identity_kind, identity_key) DO UPDATE SET
                     last_known_path = CASE WHEN excluded.last_seen_at >= last_seen_at
                                            THEN coalesce(excluded.last_known_path, last_known_path)
                                            ELSE last_known_path END,
                     display_name = CASE WHEN excluded.last_seen_at >= last_seen_at
                                         THEN excluded.display_name ELSE display_name END,
                     first_seen_at = min(first_seen_at, excluded.first_seen_at),
                     last_seen_at = max(last_seen_at, excluded.last_seen_at)
                   """,
                   connection, transaction))
        {
            upsert.Parameters.AddWithValue("$kind", candidate.Identity.KindColumn);
            upsert.Parameters.AddWithValue("$key", candidate.Identity.Key);
            upsert.Parameters.AddWithValue("$display", candidate.DisplayName);
            upsert.Parameters.AddWithValue("$path", (object?)candidate.Path ?? DBNull.Value);
            upsert.Parameters.AddWithValue("$seen", seenAtSeconds);
            upsert.ExecuteNonQuery();
        }
        using var find = new SqliteCommand(
            "SELECT id FROM projects WHERE identity_kind = $kind AND identity_key = $key",
            connection, transaction);
        find.Parameters.AddWithValue("$kind", candidate.Identity.KindColumn);
        find.Parameters.AddWithValue("$key", candidate.Identity.Key);
        return Convert.ToInt64(find.ExecuteScalar());
    }
}
