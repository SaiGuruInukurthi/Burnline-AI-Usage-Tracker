//
//  ModelSyncTests.cs
//  Burnline (Windows port)
//
//  Copyright (C) 2026 Challapalli Harshavardhan Reddy
//  Licensed under the GNU Affero General Public License v3. See LICENSE and NOTICE.
//

using BurnlineStore.Database;
using BurnlineStore.Manifests;
using BurnlineStore.Repositories;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Time.Testing;
using Xunit;

namespace BurnlineStoreTests.Repositories;

public sealed class ModelSyncTests : IDisposable
{
    /// <summary>The alias's valid-from bound; the event time in every
    /// resolution test below is measured from it.</summary>
    private const long ValidFrom = 1_780_272_000L;

    private static readonly DateTimeOffset OpenedAt = new(2026, 11, 21, 12, 0, 0, TimeSpan.Zero);

    private readonly TestDirectory scratch = new();

    private BurnlineDatabase OpenDatabase() =>
        BurnlineDatabase.Open(Path.Combine(scratch.Root, "burnline.sqlite"),
                             new FakeTimeProvider(OpenedAt));

    private ModelAliasManifest ManifestWithAlias()
    {
        var path = Path.Combine(scratch.Root, "aliases.json");
        File.WriteAllText(path, $$"""
            {
              "schemaVersion": 1,
              "providers": {
                "codex": {
                  "models": [
                    {
                      "canonical": "gpt-5.5", "display": "GPT-5.5", "family": "gpt",
                      "aliases": [
                        {"raw": "gpt-5.5-2026-06", "validFrom": "2026-06-01T00:00:00Z"},
                        {"raw": "gpt-5.5-current"}
                      ]
                    }
                  ],
                  "nonModels": ["codex-auto-review"]
                },
                "unknown-provider": {"models": [], "nonModels": []}
              }
            }
            """);
        return ModelAliasManifest.Load(path);
    }

    private static long Scalar(BurnlineDatabase database, string sql, params (string Name, object? Value)[] args)
    {
        return Convert.ToInt64(database.Read(connection =>
        {
            using var command = new SqliteCommand(sql, connection);
            foreach (var (name, value) in args)
                command.Parameters.AddWithValue(name, value ?? DBNull.Value);
            return command.ExecuteScalar();
        }));
    }

    [Fact(DisplayName = "Sync adds models, aliases and non-models, and never deletes")]
    public void SyncAddsModelsAliasesAndNonModelsAndNeverDeletes()
    {
        using var database = OpenDatabase();
        database.Models.Sync(ManifestWithAlias());

        Assert.Equal(1, Scalar(database, "SELECT COUNT(*) FROM models WHERE canonical_name = 'gpt-5.5'"));
        Assert.Equal(1, Scalar(database, "SELECT COUNT(*) FROM models WHERE canonical_name = 'codex-auto-review'"));
        Assert.Equal("non_model",
            database.Read(connection => new SqliteCommand(
                "SELECT kind FROM models WHERE canonical_name = 'codex-auto-review'", connection)
                .ExecuteScalar() as string));
        Assert.Equal("GPT-5.5",
            database.Read(connection => new SqliteCommand(
                "SELECT display_name FROM models WHERE canonical_name = 'gpt-5.5'", connection)
                .ExecuteScalar() as string));
        Assert.Equal(2, Scalar(database, "SELECT COUNT(*) FROM model_aliases WHERE raw_model_name LIKE 'gpt-5.5-%'"));
        Assert.Equal(ValidFrom, Scalar(database,
            "SELECT valid_from FROM model_aliases WHERE raw_model_name = 'gpt-5.5-2026-06'"));
        Assert.Equal("bundled", database.Read(connection =>
            new SqliteCommand("SELECT source FROM model_aliases LIMIT 1", connection).ExecuteScalar() as string));

        // A provider this database does not know is skipped, not an error.
        Assert.Equal(0, Scalar(database, "SELECT COUNT(*) FROM providers WHERE key = 'unknown-provider'"));

        // Re-syncing adds nothing: the open-ended alias is checked by hand
        // because SQLite treats NULLs as distinct.
        database.Models.Sync(ManifestWithAlias());
        Assert.Equal(2, Scalar(database, "SELECT COUNT(*) FROM models"));
        Assert.Equal(2, Scalar(database, "SELECT COUNT(*) FROM model_aliases"));
    }

    [Fact(DisplayName = "A manifest alias resolves the raw name to the canonical model inside its bounds")]
    public void AManifestAliasResolvesTheRawNameToTheCanonicalModelInsideItsBounds()
    {
        using var database = OpenDatabase();
        database.Models.Sync(ManifestWithAlias());

        // The alias is valid from June 2026, so an event at that time resolves
        // through it to the canonical model.
        var at = ValidFrom + 500;
        var resolution = database.Models.Resolve("codex", "gpt-5.5-2026-06", at);
        Assert.NotNull(resolution.ModelId);
        Assert.Equal(Scalar(database, "SELECT id FROM models WHERE canonical_name = 'gpt-5.5'"), resolution.ModelId);
        Assert.Equal(BurnlineStore.Repositories.ModelKind.Model, resolution.Kind);

        // Before the alias's time the raw name is unrecognised: it becomes its
        // own model, kept visible rather than discarded.
        var early = database.Models.Resolve("codex", "gpt-5.5-2026-06", ValidFrom - 1);
        Assert.NotNull(early.ModelId);
        Assert.NotEqual(resolution.ModelId, early.ModelId);

        // The open-ended alias has no bounds, so it resolves at any time.
        var current = database.Models.Resolve("codex", "gpt-5.5-current", 100);
        Assert.Equal(resolution.ModelId, current.ModelId);
    }

    [Fact(DisplayName = "The shipped manifest syncs into a fresh store")]
    public void TheShippedManifestSyncsIntoAFreshStore()
    {
        using var database = OpenDatabase();
        var before = Scalar(database, "SELECT COUNT(*) FROM model_aliases");
        database.Models.Sync(ModelAliasManifest.Load(
            Path.Combine(RepoPaths.Root(), "shared", "pricing", "model_aliases.json")));
        var after = Scalar(database, "SELECT COUNT(*) FROM model_aliases");

        Assert.Equal(0, before);
        Assert.True(after > 0, "the shipped manifest carries aliases");

        // And a second sync of the same file adds nothing at all.
        database.Models.Sync(ModelAliasManifest.Load(
            Path.Combine(RepoPaths.Root(), "shared", "pricing", "model_aliases.json")));
        Assert.Equal(after, Scalar(database, "SELECT COUNT(*) FROM model_aliases"));
    }

    public void Dispose() => scratch.Dispose();
}
