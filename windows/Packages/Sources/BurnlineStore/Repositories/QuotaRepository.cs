//
//  QuotaRepository.cs
//  Burnline (Windows port)
//
//  Copyright (C) 2026 Challapalli Harshavardhan Reddy
//  Licensed under the GNU Affero General Public License v3. See LICENSE and NOTICE.
//

using BurnlineCore.Quota;
using Microsoft.Data.Sqlite;

namespace BurnlineStore.Repositories;

/// <summary>
/// Quota observations and banked resets. Snapshots are appended, never
/// edited: the history is what burn rate and reset detection read.
/// </summary>
public sealed class QuotaRepository
{
    private readonly Database.BurnlineDatabase database;

    public QuotaRepository(Database.BurnlineDatabase database) => this.database = database;

    public void Append(BurnlineCore.Quota.QuotaSnapshot snapshot)
    {
        long createdAt = database.NowEpochSeconds;
        database.Write((connection, transaction) =>
        {
            using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = """
                INSERT INTO quota_snapshots (
                  provider_id, quota_key, quota_name, scope, timestamp,
                  used, remaining, limit_value, unit, percentage_used,
                  window_started_at, reset_at, status, source, created_at)
                VALUES (@provider, @key, @name, @scope, @observed,
                        @used, @remaining, @limit, @unit, @percentage,
                        @started, @reset, @status, @source, @created)
                """;
            AddParameters(command,
                ("@provider", (object?)database.ProviderId(snapshot.Provider)),
                ("@key", snapshot.Key),
                ("@name", snapshot.Name),
                ("@scope", snapshot.Scope.ToColumn()),
                ("@observed", (object?)snapshot.ObservedAtSeconds),
                ("@used", snapshot.Used),
                ("@remaining", snapshot.Remaining),
                ("@limit", snapshot.Limit),
                ("@unit", snapshot.Unit),
                ("@percentage", snapshot.PercentageUsed),
                ("@started", snapshot.WindowStartedAtSeconds),
                ("@reset", snapshot.ResetAtSeconds),
                ("@status", snapshot.Status.ToColumn()),
                ("@source", snapshot.Source),
                ("@created", (object?)createdAt));
            command.ExecuteNonQuery();
        });
    }

    /// <summary>The most recent observation of one quota.</summary>
    public BurnlineCore.Quota.QuotaSnapshot? Latest(string provider, string key)
    {
        long providerId = database.ProviderId(provider);
        return database.Read(connection =>
        {
            using var command = connection.CreateCommand();
            command.CommandText = """
                SELECT * FROM quota_snapshots WHERE provider_id = @provider AND quota_key = @key
                ORDER BY timestamp DESC, id DESC LIMIT 1
                """;
            AddParameters(command, ("@provider", (object?)providerId), ("@key", key));
            using var reader = command.ExecuteReader();
            return reader.Read() ? Snapshot(reader, provider) : null;
        });
    }

    /// <summary>The most recent observation of every quota of the provider, by key.</summary>
    public IReadOnlyList<BurnlineCore.Quota.QuotaSnapshot> Latest(string provider)
    {
        long providerId = database.ProviderId(provider);
        return database.Read(connection =>
        {
            using var command = connection.CreateCommand();
            command.CommandText = """
                SELECT * FROM quota_snapshots s WHERE provider_id = @provider AND id = (
                  SELECT id FROM quota_snapshots WHERE provider_id = s.provider_id AND quota_key = s.quota_key
                  ORDER BY timestamp DESC, id DESC LIMIT 1)
                ORDER BY quota_key
                """;
            AddParameters(command, ("@provider", (object?)providerId));
            using var reader = command.ExecuteReader();
            var snapshots = new List<BurnlineCore.Quota.QuotaSnapshot>();
            while (reader.Read()) snapshots.Add(Snapshot(reader, provider));
            return (IReadOnlyList<BurnlineCore.Quota.QuotaSnapshot>)snapshots;
        });
    }

