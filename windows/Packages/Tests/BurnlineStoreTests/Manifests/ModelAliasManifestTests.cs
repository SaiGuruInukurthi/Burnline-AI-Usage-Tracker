//
//  ModelAliasManifestTests.cs
//  Burnline (Windows port)
//
//  Copyright (C) 2026 Challapalli Harshavardhan Reddy
//  Licensed under the GNU Affero General Public License v3. See LICENSE and NOTICE.
//

using BurnlineStore.Manifests;
using Xunit;

namespace BurnlineStoreTests.Manifests;

public sealed class ModelAliasManifestTests : IDisposable
{
    private readonly TestDirectory scratch = new();

    [Fact(DisplayName = "A missing file says so, naming the path")]
    public void AMissingFileSaysSoNamingThePath()
    {
        var path = Path.Combine(scratch.Root, "absent.json");
        var error = Assert.Throws<ModelAliasManifestException>(() => ModelAliasManifest.Load(path));
        Assert.Equal(ModelAliasManifestErrorKind.Missing, error.Kind);
        Assert.StartsWith($"missing: {path}", error.Message);
    }

    [Fact(DisplayName = "A file that is not JSON is refused as unreadable")]
    public void AFileThatIsNotJsonIsRefusedAsUnreadable()
    {
        var path = Path.Combine(scratch.Root, "broken.json");
        File.WriteAllText(path, "not json at all");
        var error = Assert.Throws<ModelAliasManifestException>(() => ModelAliasManifest.Load(path));
        Assert.Equal(ModelAliasManifestErrorKind.Malformed, error.Kind);
    }

    [Fact(DisplayName = "A schema version from the future is refused as unsupported, not unreadable")]
    public void ASchemaVersionFromTheFutureIsRefusedAsUnsupportedNotUnreadable()
    {
        var path = Path.Combine(scratch.Root, "future.json");
        File.WriteAllText(path, """{"schemaVersion": 2, "providers": {}}""");
        var error = Assert.Throws<ModelAliasManifestException>(() => ModelAliasManifest.Load(path));
        Assert.Equal(ModelAliasManifestErrorKind.UnsupportedSchemaVersion, error.Kind);
        Assert.Equal(2, error.FoundVersion);
        Assert.Equal("unsupported schema version 2: this build reads version 1", error.Message);
    }

    [Fact(DisplayName = "A valid manifest decodes with aliases carried in seconds")]
    public void AValidManifestDecodesWithAliasesCarriedInSeconds()
    {
        var path = Path.Combine(scratch.Root, "aliases.json");
        File.WriteAllText(path, """
            {
              "schemaVersion": 1,
              "providers": {
                "codex": {
                  "models": [
                    {
                      "canonical": "gpt-5.5", "display": "GPT-5.5", "family": "gpt",
                      "aliases": [
                        {"raw": "gpt-5.5-2026-06", "validFrom": "2026-06-01T00:00:00Z",
                         "validUntil": "2026-08-01T00:00:00Z"},
                        {"raw": "gpt-5.5-current"}
                      ]
                    }
                  ],
                  "nonModels": ["codex-auto-review"]
                }
              }
            }
            """);
        var manifest = ModelAliasManifest.Load(path);

        Assert.Equal(["codex"], manifest.Providers.Keys);
        var entry = manifest.Providers["codex"];
        var model = Assert.Single(entry.Models);
        Assert.Equal("gpt-5.5", model.Canonical);
        Assert.Equal("GPT-5.5", model.Display);
        Assert.Equal("gpt", model.Family);
        Assert.Equal(2, model.Aliases!.Count);
        Assert.Equal(1_780_272_000L, model.Aliases[0].ValidFromSeconds);
        Assert.Equal(1_785_542_400L, model.Aliases[0].ValidUntilSeconds);
        Assert.Null(model.Aliases[1].ValidFromSeconds);
        Assert.Equal(["codex-auto-review"], entry.NonModels);
    }

    [Fact(DisplayName = "The shipped manifest loads")]
    public void TheShippedManifestLoads()
    {
        var manifest = ModelAliasManifest.Load(Path.Combine(RepoPaths.Root(), "shared", "pricing", "model_aliases.json"));

        Assert.Contains("codex", manifest.Providers.Keys);
        Assert.Contains("claude_code", manifest.Providers.Keys);
        // Codex carries only non-models today; that is a valid entry, not a
        // broken one.
        Assert.NotEmpty(manifest.Providers["claude_code"].Models);
        Assert.Contains("codex-auto-review", manifest.Providers["codex"].NonModels);
        Assert.All(manifest.Providers["claude_code"].Models,
            model => Assert.False(string.IsNullOrWhiteSpace(model.Canonical)));
    }

    public void Dispose() => scratch.Dispose();
}
