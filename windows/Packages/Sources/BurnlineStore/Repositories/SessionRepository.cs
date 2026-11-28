//
//  SessionRepository.cs
//  Burnline (Windows port)
//
//  Copyright (C) 2026 Challapalli Harshavardhan Reddy
//  Licensed under the GNU Affero General Public License v3. See LICENSE and NOTICE.
//

using BurnlineCore.Models;
using BurnlineStore.Database;
using Microsoft.Data.Sqlite;

namespace BurnlineStore.Repositories;

/// <summary>Sessions, identified by the provider's own id. Later sightings
/// widen the time span rather than replacing it, and the first project the
/// session names stays its project.</summary>
public sealed class SessionRepository(BurnlineDatabase database)
{
    public long FindOrCreate(string providerKey, string sourceSessionId, long? projectId, long seenAtSeconds) =>
        database.Write((connection, transaction) =>
            FindOrCreate(connection, transaction, database.ProviderId(providerKey), sourceSessionId,
                         projectId, seenAtSeconds));

    /// <summary>Inside a transaction the caller holds. Returns the session's
    /// id.</summary>
    internal static long FindOrCreate(SqliteConnection connection, SqliteTransaction transaction, long providerId,
                                      string sourceSessionId, long? projectId, long seenAtSeconds)
    {
        using (var upsert = new SqliteCommand(
                   """
                   INSERT INTO sessions (provider_id, source_session_id, project_id, started_at, ended_at)
                   VALUES ($provider, $session, $project, $seen, $seen)
                   ON CONFLICT (provider_id, source_session_id) DO UPDATE SET
                     project_id = coalesce(project_id, excluded.project_id),
                     started_at = min(started_at, excluded.started_at),
                     ended_at = max(coalesce(ended_at, excluded.ended_at), excluded.ended_at)
                   """,
                   connection, transaction))
        {
            upsert.Parameters.AddWithValue("$provider", providerId);
            upsert.Parameters.AddWithValue("$session", sourceSessionId);
            upsert.Parameters.AddWithValue("$project", (object?)projectId ?? DBNull.Value);
            upsert.Parameters.AddWithValue("$seen", seenAtSeconds);
            upsert.ExecuteNonQuery();
        }
        using var find = new SqliteCommand(
            "SELECT id FROM sessions WHERE provider_id = $provider AND source_session_id = $session",
            connection, transaction);
        find.Parameters.AddWithValue("$provider", providerId);
        find.Parameters.AddWithValue("$session", sourceSessionId);
        return Convert.ToInt64(find.ExecuteScalar());
    }

    /// <summary>Every session, for the achievements history.</summary>
    public IReadOnlyList<Session> All() =>
        database.Read(connection =>
        {
            using var command = new SqliteCommand(
                """
                SELECT s.id, s.source_session_id, s.project_id, s.started_at, s.ended_at, p.key
                FROM sessions s JOIN providers p ON p.id = s.provider_id
                ORDER BY s.started_at
                """,
                connection);
            using var reader = command.ExecuteReader();
            var sessions = new List<Session>();
            while (reader.Read())
            {
                sessions.Add(new Session(
                    reader.GetInt64(0),
                    reader.GetString(5),
                    reader.GetString(1),
                    reader.IsDBNull(2) ? null : reader.GetInt64(2),
                    reader.GetInt64(3),
                    reader.IsDBNull(4) ? null : reader.GetInt64(4)));
            }
            return (IReadOnlyList<Session>)sessions;
        });

    /// <summary>
    /// The sessions with these ids, in no particular order; unknown ids are
    /// left out. The provider's key travels with each, so the reader never
    /// has to look it up.
    /// </summary>
    public IReadOnlyList<Session> Sessions(IReadOnlyCollection<long> ids)
    {
        if (ids.Count == 0) return Array.Empty<Session>();
        return database.Read(connection =>
        {
            using var command = new SqliteCommand(
                """
                SELECT s.id, s.source_session_id, s.project_id, s.started_at, s.ended_at, p.key
                FROM sessions s JOIN providers p ON p.id = s.provider_id
                WHERE s.id IN (SELECT value FROM json_each($ids))
                """,
                connection);
            command.Parameters.AddWithValue("$ids", AggregationRepository.Json(ids.ToArray()));
            using var reader = command.ExecuteReader();
            var sessions = new List<Session>();
            while (reader.Read())
            {
                sessions.Add(new Session(
                    reader.GetInt64(0),
                    reader.GetString(5),
                    reader.GetString(1),
                    reader.IsDBNull(2) ? null : reader.GetInt64(2),
                    reader.GetInt64(3),
                    reader.IsDBNull(4) ? null : reader.GetInt64(4)));
            }
            return (IReadOnlyList<Session>)sessions;
        });
    }
}
