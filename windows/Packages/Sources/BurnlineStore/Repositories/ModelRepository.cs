//
//  ModelRepository.cs
//  Burnline (Windows port)
//
//  Copyright (C) 2026 Challapalli Harshavardhan Reddy
//  Licensed under the GNU Affero General Public License v3. See LICENSE and NOTICE.
//

using BurnlineStore.Database;
using BurnlineStore.Manifests;
using Microsoft.Data.Sqlite;

namespace BurnlineStore.Repositories;

/// <summary>The models.kind column's spellings.</summary>
public enum ModelKind
{
    Model,
    NonModel,
}

public static class ModelKindExtensions
{
    public static string ColumnValue(this ModelKind kind) =>
        kind == ModelKind.NonModel ? "non_model" : "model";

    public static ModelKind ParseKind(string? column) =>
        column == "non_model" ? ModelKind.NonModel : ModelKind.Model;
}

/// <summary>What a raw model string turned out to be.</summary>
public sealed record ModelResolution(long? ModelId, ModelKind Kind);

/// <summary>Model resolution for one transaction. A name whose aliases carry
/// no time bounds resolves the same way at every instant, so it is looked up
/// once; a name with bounded aliases is resolved per event.</summary>
internal sealed class ModelResolver(long providerId, long now)
{
    private readonly Dictionary<string, ModelResolution> timeless = new();

    public ModelResolution Resolve(string? raw, long atSeconds, SqliteConnection connection, SqliteTransaction transaction)
    {
        if (raw is null)
            return ModelRepository.Resolve(connection, transaction, providerId, null, atSeconds, now);
        if (timeless.TryGetValue(raw, out var known))
            return known;

        var resolution = ModelRepository.Resolve(connection, transaction, providerId, raw, atSeconds, now);
        using (var bounded = new SqliteCommand(
                   """
                   SELECT EXISTS (SELECT 1 FROM model_aliases WHERE provider_id = $provider AND raw_model_name = $name
                                  AND (valid_from IS NOT NULL OR valid_until IS NOT NULL))
                   """,
                   connection, transaction))
        {
            bounded.Parameters.AddWithValue("$provider", providerId);
            bounded.Parameters.AddWithValue("$name", ModelRepository.PlainName(raw));
            if (Convert.ToInt64(bounded.ExecuteScalar()) == 0)
                timeless[raw] = resolution;
        }
        return resolution;
    }
}

/// <summary>Model identity: canonical models, time-bounded aliases, and
/// non-models.</summary>
public sealed class ModelRepository(BurnlineDatabase database)
{
    public ModelResolution Resolve(string providerKey, string? raw, long atSeconds) =>
        database.Write((connection, transaction) =>
            Resolve(connection, transaction, database.ProviderId(providerKey), raw, atSeconds, database.NowEpochSeconds));

    /// <summary>Brings the database in line with the bundled manifest. Adds
    /// and updates; never deletes, because events already point at these
    /// rows.</summary>
    public void Sync(ModelAliasManifest manifest)
    {
        var now = database.NowEpochSeconds;
        database.Write((connection, transaction) =>
        {
            foreach (var (key, entry) in manifest.Providers)
            {
                // A provider this database does not know is skipped, exactly
                // as the Mac skips a key its ProviderKey enum lacks.
                long providerId;
                try
                {
                    providerId = database.ProviderId(key);
                }
                catch (StoreException)
                {
                    continue;
                }
                foreach (var model in entry.Models)
                {
                    var modelId = UpsertModel(connection, transaction, providerId, model.Canonical, model.Display,
                                              model.Family, ModelKind.Model, now);
                    foreach (var alias in model.Aliases ?? [])
                        InsertAlias(connection, transaction, providerId, alias, modelId);
                }
                foreach (var name in entry.NonModels)
                    UpsertModel(connection, transaction, providerId, name, name, family: null, ModelKind.NonModel, now);
            }
            return 0;
        });
    }

    /// <summary>The schema's uniqueness constraint includes valid_from, and
    /// SQLite treats NULLs as distinct, so an open-ended alias is checked by
    /// hand. Re-syncing the same manifest must add nothing.</summary>
    private static void InsertAlias(SqliteConnection connection, SqliteTransaction transaction, long providerId,
                                     ModelAlias alias, long modelId)
    {
        using (var exists = new SqliteCommand(
                   """
                   SELECT EXISTS (SELECT 1 FROM model_aliases
                                  WHERE provider_id = $provider AND raw_model_name = $name AND valid_from IS $from)
                   """,
                   connection, transaction))
        {
            exists.Parameters.AddWithValue("$provider", providerId);
            exists.Parameters.AddWithValue("$name", alias.Raw);
            exists.Parameters.AddWithValue("$from", (object?)alias.ValidFromSeconds ?? DBNull.Value);
            if (Convert.ToInt64(exists.ExecuteScalar()) != 0)
                return;
        }
        using var insert = new SqliteCommand(
            """
            INSERT INTO model_aliases (provider_id, raw_model_name, model_id, valid_from, valid_until, source)
            VALUES ($provider, $name, $model, $from, $until, 'bundled')
            """,
            connection, transaction);
        insert.Parameters.AddWithValue("$provider", providerId);
        insert.Parameters.AddWithValue("$name", alias.Raw);
        insert.Parameters.AddWithValue("$model", modelId);
        insert.Parameters.AddWithValue("$from", (object?)alias.ValidFromSeconds ?? DBNull.Value);
        insert.Parameters.AddWithValue("$until", (object?)alias.ValidUntilSeconds ?? DBNull.Value);
        insert.ExecuteNonQuery();
    }

