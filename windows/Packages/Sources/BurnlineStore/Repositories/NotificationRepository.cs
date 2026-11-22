//
//  NotificationRepository.cs
//  Burnline (Windows port)
//
//  Copyright (C) 2026 Challapalli Harshavardhan Reddy
//  Licensed under the GNU Affero General Public License v3. See LICENSE and NOTICE.
//

using BurnlineCore.Models;
using BurnlineCore.Providers;
using BurnlineStore.Database;
using Microsoft.Data.Sqlite;

namespace BurnlineStore.Repositories;

/// <summary>
/// The alerts already sent, so none repeats at the next refresh or after a
/// restart.
/// </summary>
public sealed class NotificationRepository(BurnlineDatabase database)
{
    /// <summary>Records one alert as fired, whatever became of showing it.</summary>
    public void Record(AlertKey key, long firedAtSeconds)
    {
        database.Write((connection, transaction) =>
        {
            using var command = new SqliteCommand(
                """
                INSERT INTO notification_events (
                  provider_id, quota_key, notification_type, threshold, fired_at, cycle_token)
                VALUES ($provider, $quotaKey, $type, $threshold, $firedAt, $cycle)
                """,
                connection, transaction);
            command.Parameters.AddWithValue("$provider",
                key.Provider is null ? DBNull.Value : database.ProviderId(key.Provider));
            command.Parameters.AddWithValue("$quotaKey", (object?)key.QuotaKey ?? DBNull.Value);
            command.Parameters.AddWithValue("$type", key.Kind.ToColumn());
            command.Parameters.AddWithValue("$threshold", (object?)key.Threshold ?? DBNull.Value);
            command.Parameters.AddWithValue("$firedAt", firedAtSeconds);
            command.Parameters.AddWithValue("$cycle", (object?)key.CycleToken ?? DBNull.Value);
            command.ExecuteNonQuery();
        });
    }

    /// <summary>
    /// Every alert fired since <paramref name="sinceSeconds"/>. Older ones
    /// belong to windows, days and weeks long over, so they can never match
    /// again. A row this build cannot understand is skipped, never guessed.
    /// </summary>
    public HashSet<AlertKey> Fired(long sinceSeconds)
    {
        var providers = new Dictionary<long, string>();
        foreach (var key in new[] { ProviderKeys.ClaudeCode, ProviderKeys.Codex })
            providers[database.ProviderId(key)] = key;

        return database.Read(connection =>
        {
            using var command = new SqliteCommand(
                "SELECT provider_id, quota_key, notification_type, threshold, cycle_token " +
                "FROM notification_events WHERE fired_at >= $since",
                connection);
            command.Parameters.AddWithValue("$since", sinceSeconds);
            using var reader = command.ExecuteReader();
            var fired = new HashSet<AlertKey>();
            while (reader.Read())
            {
                var kind = AlertKindColumns.ParseKind(reader.IsDBNull(2) ? null : reader.GetString(2));
                if (kind is null) continue;
                if (reader.IsDBNull(4)) continue;
                string? provider = null;
                if (!reader.IsDBNull(0))
                {
                    var providerId = reader.GetInt64(0);
                    if (!providers.TryGetValue(providerId, out var providerKey)) continue;
                    provider = providerKey;
                }
                fired.Add(new AlertKey(
                    provider,
                    reader.IsDBNull(1) ? null : reader.GetString(1),
                    kind.Value,
                    reader.IsDBNull(3) ? null : reader.GetDouble(3),
                    reader.GetString(4)));
            }
            return fired;
        });
    }
}