    /// <summary>One quota's observations from <paramref name="sinceSeconds"/> on, oldest first, for burn rate.</summary>
    public IReadOnlyList<BurnlineCore.Quota.QuotaSnapshot> History(string provider, string key, long sinceSeconds)
    {
        long providerId = database.ProviderId(provider);
        return database.Read(connection =>
        {
            using var command = connection.CreateCommand();
            command.CommandText = """
                SELECT * FROM quota_snapshots WHERE provider_id = @provider AND quota_key = @key AND timestamp >= @since
                ORDER BY timestamp, id
                """;
            AddParameters(command, ("@provider", (object?)providerId), ("@key", key), ("@since", (object?)sinceSeconds));
            using var reader = command.ExecuteReader();
            var snapshots = new List<BurnlineCore.Quota.QuotaSnapshot>();
            while (reader.Read()) snapshots.Add(Snapshot(reader, provider));
            return (IReadOnlyList<BurnlineCore.Quota.QuotaSnapshot>)snapshots;
        });
    }

    /// <summary>
    /// Every quota window observed with a reset time: when it began, when
    /// it reset, and the most of its limit seen used. A window is told
    /// apart by its start where the source reports one, so a reset time
    /// the provider moves mid-window stays one cycle, ending at the latest
    /// reset reported. A source that reports no start is told apart by its
    /// reset: grouping all of them together would make every week one
    /// window.
    /// </summary>
    public IReadOnlyList<BurnlineCore.Quota.QuotaCycle> Cycles()
    {
        var providers = database.Read(connection =>
        {
            using var command = connection.CreateCommand();
            command.CommandText = "SELECT id, key FROM providers";
            using var reader = command.ExecuteReader();
            var map = new Dictionary<long, string>();
            while (reader.Read()) map[reader.GetInt64(0)] = reader.GetString(1);
            return map;
        });

        return database.Read(connection =>
        {
            using var command = connection.CreateCommand();
            command.CommandText = """
                WITH cycles AS (
                  SELECT provider_id, quota_key, coalesce(window_started_at, reset_at) AS cycle,
                         MIN(coalesce(window_started_at, timestamp)) AS start,
                         MAX(percentage_used) AS peak, MAX(timestamp) AS last_seen
                  FROM quota_snapshots
                  WHERE window_started_at IS NOT NULL OR reset_at IS NOT NULL
                  GROUP BY provider_id, quota_key, coalesce(window_started_at, reset_at)
                  HAVING count(reset_at) > 0 AND count(percentage_used) > 0)
                , windows AS (
                SELECT c.provider_id, c.quota_key, c.cycle, c.start, c.peak, c.last_seen,
                       (SELECT q.reset_at FROM quota_snapshots q
                        WHERE q.provider_id = c.provider_id AND q.quota_key = c.quota_key
                          AND coalesce(q.window_started_at, q.reset_at) = c.cycle
                          AND q.reset_at IS NOT NULL
                        ORDER BY q.timestamp DESC, q.id DESC LIMIT 1) AS end
                FROM cycles c)
                SELECT w.*,
                       EXISTS(SELECT 1 FROM quota_snapshots q
                              WHERE q.provider_id = w.provider_id AND q.quota_key = w.quota_key
                                AND q.timestamp > w.last_seen
                                AND coalesce(q.window_started_at, q.reset_at) != w.cycle
                                AND (q.window_started_at > w.start OR q.reset_at > w.end)) AS confirmed
                FROM windows w
                ORDER BY end
                """;
            using var reader = command.ExecuteReader();
            var cycles = new List<BurnlineCore.Quota.QuotaCycle>();
            while (reader.Read())
            {
                if (!providers.TryGetValue(reader.GetInt64(reader.GetOrdinal("provider_id")), out var provider))
                    continue;
                cycles.Add(new BurnlineCore.Quota.QuotaCycle(
                    provider, reader.GetString(reader.GetOrdinal("quota_key")),
                    reader.GetInt64(reader.GetOrdinal("start")), reader.GetInt64(reader.GetOrdinal("end")),
                    reader.GetDouble(reader.GetOrdinal("peak")),
                    reader.GetInt64(reader.GetOrdinal("confirmed")) != 0));
            }
            return (IReadOnlyList<BurnlineCore.Quota.QuotaCycle>)cycles;
        });
    }