    /// <summary>Resolves inside a transaction the caller holds, so a batch of
    /// events and the models they create commit together.
    ///
    /// Order: an alias valid at <paramref name="atSeconds"/>, then the
    /// canonical name itself, then a new row. A value in angle brackets, such
    /// as a synthetic marker, is a non-model even before any manifest names
    /// it. Anything else unrecognised becomes a model with no price, kept
    /// visible rather than discarded.
    ///
    /// The raw value is first put in its plain form (see
    /// <see cref="PlainName"/>), so the spellings tools use for one model
    /// resolve together.</summary>
    internal static ModelResolution Resolve(SqliteConnection connection, SqliteTransaction transaction,
                                             long providerId, string? raw, long atSeconds, long now)
    {
        var name = raw is null ? "" : PlainName(raw);
        if (name.Length == 0)
            return new ModelResolution(null, ModelKind.Model);

        using (var alias = new SqliteCommand(
                   """
                   SELECT m.id, m.kind FROM model_aliases a JOIN models m ON m.id = a.model_id
                   WHERE a.provider_id = $provider AND a.raw_model_name = $name
                     AND (a.valid_from IS NULL OR a.valid_from <= $at)
                     AND (a.valid_until IS NULL OR $at < a.valid_until)
                   ORDER BY a.valid_from IS NULL, a.valid_from DESC
                   LIMIT 1
                   """,
                   connection, transaction))
        {
            alias.Parameters.AddWithValue("$provider", providerId);
            alias.Parameters.AddWithValue("$name", name);
            alias.Parameters.AddWithValue("$at", atSeconds);
            using var reader = alias.ExecuteReader();
            if (reader.Read())
                return new ModelResolution(reader.GetInt64(0), ModelKindExtensions.ParseKind(reader.GetString(1)));
        }

        using (var canonical = new SqliteCommand(
                   "SELECT id, kind FROM models WHERE provider_id = $provider AND canonical_name = $name",
                   connection, transaction))
        {
            canonical.Parameters.AddWithValue("$provider", providerId);
            canonical.Parameters.AddWithValue("$name", name);
            using var reader = canonical.ExecuteReader();
            if (reader.Read())
                return new ModelResolution(reader.GetInt64(0), ModelKindExtensions.ParseKind(reader.GetString(1)));
        }

        var kind = name.StartsWith('<') && name.EndsWith('>') ? ModelKind.NonModel : ModelKind.Model;
        var id = UpsertModel(connection, transaction, providerId, name, name, family: null, kind, now);
        return new ModelResolution(id, kind);
    }

    /// <summary>Lowercased and trimmed, without a routing prefix or a
    /// bracketed variant, which is the same model priced by its prompt
    /// length, so it is not a second model in breakdowns either.</summary>
    internal static string PlainName(string raw)
    {
        var name = raw.Trim().ToLowerInvariant();
        if (!name.StartsWith('<'))
        {
            var bracket = name.IndexOf('[');
            if (bracket >= 0)
                name = name[..bracket];
        }
        var slash = name.LastIndexOf('/');
        if (slash >= 0)
            name = name[(slash + 1)..];
        return name;
    }

    /// <summary>Adds the model or refreshes its display name, family and
    /// kind; never deletes, because events already point at these rows.</summary>
    internal static long UpsertModel(SqliteConnection connection, SqliteTransaction transaction, long providerId,
                                     string canonical, string display, string? family, ModelKind kind, long now)
    {
        using (var upsert = new SqliteCommand(
                   """
                   INSERT INTO models (provider_id, canonical_name, display_name, family, kind, created_at)
                   VALUES ($provider, $canonical, $display, $family, $kind, $now)
                   ON CONFLICT (provider_id, canonical_name) DO UPDATE SET
                     display_name = excluded.display_name,
                     family = coalesce(excluded.family, family),
                     kind = excluded.kind
                   """,
                   connection, transaction))
        {
            upsert.Parameters.AddWithValue("$provider", providerId);
            upsert.Parameters.AddWithValue("$canonical", canonical);
            upsert.Parameters.AddWithValue("$display", display);
            upsert.Parameters.AddWithValue("$family", (object?)family ?? DBNull.Value);
            upsert.Parameters.AddWithValue("$kind", kind.ColumnValue());
            upsert.Parameters.AddWithValue("$now", now);
            upsert.ExecuteNonQuery();
        }
        using var find = new SqliteCommand(
            "SELECT id FROM models WHERE provider_id = $provider AND canonical_name = $canonical",
            connection, transaction);
        find.Parameters.AddWithValue("$provider", providerId);
        find.Parameters.AddWithValue("$canonical", canonical);
        return Convert.ToInt64(find.ExecuteScalar());
    }
}
