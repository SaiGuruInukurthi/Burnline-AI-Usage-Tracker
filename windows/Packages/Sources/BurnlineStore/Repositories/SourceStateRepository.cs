//
//  SourceStateRepository.cs
//  Burnline (Windows port)
//
//  Copyright (C) 2026 Challapalli Harshavardhan Reddy
//  Licensed under the GNU Affero General Public License v3. See LICENSE and NOTICE.
//

using BurnlineStore.Database;
using Microsoft.Data.Sqlite;

namespace BurnlineStore.Repositories;

/// <summary>How far ingestion has read one provider file, so a restart
/// resumes rather than re-reading. The inode and size let ingestion notice a
/// file that was rotated or rewritten underneath it.
///
/// <see cref="ResumeState"/> is whatever the provider's parser needs to pick
/// up mid-file, written and read only by that parser. Without it, the file is
/// re-read from the start, which the event table's uniqueness absorbs.</summary>
public sealed record SourceState
{
    public string ProviderKey { get; }
    public string Identifier { get; }
    public long? Inode { get; }
    public long? FileSize { get; }
    public long? LastModifiedAtSeconds { get; }
    /// <summary>Subsecond part of the source modification time; null for
    /// legacy states.</summary>
    public long? LastModifiedNanoseconds { get; }
    public long LastOffset { get; }
    public string? LastEventIdentifier { get; }
    public long? LastScanAtSeconds { get; }
    public string? ResumeState { get; }

    public SourceState(string providerKey, string identifier, long? inode = null, long? fileSize = null,
                       long? lastModifiedAtSeconds = null, long lastOffset = 0,
                       string? lastEventIdentifier = null, long? lastScanAtSeconds = null,
                       string? resumeState = null, long? lastModifiedNanoseconds = null)
    {
        ProviderKey = providerKey;
        Identifier = identifier;
        Inode = inode;
        FileSize = fileSize;
        LastModifiedAtSeconds = lastModifiedAtSeconds;
        LastOffset = lastOffset;
        LastEventIdentifier = lastEventIdentifier;
        LastScanAtSeconds = lastScanAtSeconds;
        ResumeState = resumeState;
        LastModifiedNanoseconds = lastModifiedNanoseconds;
    }
}

public sealed class SourceStateRepository(BurnlineDatabase database)
{
    /// <summary>The state of one provider file, or null when it has never been
    /// read.</summary>
    public SourceState? State(string providerKey, string identifier)
    {
        var providerId = database.ProviderId(providerKey);
        return database.Read(connection => Load(connection, null, providerKey, providerId, identifier));
    }

    /// <summary>Saves the state in its own transaction. Ingestion saves inside
    /// the batch's transaction instead, so events and the offset that produced
    /// them commit together.</summary>
    public void Save(SourceState state)
    {
        var providerId = database.ProviderId(state.ProviderKey);
        database.Write((connection, transaction) => Save(connection, transaction, providerId, state));
    }

    /// <summary>Every state of one provider, keyed by the file it belongs to.
    /// The caller plans its reads from this snapshot, then removes the keys
    /// of files the provider no longer lists.</summary>
    public Dictionary<string, SourceState> States(string providerKey)
    {
        var providerId = database.ProviderId(providerKey);
        return database.Read(connection =>
        {
            var states = new Dictionary<string, SourceState>();
            using var select = new SqliteCommand(
                """
                SELECT source_identifier, inode, file_size, last_modified_at, last_offset,
                       last_event_identifier, last_scan_at, resume_state, last_modified_nanoseconds
                FROM source_states WHERE provider_id = $provider
                """,
                connection);
            select.Parameters.AddWithValue("$provider", providerId);
            using var reader = select.ExecuteReader();
            while (reader.Read())
            {
                states[reader.GetString(0)] = new SourceState(
                    providerKey: providerKey, identifier: reader.GetString(0),
                    inode: reader.IsDBNull(1) ? null : reader.GetInt64(1),
                    fileSize: reader.IsDBNull(2) ? null : reader.GetInt64(2),
                    lastModifiedAtSeconds: reader.IsDBNull(3) ? null : reader.GetInt64(3),
                    lastOffset: reader.GetInt64(4),
                    lastEventIdentifier: reader.IsDBNull(5) ? null : reader.GetString(5),
                    lastScanAtSeconds: reader.IsDBNull(6) ? null : reader.GetInt64(6),
                    resumeState: reader.IsDBNull(7) ? null : reader.GetString(7),
                    lastModifiedNanoseconds: reader.IsDBNull(8) ? null : reader.GetInt64(8));
            }
            return states;
        });
    }