    /// <summary>
    /// Records the latest observation of a banked reset, keyed by the
    /// provider's own id, so its status can move from held to consumed,
    /// expired, or unknown.
    /// </summary>
    public void Save(BurnlineCore.Quota.BankedReset reset)
    {
        database.Write((connection, transaction) =>
        {
            using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = """
                INSERT INTO banked_resets (
                  provider_id, source_reset_id, applies_to_quota_key, granted_at, expires_at,
                  consumed_at, status, source, observed_at)
                VALUES (@provider, @id, @applies, @granted, @expires, @consumed, @status, @source, @observed)
                ON CONFLICT (provider_id, source_reset_id) DO UPDATE SET
                  applies_to_quota_key = excluded.applies_to_quota_key,
                  granted_at = excluded.granted_at,
                  expires_at = excluded.expires_at,
                  consumed_at = excluded.consumed_at,
                  status = excluded.status,
                  source = excluded.source,
                  observed_at = excluded.observed_at
                """;
            AddParameters(command,
                ("@provider", database.ProviderId(reset.Provider)),
                ("@id", reset.SourceResetId),
                ("@applies", reset.AppliesToQuotaKey),
                ("@granted", reset.GrantedAtSeconds),
                ("@expires", reset.ExpiresAtSeconds),
                ("@consumed", reset.ConsumedAtSeconds),
                ("@status", reset.Status.ToColumn()),
                ("@source", reset.Source),
                ("@observed", reset.ObservedAtSeconds));
            command.ExecuteNonQuery();
        });
    }

    /// <summary>Every banked reset recorded for the provider, soonest expiry first.</summary>
    public IReadOnlyList<BurnlineCore.Quota.BankedReset> BankedResets(string provider)
    {
        long providerId = database.ProviderId(provider);
        return database.Read(connection =>
        {
            using var command = connection.CreateCommand();
            command.CommandText = """
                SELECT * FROM banked_resets WHERE provider_id = @provider
                ORDER BY expires_at IS NULL, expires_at, id
                """;
            AddParameters(command, ("@provider", (object?)providerId));
            using var reader = command.ExecuteReader();
            var resets = new List<BurnlineCore.Quota.BankedReset>();
            while (reader.Read())
            {
                resets.Add(new BurnlineCore.Quota.BankedReset(
                    provider, reader.GetString(reader.GetOrdinal("source_reset_id")),
                    OptionalString(reader, "applies_to_quota_key"),
                    OptionalLong(reader, "granted_at"), OptionalLong(reader, "expires_at"),
                    OptionalLong(reader, "consumed_at"),
                    BurnlineCore.Quota.BankedResetColumns.ParseStatus(reader.GetString(reader.GetOrdinal("status"))),
                    reader.GetString(reader.GetOrdinal("source")),
                    reader.GetInt64(reader.GetOrdinal("observed_at"))));
            }
            return (IReadOnlyList<BurnlineCore.Quota.BankedReset>)resets;
        });
    }

    /// <summary>
    /// Saves the explanation still awaited for this cycle. The before figure
    /// references history already recorded, rather than duplicating a
    /// sample and changing its weight in the burn-rate estimate.
    /// </summary>
    public void SavePending(BurnlineCore.Quota.PendingQuotaReset reset)
    {
        database.Write((connection, transaction) =>
        {
            long? beforeId = null;
            if (reset.Before is { } before)
            {
                using var lookup = connection.CreateCommand();
                lookup.Transaction = transaction;
                lookup.CommandText = """
                    SELECT id FROM quota_snapshots WHERE provider_id = @provider AND quota_key = @key AND timestamp <= @observed
                      AND percentage_used IS @percentage AND window_started_at IS @started AND reset_at IS @reset
                    ORDER BY timestamp DESC, id DESC LIMIT 1
                    """;
                AddParameters(lookup,
                    ("@provider", database.ProviderId(reset.Provider)),
                    ("@key", reset.Key),
                    ("@observed", (object?)before.ObservedAtSeconds),
                    ("@percentage", before.PercentageUsed),
                    ("@started", before.WindowStartedAtSeconds),
                    ("@reset", before.ResetAtSeconds));
                using var reader = lookup.ExecuteReader();
                if (reader.Read()) beforeId = reader.GetInt64(0);
            }
            using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = """
                INSERT INTO pending_quota_resets (provider_id, quota_key, cycle_token, seen_at, before_snapshot_id)
                VALUES (@provider, @key, @token, @seen, @before)
                ON CONFLICT (provider_id, quota_key) DO UPDATE SET
                  cycle_token = excluded.cycle_token, seen_at = excluded.seen_at,
                  before_snapshot_id = excluded.before_snapshot_id
                """;
            AddParameters(command,
                ("@provider", database.ProviderId(reset.Provider)),
                ("@key", reset.Key),
                ("@token", reset.CycleToken),
                ("@seen", (object?)reset.SeenAtSeconds),
                ("@before", beforeId));
            command.ExecuteNonQuery();
        });
    }

