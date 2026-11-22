//
//  ProjectRepository.cs
//  Burnline (Windows port)
//
//  Copyright (C) 2026 Challapalli Harshavardhan Reddy
//  Licensed under the GNU Affero General Public License v3. See LICENSE and NOTICE.
//

using BurnlineCore.Models;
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

    /// <summary>Longest redirect chain followed before giving up. A merge loop
    /// cannot be created through <see cref="Merge"/>, but a corrupt row must
    /// not hang a read.</summary>
    public const int MaxRedirects = 32;

    /// <summary>Every project, merged ones included, most recently seen first.</summary>
    public IReadOnlyList<Project> All() =>
        database.Read(connection =>
        {
            using var command = new SqliteCommand(
                """
                SELECT id, identity_kind, identity_key, display_name, user_alias, last_known_path,
                       merged_into_id, first_seen_at, last_seen_at
                FROM projects ORDER BY last_seen_at DESC, id
                """,
                connection);
            using var reader = command.ExecuteReader();
            var projects = new List<Project>();
            while (reader.Read())
            {
                projects.Add(new Project(
                    reader.GetInt64(0),
                    ProjectIdentity.FromColumn(reader.GetString(1), reader.GetString(2)),
                    reader.GetString(3),
                    reader.IsDBNull(4) ? null : reader.GetString(4),
                    reader.IsDBNull(5) ? null : reader.GetString(5),
                    reader.IsDBNull(6) ? null : reader.GetInt64(6),
                    reader.GetInt64(7),
                    reader.GetInt64(8)));
            }
            return (IReadOnlyList<Project>)projects;
        });

    /// <summary>
    /// Names the project as the user calls it; null or blank restores the
    /// name derived from its identity.
    /// </summary>
    public void Rename(long id, string? alias)
    {
        var trimmed = alias?.Trim();
        database.Write((connection, transaction) =>
        {
            using var command = new SqliteCommand(
                "UPDATE projects SET user_alias = $alias WHERE id = $id", connection, transaction);
            command.Parameters.AddWithValue("$alias",
                string.IsNullOrEmpty(trimmed) ? DBNull.Value : (object)trimmed);
            command.Parameters.AddWithValue("$id", id);
            command.ExecuteNonQuery();
        });
    }

    /// <summary>
    /// Redirects <paramref name="source"/> into <paramref name="target"/>. No
    /// usage rows are rewritten, so <see cref="Unmerge"/> restores the
    /// original grouping exactly. Refuses a merge that would make a loop.
    /// </summary>
    public void Merge(long source, long target)
    {
        if (source == target)
            throw new StoreException("a project cannot be merged into itself");
        database.Write((connection, transaction) =>
        {
            using (var descendants = new SqliteCommand(
                       """
                       WITH RECURSIVE descendants(id) AS (
                         SELECT $source UNION SELECT p.id FROM projects p
                         JOIN descendants d ON p.merged_into_id = d.id)
                       SELECT id FROM descendants
                       """,
                       connection, transaction))
            {
                descendants.Parameters.AddWithValue("$source", source);
                using var rows = descendants.ExecuteReader();
                while (rows.Read())
                {
                    if (rows.GetInt64(0) == target)
                        throw new StoreException($"merging {source} into {target} would make a loop");
                }
            }
            // Refuses a target whose chain is already as long as allowed.
            Resolve(connection, transaction, target);
            using var merge = new SqliteCommand(
                "UPDATE projects SET merged_into_id = $target WHERE id = $source",
                connection, transaction);
            merge.Parameters.AddWithValue("$target", target);
            merge.Parameters.AddWithValue("$source", source);
            merge.ExecuteNonQuery();
        });
    }

    /// <summary>Drops the redirect, so the project groups by itself again.</summary>
    public void Unmerge(long project) =>
        database.Write((connection, transaction) =>
        {
            using var command = new SqliteCommand(
                "UPDATE projects SET merged_into_id = NULL WHERE id = $id", connection, transaction);
            command.Parameters.AddWithValue("$id", project);
            command.ExecuteNonQuery();
        });

    /// <summary>The project <paramref name="id"/> currently groups under, following merges.</summary>
    public long Resolve(long id) => database.Read(connection => Resolve(connection, null, id));

    private static long Resolve(SqliteConnection connection, SqliteTransaction? transaction, long id)
    {
        var current = id;
        for (var redirects = 0; redirects < MaxRedirects; redirects++)
        {
            using var command = new SqliteCommand(
                "SELECT merged_into_id FROM projects WHERE id = $id", connection, transaction);
            command.Parameters.AddWithValue("$id", current);
            using var rows = command.ExecuteReader();
            // A row that is missing or points nowhere ends the walk here.
            if (!rows.Read() || rows.IsDBNull(0)) return current;
            current = rows.GetInt64(0);
        }
        throw new StoreException($"project {id} has a redirect chain longer than {MaxRedirects}");
    }
}