    /// <summary>Forgets where every file was read to, between syncs, so the
    /// next pass reads each from the start. Events before the compaction
    /// boundary are dropped on insert, so compacted history is never counted
    /// twice.</summary>
    public void RemoveAll()
    {
        database.Write((connection, transaction) =>
        {
            using var remove = new SqliteCommand("DELETE FROM source_states", connection, transaction);
            remove.ExecuteNonQuery();
            return 0;
        });
    }

    /// <summary>Forgets the states of files the provider no longer lists, so
    /// a deleted transcript does not keep a stale row forever.</summary>
    public void Remove(string providerKey, IReadOnlyCollection<string> identifiers)
    {
        var providerId = database.ProviderId(providerKey);
        database.Write((connection, transaction) =>
        {
            using var remove = new SqliteCommand(
                "DELETE FROM source_states WHERE provider_id = $provider AND source_identifier = $identifier",
                connection, transaction);
            remove.Parameters.AddWithValue("$provider", providerId);
            var identifier = remove.Parameters.Add("$identifier", SqliteType.Text);
            foreach (var path in identifiers)
            {
                identifier.Value = path;
                remove.ExecuteNonQuery();
            }
            return 0;
        });
    }

    internal static SourceState? Load(SqliteConnection connection, SqliteTransaction? transaction,
                                      string providerKey, long providerId, string identifier)
    {
        using var select = new SqliteCommand(
            """
            SELECT source_identifier, inode, file_size, last_modified_at, last_offset,
                   last_event_identifier, last_scan_at, resume_state, last_modified_nanoseconds
            FROM source_states WHERE provider_id = $provider AND source_identifier = $identifier
            """,
            connection, transaction);
        select.Parameters.AddWithValue("$provider", providerId);
        select.Parameters.AddWithValue("$identifier", identifier);
        using var reader = select.ExecuteReader();
        if (!reader.Read())
            return null;
        return new SourceState(
            providerKey: providerKey, identifier: reader.GetString(0),
            inode: reader.IsDBNull(1) ? null : reader.GetInt64(1),
            fileSize: reader.IsDBNull(2) ? null : reader.GetInt64(2),
            lastModifiedAtSeconds: reader.IsDBNull(3) ? null : reader.GetInt64(3),
            lastOffset: reader.GetInt64(4),
            lastEventIdentifier: reader.IsDBNull(5) ? null : reader.GetString(5),
            lastScanAtSeconds: reader.IsDBNull(6) ? null : reader.GetInt64(6),
            resumeState: reader.IsDBNull(7) ? null : reader.GetString(7),
            lastModifiedNanoseconds: reader.IsDBNull(8) ? null : reader.GetInt64(8));
    }

    /// <summary>Saves inside a transaction the caller already holds, so
    /// ingestion can commit new events and the offset that produced them
    /// together. Then a crash can lose neither one without the other.</summary>
    internal static void Save(SqliteConnection connection, SqliteTransaction transaction, long providerId,
                              SourceState state)
    {
        using var upsert = new SqliteCommand(
            """
            INSERT INTO source_states (
              provider_id, source_identifier, inode, file_size, last_modified_at,
              last_offset, last_event_identifier, last_scan_at, resume_state, last_modified_nanoseconds)
            VALUES ($provider, $identifier, $inode, $size, $modified, $offset, $event, $scan, $resume, $nanos)
            ON CONFLICT (provider_id, source_identifier) DO UPDATE SET
              inode = excluded.inode,
              file_size = excluded.file_size,
              last_modified_at = excluded.last_modified_at,
              last_offset = excluded.last_offset,
              last_event_identifier = excluded.last_event_identifier,
              last_scan_at = excluded.last_scan_at,
              resume_state = excluded.resume_state,
              last_modified_nanoseconds = excluded.last_modified_nanoseconds
            """,
            connection, transaction);
        upsert.Parameters.AddWithValue("$provider", providerId);
        upsert.Parameters.AddWithValue("$identifier", state.Identifier);
        upsert.Parameters.AddWithValue("$inode", (object?)state.Inode ?? DBNull.Value);
        upsert.Parameters.AddWithValue("$size", (object?)state.FileSize ?? DBNull.Value);
        upsert.Parameters.AddWithValue("$modified", (object?)state.LastModifiedAtSeconds ?? DBNull.Value);
        upsert.Parameters.AddWithValue("$offset", state.LastOffset);
        upsert.Parameters.AddWithValue("$event", (object?)state.LastEventIdentifier ?? DBNull.Value);
        upsert.Parameters.AddWithValue("$scan", (object?)state.LastScanAtSeconds ?? DBNull.Value);
        upsert.Parameters.AddWithValue("$resume", (object?)state.ResumeState ?? DBNull.Value);
        upsert.Parameters.AddWithValue("$nanos", (object?)state.LastModifiedNanoseconds ?? DBNull.Value);
        upsert.ExecuteNonQuery();
    }
}
