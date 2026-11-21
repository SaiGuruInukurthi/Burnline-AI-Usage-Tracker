//
//  PricingRepository.cs
//  Burnline (Windows port)
//
//  Copyright (C) 2026 Challapalli Harshavardhan Reddy
//  Licensed under the GNU Affero General Public License v3. See LICENSE and NOTICE.
//

using BurnlineCore.Models;
using BurnlineCore.Money;
using BurnlineCore.Pricing;
using BurnlineCore.Providers;
using BurnlineStore.Database;
using BurnlineStore.Ingestion;
using BurnlineStore.Manifests;
using Microsoft.Data.Sqlite;

namespace BurnlineStore.Repositories;

/// <summary>Where a newly added version applies: the events whose cost may
/// change.</summary>
public sealed record AffectedWindow(long ModelId, long FromSeconds, long? UntilSeconds);

/// <summary>The append-only pricing history. There is deliberately no update
/// or delete: a price change is a new version, so historical cost never
/// moves.</summary>
public sealed class PricingRepository(BurnlineDatabase database)
{
    /// <summary>Events re-priced per transaction when a new version arrives.</summary>
    private const int RepriceBatchSize = 5_000;

    /// <summary>Records a new version and returns it with its id.</summary>
    public PricingVersion Append(long modelId, long validFromSeconds, long? validUntilSeconds,
                                 ServiceTier serviceTier, long abovePromptTokens, TokenRates rates,
                                 string source, PricingConfidence confidence)
    {
        return database.Write((connection, transaction) =>
        {
            Insert(connection, transaction, modelId, validFromSeconds, validUntilSeconds, serviceTier,
                   abovePromptTokens, rates, source, confidence, database.NowEpochSeconds,
                   ignoreDuplicates: false, out var id);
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

    /// <summary>Adds every version of <paramref name="manifest"/> not
    /// already stored, and returns where the new ones apply. Loading the
    /// same manifest twice adds nothing. A manifest model the database has
    /// not seen is created, so its events, when they come, are priced on
    /// arrival. Each new version queues its own recalculation through the
    /// schema's insert trigger, so a crash before re-pricing is repaired at
    /// the next launch.</summary>
    public IReadOnlyList<AffectedWindow> Apply(PricingManifest manifest)
    {
        var now = database.NowEpochSeconds;
        return database.Write((connection, transaction) =>
        {
            var affected = new List<AffectedWindow>();
            var resolvers = new Dictionary<string, ModelResolver>();
            foreach (var entry in manifest.Versions)
            {
                if (entry.Provider is not (ProviderKeys.ClaudeCode or ProviderKeys.Codex))
                    continue;
                var providerId = database.ProviderId(entry.Provider);
                if (!resolvers.TryGetValue(entry.Provider, out var resolver))
                    resolvers[entry.Provider] = resolver = new ModelResolver(providerId, now);
                var from = entry.ValidFrom.ToUnixTimeSeconds();
                var resolution = resolver.Resolve(entry.Model, from, connection, transaction);
                if (resolution.ModelId is null || resolution.Kind != ModelKind.Model)
                    continue;
                var until = entry.ValidUntil?.ToUnixTimeSeconds();
                var rates = entry.TokenRates();
                if (Insert(connection, transaction, resolution.ModelId.Value, from, until,
                           entry.ParsedTier, entry.AbovePromptTokens ?? 0, rates, entry.Source,
                           PricingConfidenceExtensions.ParseConfidence(entry.Confidence), now,
                           ignoreDuplicates: true, out _))
                    affected.Add(new AffectedWindow(resolution.ModelId.Value, from, until));
            }
            return affected;
        });
    }

    /// <summary>Finishes recalculations queued with their pricing versions.
    /// The marker stays until every batch commits, so replay after a crash is
    /// harmless.</summary>
    public long RepricePending()
    {
        var pending = database.Read(connection =>
        {
            using var select = new SqliteCommand(
                """
                SELECT v.id, v.model_id, v.valid_from, v.valid_until
                FROM pending_repricing p JOIN pricing_versions v ON v.id = p.pricing_version_id
                ORDER BY v.id
                """,
                connection);
            var rows = new List<(long Id, AffectedWindow Window)>();
            using var reader = select.ExecuteReader();
            while (reader.Read())
            {
                long? until = reader.IsDBNull(3) ? null : reader.GetInt64(3);
                rows.Add((reader.GetInt64(0), new AffectedWindow(reader.GetInt64(1), reader.GetInt64(2), until)));
            }
            return rows;
        });

        long changed = 0;
        foreach (var (id, window) in pending)
        {
            changed += Reprice([window]);
            database.Write((connection, transaction) =>
            {
                using var remove = new SqliteCommand(
                    "DELETE FROM pending_repricing WHERE pricing_version_id = $id", connection, transaction);
                remove.Parameters.AddWithValue("$id", id);
                remove.ExecuteNonQuery();
            });
        }
        return changed;
    }

    /// <summary>Re-prices the events in <paramref name="windows"/> against
    /// the full history, so only what a new version could change is touched,
    /// and always at the rates of the event's own time, never today's.
    /// Events before the compaction boundary are never re-priced: compacted
    /// time keeps the cost it had.</summary>
    public long Reprice(IReadOnlyList<AffectedWindow> windows)
    {
        long changed = 0;
        foreach (var window in windows)
        {
            // Ids are positive, so (from, 0) precedes every event in the window.
            var cursorTimestamp = window.FromSeconds;
            var cursorId = 0L;
            while (true)
            {
                var (count, last) = database.Write((connection, transaction) =>
                    RepriceBatch(window, cursorTimestamp, cursorId, connection, transaction));
                changed += count;
                if (last is null)
                    break;
                (cursorTimestamp, cursorId) = last.Value;
            }
        }
        return changed;
    }

    /// <summary>Re-prices every event, for recalculating after a repair.</summary>
    public long RepriceAll()
    {
        var models = database.Read(connection =>
        {
            using var select = new SqliteCommand(
                "SELECT DISTINCT model_id FROM usage_events WHERE model_id IS NOT NULL", connection);
            var ids = new List<long>();
            using var reader = select.ExecuteReader();
            while (reader.Read())
                ids.Add(reader.GetInt64(0));
            return ids;
        });
        return Reprice(models.Select(id => new AffectedWindow(id, long.MinValue, null)).ToList());
    }

    /// <summary>One batch of a window's events, in (timestamp, id) order
    /// after the cursor. Walking the timestamp order keeps a narrow window,
    /// such as a price change from today, from scanning the whole
    /// table.</summary>
    private static (long Count, (long Timestamp, long Id)? Last) RepriceBatch(
        AffectedWindow window, long cursorTimestamp, long cursorId,
        SqliteConnection connection, SqliteTransaction transaction)
    {
        using var select = new SqliteCommand(
            """
            SELECT e.id, e.timestamp, e.input_tokens, e.cached_input_tokens, e.cache_write_tokens,
                   e.cache_write_1h_tokens, e.output_tokens, e.reasoning_tokens, e.service_tier,
                   p.key AS provider_key
            FROM usage_events e JOIN providers p ON p.id = e.provider_id
            WHERE (e.timestamp, e.id) > ($ts, $id) AND e.timestamp < $until AND e.model_id = $model
              AND e.timestamp >= (SELECT compacted_before FROM compaction)
            ORDER BY e.timestamp, e.id
            LIMIT $limit
            """,
            connection, transaction);
        select.Parameters.AddWithValue("$ts", cursorTimestamp);
        select.Parameters.AddWithValue("$id", cursorId);
        select.Parameters.AddWithValue("$until", window.UntilSeconds ?? long.MaxValue);
        select.Parameters.AddWithValue("$model", window.ModelId);
        select.Parameters.AddWithValue("$limit", RepriceBatchSize);

        var rows = new List<(long Id, long Timestamp, long Input, long CachedInput, long CacheWrite,
                             long CacheWriteOneHour, long Output, long Reasoning, string? Tier, string ProviderKey)>();
        using (var reader = select.ExecuteReader())
        {
            while (reader.Read())
                rows.Add((reader.GetInt64(0), reader.GetInt64(1), reader.GetInt64(2), reader.GetInt64(3),
                          reader.GetInt64(4), reader.GetInt64(5), reader.GetInt64(6), reader.GetInt64(7),
                          reader.IsDBNull(8) ? null : reader.GetString(8), reader.GetString(9)));
        }
        if (rows.Count == 0)
            return (0, null);

        var versions = Versions(connection, transaction, window.ModelId);
        TokenRates? RatesOf(long id) => versions.FirstOrDefault(version => version.Id == id)?.Rates;
        using var update = new SqliteCommand(
            """
            UPDATE usage_events SET pricing_version_id = $version, cost_nanos = $cost,
                                    pricing_confidence = $confidence, cache_savings_nanos = $savings
            WHERE id = $id
            """,
            connection, transaction);
        update.Parameters.Add("$version", SqliteType.Integer);
        update.Parameters.Add("$cost", SqliteType.Integer);
        update.Parameters.Add("$confidence", SqliteType.Text);
        update.Parameters.Add("$savings", SqliteType.Integer);
        update.Parameters.Add("$id", SqliteType.Integer);
        foreach (var row in rows)
        {
            var tokens = new TokenCounts(row.Input, row.CachedInput, row.CacheWrite, row.CacheWriteOneHour,
                                         row.Output, row.Reasoning);
            var tier = ServiceTierExtensions.FromRecorded(row.Tier, row.ProviderKey);
            var cost = Pricer.Price(tokens, tier, row.Timestamp, versions);
            var columns = new PricingColumns(cost, tokens, RatesOf);
            update.Parameters["$version"].Value = (object?)columns.VersionId ?? DBNull.Value;
            update.Parameters["$cost"].Value = (object?)columns.CostNanos ?? DBNull.Value;
            update.Parameters["$confidence"].Value = (object?)columns.Confidence ?? DBNull.Value;
            update.Parameters["$savings"].Value = (object?)columns.CacheSavingsNanos ?? DBNull.Value;
            update.Parameters["$id"].Value = row.Id;
            update.ExecuteNonQuery();
        }
        return (rows.Count, (rows[^1].Timestamp, rows[^1].Id));
    }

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

    /// <summary>Inserts a version; with <paramref name="ignoreDuplicates"/>,
    /// returns false rather than failing when the same version from the same
    /// source is already stored.</summary>
    private static bool Insert(SqliteConnection connection, SqliteTransaction transaction, long modelId,
                               long validFromSeconds, long? validUntilSeconds, ServiceTier serviceTier,
                               long abovePromptTokens, TokenRates rates, string source,
                               PricingConfidence confidence, long createdAtSeconds, bool ignoreDuplicates,
                               out long id)
    {
        using (var insert = new SqliteCommand(
                   $$"""
                    INSERT {{(ignoreDuplicates ? "OR IGNORE " : "")}}INTO pricing_versions (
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
            if (insert.ExecuteNonQuery() == 0)
            {
                id = 0;
                return false;
            }
        }
        using var find = new SqliteCommand("SELECT last_insert_rowid()", connection, transaction);
        id = Convert.ToInt64(find.ExecuteScalar());
        return true;
    }
}