    public void RemovePending(string provider, string key)
    {
        long providerId = database.ProviderId(provider);
        database.Write((connection, transaction) =>
        {
            using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = "DELETE FROM pending_quota_resets WHERE provider_id = @provider AND quota_key = @key";
            AddParameters(command, ("@provider", (object?)providerId), ("@key", key));
            command.ExecuteNonQuery();
        });
    }

    /// <summary>Pending explanations are loaded but never announced until a fresh read.</summary>
    public IReadOnlyList<BurnlineCore.Quota.PendingQuotaReset> PendingResets(string provider)
    {
        long providerId = database.ProviderId(provider);
        return database.Read(connection =>
        {
            using var command = connection.CreateCommand();
            command.CommandText = """
                SELECT s.*, p.quota_key AS pending_key, p.cycle_token, p.seen_at
                FROM pending_quota_resets p LEFT JOIN quota_snapshots s ON s.id = p.before_snapshot_id
                WHERE p.provider_id = @provider ORDER BY p.quota_key
                """;
            AddParameters(command, ("@provider", (object?)providerId));
            using var reader = command.ExecuteReader();
            var pending = new List<BurnlineCore.Quota.PendingQuotaReset>();
            while (reader.Read())
            {
                var before = reader.IsDBNull(reader.GetOrdinal("id"))
                    ? null
                    : Snapshot(reader, provider);
                pending.Add(new BurnlineCore.Quota.PendingQuotaReset(
                    provider, reader.GetString(reader.GetOrdinal("pending_key")),
                    OptionalString(reader, "cycle_token"), before,
                    reader.GetInt64(reader.GetOrdinal("seen_at"))));
            }
            return (IReadOnlyList<BurnlineCore.Quota.PendingQuotaReset>)pending;
        });
    }

    private static BurnlineCore.Quota.QuotaSnapshot Snapshot(SqliteDataReader reader, string provider)
    {
        int GetOrdinal(string name) => reader.GetOrdinal(name);
        return new BurnlineCore.Quota.QuotaSnapshot(
            provider,
            reader.GetString(GetOrdinal("quota_key")),
            reader.GetString(GetOrdinal("quota_name")),
            BurnlineCore.Quota.QuotaColumns.ParseScope(reader.GetString(GetOrdinal("scope"))),
            reader.GetInt64(GetOrdinal("timestamp")),
            OptionalDouble(reader, "used"), OptionalDouble(reader, "remaining"),
            OptionalDouble(reader, "limit_value"), OptionalString(reader, "unit"),
            OptionalDouble(reader, "percentage_used"),
            OptionalLong(reader, "window_started_at"), OptionalLong(reader, "reset_at"),
            BurnlineCore.Quota.QuotaColumns.ParseStatus(reader.GetString(GetOrdinal("status"))),
            reader.GetString(GetOrdinal("source")));
    }

    private static double? OptionalDouble(SqliteDataReader reader, string column)
    {
        int ordinal = reader.GetOrdinal(column);
        return reader.IsDBNull(ordinal) ? null : reader.GetDouble(ordinal);
    }

    private static long? OptionalLong(SqliteDataReader reader, string column)
    {
        int ordinal = reader.GetOrdinal(column);
        return reader.IsDBNull(ordinal) ? null : reader.GetInt64(ordinal);
    }

    private static string? OptionalString(SqliteDataReader reader, string column)
    {
        int ordinal = reader.GetOrdinal(column);
        return reader.IsDBNull(ordinal) ? null : reader.GetString(ordinal);
    }

    private static void AddParameters(SqliteCommand command, params (string Name, object? Value)[] parameters)
    {
        foreach (var (name, value) in parameters)
        {
            command.Parameters.AddWithValue(name, value ?? DBNull.Value);
        }
    }
}
