//
//  UsageRepository.cs
//  Burnline (Windows port)
//
//  Copyright (C) 2026 Challapalli Harshavardhan Reddy
//  Licensed under the GNU Affero General Public License v3. See LICENSE and NOTICE.
//

using BurnlineCore.Money;
using BurnlineCore.Usage;
using BurnlineStore.Database;
using BurnlineStore.Schema;
using Microsoft.Data.Sqlite;

namespace BurnlineStore.Usage;

/// <summary>
/// Reads usage events out of the store. The range is half-open — an event
/// at the range's end belongs to the next range — and events come back in
/// timestamp then id order, so grouping and re-reading are stable. A cost
/// the database never priced comes back null, never zero. A database from
/// a newer schema is refused here as well as at migration time (EC-D6):
/// no reader partially opens a future file.
/// </summary>
public sealed class UsageRepository(string databasePath, int understoodSchemaVersion)
{
    public UsageRepository(string databasePath)
        : this(databasePath, SchemaBundle.LatestVersion)
    {
    }

    public IReadOnlyList<UsageEvent> ReadEvents(long fromUtcSeconds, long toUtcSeconds, string? providerKey = null)
    {
        using var connection = BurnlineConnection.Open(databasePath, creating: false);
        var version = Convert.ToInt32(Scalar(connection, "PRAGMA user_version"));
        if (version > understoodSchemaVersion)
            throw new SchemaTooNewException(version, understoodSchemaVersion);
        if (version == 0)
            throw new SchemaException(
                $"the database at '{databasePath}' has no Burnline schema; the schema runner migrates it first");

        var providerId = (long?)null;
        if (providerKey is not null)
        {
            using (var lookup = new SqliteCommand(
                       "SELECT id FROM providers WHERE key = $key", connection))
            {
                lookup.Parameters.AddWithValue("$key", providerKey);
                var found = lookup.ExecuteScalar();
                if (found is null or DBNull)
                    throw new ArgumentException($"no provider '{providerKey}' exists in this database", nameof(providerKey));
                providerId = Convert.ToInt64(found);
            }
        }

        using var command = new SqliteCommand(
            """
            SELECT e.id, p.key, e.provider_id, e.model_id, e.session_id, e.project_id,
                   e.timestamp, e.input_tokens, e.cached_input_tokens, e.cache_write_tokens,
                   e.cache_write_1h_tokens, e.output_tokens, e.reasoning_tokens, e.service_tier,
                   e.pricing_version_id, e.cost_nanos, e.pricing_confidence, e.cache_savings_nanos,
                   e.source_file_id, e.source_event_id, e.source_schema_version, e.source_offset
            FROM usage_events e
            JOIN providers p ON p.id = e.provider_id
            WHERE e.timestamp >= $from AND e.timestamp < $to
              AND ($provider IS NULL OR e.provider_id = $provider)
            ORDER BY e.timestamp, e.id
            """,
            connection);
        command.Parameters.AddWithValue("$from", fromUtcSeconds);
        command.Parameters.AddWithValue("$to", toUtcSeconds);
        command.Parameters.Add("$provider", SqliteType.Integer).Value = (object?)providerId ?? DBNull.Value;

        var events = new List<UsageEvent>();
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            events.Add(new UsageEvent(
                reader.GetInt64(0),
                reader.GetString(1),
                reader.GetInt64(2),
                NullableLong(reader, 3),
                NullableLong(reader, 4),
                NullableLong(reader, 5),
                reader.GetInt64(6),
                reader.GetInt64(7),
                reader.GetInt64(8),
                reader.GetInt64(9),
                reader.GetInt64(10),
                reader.GetInt64(11),
                reader.GetInt64(12),
                reader.IsDBNull(13) ? null : reader.GetString(13),
                NullableLong(reader, 14),
                NullableNanodollars(reader, 15),
                reader.IsDBNull(16) ? null : reader.GetString(16),
                NullableNanodollars(reader, 17),
                reader.GetInt64(18),
                reader.GetString(19),
                reader.IsDBNull(20) ? null : reader.GetString(20),
                NullableLong(reader, 21)));
        }
        return events;
    }

    private static long? NullableLong(SqliteDataReader reader, int ordinal) =>
        reader.IsDBNull(ordinal) ? null : reader.GetInt64(ordinal);

    private static Nanodollars? NullableNanodollars(SqliteDataReader reader, int ordinal) =>
        reader.IsDBNull(ordinal) ? null : new Nanodollars(reader.GetInt64(ordinal));

    private static object? Scalar(SqliteConnection connection, string sql) =>
        new SqliteCommand(sql, connection).ExecuteScalar();
}
