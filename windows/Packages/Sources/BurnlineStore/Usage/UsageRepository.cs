//
//  UsageRepository.cs
//  Burnline (Windows port)
//
//  Copyright (C) 2026 Challapalli Harshavardhan Reddy
//  Licensed under the GNU Affero General Public License v3. See LICENSE and NOTICE.
//

using BurnlineCore.Money;
using BurnlineCore.Pricing;
using BurnlineCore.Usage;
using BurnlineStore.Database;
using BurnlineStore.Ingestion;
using BurnlineStore.Repositories;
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

    /// <summary>
    /// Inserts <paramref name="events"/> inside the transaction the caller
    /// holds, and returns how many rows were added or completed.
    ///
    /// Deduplication is on (provider, source event id), which is what makes
    /// re-reading a file safe. A repeat replaces the stored event only when
    /// it is more complete: providers write streaming snapshots of one
    /// response, and the later snapshot carries the final output count.
    /// Order does not matter, so the most complete snapshot always wins.
    ///
    /// An event from compacted history is skipped here as well as in the
    /// batch's admission pass, because this insert also serves callers that
    /// have not judged: history that old lives only in the rollups, and an
    /// event from it would be counted twice.
    /// </summary>
    internal static int Insert(BurnlineDatabase database, SqliteConnection connection,
                               SqliteTransaction transaction, IReadOnlyList<EventInsert> events,
                               long createdAtSeconds)
    {
        using var statement = new SqliteCommand(
            """
            INSERT INTO usage_events (
              provider_id, model_id, session_id, project_id, timestamp,
              input_tokens, cached_input_tokens, cache_write_tokens, cache_write_1h_tokens,
              output_tokens, reasoning_tokens, service_tier,
              pricing_version_id, cost_nanos, pricing_confidence,
              source_file_id, source_event_id, source_schema_version, source_offset,
              created_at, cache_savings_nanos)
            VALUES ($provider, $model, $session, $project, $at,
                    $input, $cached, $write, $write1h, $output, $reasoning, $tier,
                    $version, $cost, $confidence,
                    $file, $event, $schema, $offset, $created, $savings)
            ON CONFLICT (provider_id, source_event_id) DO UPDATE SET
              model_id = excluded.model_id,
              session_id = excluded.session_id,
              project_id = excluded.project_id,
              timestamp = excluded.timestamp,
              input_tokens = excluded.input_tokens,
              cached_input_tokens = excluded.cached_input_tokens,
              cache_write_tokens = excluded.cache_write_tokens,
              cache_write_1h_tokens = excluded.cache_write_1h_tokens,
              output_tokens = excluded.output_tokens,
              reasoning_tokens = excluded.reasoning_tokens,
              service_tier = excluded.service_tier,
              pricing_version_id = excluded.pricing_version_id,
              cost_nanos = excluded.cost_nanos,
              pricing_confidence = excluded.pricing_confidence,
              cache_savings_nanos = excluded.cache_savings_nanos,
              source_file_id = excluded.source_file_id,
              source_schema_version = excluded.source_schema_version,
              source_offset = excluded.source_offset
            WHERE excluded.output_tokens > usage_events.output_tokens
               OR (excluded.output_tokens = usage_events.output_tokens
                   AND excluded.input_tokens + excluded.cached_input_tokens + excluded.cache_write_tokens
                     > usage_events.input_tokens + usage_events.cached_input_tokens
                       + usage_events.cache_write_tokens)
            """,
            connection, transaction);

        var sourceFiles = new SourceFiles();
        var rates = new Dictionary<long, TokenRates?>();
        var late = new LateHistory(connection, transaction);
        var changed = 0;

        // The statement is prepared once and its parameters re-bound per
        // event, the prepared-statement reuse a batch import lives on.
        var parameters = new Dictionary<string, SqliteParameter>();
        foreach (var name in Names)
        {
            var parameter = statement.CreateParameter();
            parameter.ParameterName = name;
            statement.Parameters.Add(parameter);
            parameters[name] = parameter;
        }

        foreach (var @event in events)
        {
            if (!late.Accepts(@event.TimestampSeconds, @event.ProviderId))
                continue;
            if (@event.Cost.IsPriced && !rates.ContainsKey(@event.Cost.PricingVersionId))
            {
                rates[@event.Cost.PricingVersionId] =
                    PricingRepository.RatesOfVersion(connection, transaction, @event.Cost.PricingVersionId);
            }
            var pricing = new PricingColumns(@event.Cost, @event.Tokens,
                id => rates.TryGetValue(id, out var versionRates) ? versionRates : null);
            var sourceFileId = sourceFiles.Id(connection, transaction, @event.ProviderId,
                                             @event.SourceType, @event.File);

            parameters["$provider"].Value = @event.ProviderId;
            parameters["$model"].Value = Box(@event.ModelId);
            parameters["$session"].Value = @event.SessionId;
            parameters["$project"].Value = Box(@event.ProjectId);
            parameters["$at"].Value = @event.TimestampSeconds;
            parameters["$input"].Value = @event.Tokens.Input;
            parameters["$cached"].Value = @event.Tokens.CachedInput;
            parameters["$write"].Value = @event.Tokens.CacheWrite;
            parameters["$write1h"].Value = @event.Tokens.CacheWriteOneHour;
            parameters["$output"].Value = @event.Tokens.Output;
            parameters["$reasoning"].Value = @event.Tokens.Reasoning;
            parameters["$tier"].Value = Box(@event.ServiceTier);
            parameters["$version"].Value = Box(pricing.VersionId);
            parameters["$cost"].Value = Box(pricing.CostNanos);
            parameters["$confidence"].Value = Box(pricing.Confidence);
            parameters["$file"].Value = sourceFileId;
            parameters["$event"].Value = @event.EventId;
            parameters["$schema"].Value = Box(@event.SchemaVersion);
            parameters["$offset"].Value = Box(@event.Offset);
            parameters["$created"].Value = createdAtSeconds;
            parameters["$savings"].Value = Box(pricing.CacheSavingsNanos);
            changed += statement.ExecuteNonQuery();
        }
        return changed;
    }

    private static readonly string[] Names =
    [
        "$provider", "$model", "$session", "$project", "$at", "$input", "$cached", "$write", "$write1h",
        "$output", "$reasoning", "$tier", "$version", "$cost", "$confidence", "$file", "$event",
        "$schema", "$offset", "$created", "$savings",
    ];

    private static object Box(object? value) => value ?? DBNull.Value;


    private static Nanodollars? NullableNanodollars(SqliteDataReader reader, int ordinal) =>
        reader.IsDBNull(ordinal) ? null : new Nanodollars(reader.GetInt64(ordinal));

    private static object? Scalar(SqliteConnection connection, string sql) =>
        new SqliteCommand(sql, connection).ExecuteScalar();
}
