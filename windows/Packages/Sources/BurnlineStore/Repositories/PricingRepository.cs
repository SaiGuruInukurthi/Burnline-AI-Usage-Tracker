//
//  PricingRepository.cs
//  Burnline (Windows port)
//
//  Copyright (C) 2026 Challapalli Harshavardhan Reddy
//  Licensed under the GNU Affero General Public License v3. See LICENSE and NOTICE.
//

using BurnlineCore.Money;
using BurnlineCore.Pricing;
using BurnlineStore.Database;
using Microsoft.Data.Sqlite;

namespace BurnlineStore.Repositories;

/// <summary>The append-only pricing history. There is deliberately no update
/// or delete: a price change is a new version, so historical cost never
/// moves.</summary>
public sealed class PricingRepository(BurnlineDatabase database)
{
    /// <summary>Records a new version and returns it with its id.</summary>
    public PricingVersion Append(long modelId, long validFromSeconds, long? validUntilSeconds,
                                 ServiceTier serviceTier, long abovePromptTokens, TokenRates rates,
                                 string source, PricingConfidence confidence)
    {
        return database.Write((connection, transaction) =>
        {
            Insert(connection, transaction, modelId, validFromSeconds, validUntilSeconds, serviceTier,
                   abovePromptTokens, rates, source, confidence, database.NowEpochSeconds,
                   out var id);
            return new PricingVersion(id, modelId, validFromSeconds, validUntilSeconds, serviceTier,
                                      abovePromptTokens, rates, source, confidence);
        });
    }

    /// <summary>How many versions are stored, all models and sources.</summary>
    public long Count() =>
        database.Read(connection =>
        {
            using var count = new SqliteCommand("SELECT COUNT(*) FROM pricing_versions", connection);
            return Convert.ToInt64(count.ExecuteScalar());
        });

    /// <summary>Every version of <paramref name="modelId"/>, the input to
    /// <see cref="Pricer"/>.</summary>
    internal static IReadOnlyList<PricingVersion> Versions(SqliteConnection connection, SqliteTransaction transaction,
                                                           long modelId)
    {
        using var select = new SqliteCommand(
            """
            SELECT id, model_id, valid_from, valid_until, service_tier, above_prompt_tokens,
                   input_nanos_per_mtok, cached_input_nanos_per_mtok, cache_write_nanos_per_mtok,
                   cache_write_1h_nanos_per_mtok, output_nanos_per_mtok, reasoning_nanos_per_mtok,
                   source, confidence
            FROM pricing_versions WHERE model_id = $model
            """,
            connection, transaction);
        select.Parameters.AddWithValue("$model", modelId);

        var versions = new List<PricingVersion>();
        using var reader = select.ExecuteReader();
        while (reader.Read())
            versions.Add(new PricingVersion(
                reader.GetInt64(0), reader.GetInt64(1), reader.GetInt64(2),
                reader.IsDBNull(3) ? null : reader.GetInt64(3),
                ServiceTierExtensions.ParseTier(reader.GetString(4)),
                reader.GetInt64(5),
                Rates(reader, 6),
                reader.GetString(12),
                PricingConfidenceExtensions.ParseConfidence(reader.GetString(13))));
        return versions;
    }

    /// <summary>The rates of version <paramref name="id"/>, or null when there
    /// is no such version.</summary>
    internal static TokenRates? RatesOfVersion(SqliteConnection connection, SqliteTransaction transaction, long id)
    {
        using var select = new SqliteCommand(
            """
            SELECT input_nanos_per_mtok, cached_input_nanos_per_mtok, cache_write_nanos_per_mtok,
                   cache_write_1h_nanos_per_mtok, output_nanos_per_mtok, reasoning_nanos_per_mtok
            FROM pricing_versions WHERE id = $id
            """,
            connection, transaction);
        select.Parameters.AddWithValue("$id", id);
        using var reader = select.ExecuteReader();
        return reader.Read() ? Rates(reader, 0) : null;
    }

    /// <summary>The rates, from a reader positioned at
    /// <paramref name="column"/> holding the six rate columns.</summary>
    private static TokenRates Rates(SqliteDataReader reader, int column) =>
        new(Rate(reader, column), Rate(reader, column + 1), Rate(reader, column + 2),
            Rate(reader, column + 3), Rate(reader, column + 4), Rate(reader, column + 5));

    private static Nanodollars? Rate(SqliteDataReader reader, int column) =>
        reader.IsDBNull(column) ? null : new Nanodollars(reader.GetInt64(column));

    private static void Insert(SqliteConnection connection, SqliteTransaction transaction, long modelId,
                               long validFromSeconds, long? validUntilSeconds, ServiceTier serviceTier,
                               long abovePromptTokens, TokenRates rates, string source,
                               PricingConfidence confidence, long createdAtSeconds, out long id)
    {
        using (var insert = new SqliteCommand(
                   """
                   INSERT INTO pricing_versions (
                     model_id, valid_from, valid_until, service_tier, above_prompt_tokens,
                     input_nanos_per_mtok, cached_input_nanos_per_mtok, cache_write_nanos_per_mtok,
                     cache_write_1h_nanos_per_mtok, output_nanos_per_mtok, reasoning_nanos_per_mtok,
                     source, confidence, created_at)
                   VALUES ($model, $from, $until, $tier, $band, $input, $cached, $write, $write1h,
                           $output, $reasoning, $source, $confidence, $now)
                   """,
                   connection, transaction))
        {
            insert.Parameters.AddWithValue("$model", modelId);
            insert.Parameters.AddWithValue("$from", validFromSeconds);
            insert.Parameters.AddWithValue("$until", (object?)validUntilSeconds ?? DBNull.Value);
            insert.Parameters.AddWithValue("$tier", serviceTier.ColumnValue());
            insert.Parameters.AddWithValue("$band", abovePromptTokens);
            insert.Parameters.AddWithValue("$input", (object?)rates.Input?.Value ?? DBNull.Value);
            insert.Parameters.AddWithValue("$cached", (object?)rates.CachedInput?.Value ?? DBNull.Value);
            insert.Parameters.AddWithValue("$write", (object?)rates.CacheWrite?.Value ?? DBNull.Value);
            insert.Parameters.AddWithValue("$write1h", (object?)rates.CacheWriteOneHour?.Value ?? DBNull.Value);
            insert.Parameters.AddWithValue("$output", (object?)rates.Output?.Value ?? DBNull.Value);
            insert.Parameters.AddWithValue("$reasoning", (object?)rates.Reasoning?.Value ?? DBNull.Value);
            insert.Parameters.AddWithValue("$source", source);
            insert.Parameters.AddWithValue("$confidence", confidence.ColumnValue());
            insert.Parameters.AddWithValue("$now", createdAtSeconds);
            insert.ExecuteNonQuery();
        }
        using var find = new SqliteCommand("SELECT last_insert_rowid()", connection, transaction);
        id = Convert.ToInt64(find.ExecuteScalar());
    }
}
