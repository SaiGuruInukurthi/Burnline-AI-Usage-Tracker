//
//  ModelAliasManifest.cs
//  Burnline (Windows port)
//
//  Copyright (C) 2026 Challapalli Harshavardhan Reddy
//  Licensed under the GNU Affero General Public License v3. See LICENSE and NOTICE.
//

using System.Text.Json;
using System.Text.Json.Serialization;

namespace BurnlineStore.Manifests;

public enum ModelAliasManifestErrorKind
{
    Missing,
    Malformed,
    UnsupportedSchemaVersion,
}

/// <summary>
/// <see cref="ModelAliasManifest.Load(string)"/> failed. The kinds map to what
/// the interface can show: a missing file means the app bundles were broken
/// apart, an unreadable one means the file is corrupt, and a version from the
/// future means this build is too old to trust the file's unknown fields.
/// </summary>
public sealed class ModelAliasManifestException(string message) : Exception(message)
{
    public ModelAliasManifestErrorKind Kind { get; } = KindOf(message);
    /// <summary>The version the file carries, when it is newer than this build
    /// understands.</summary>
    public int FoundVersion { get; }

    internal ModelAliasManifestException(string message, int foundVersion) : this(message)
    {
        FoundVersion = foundVersion;
    }

    private static ModelAliasManifestErrorKind KindOf(string message) =>
        message.StartsWith("missing") ? ModelAliasManifestErrorKind.Missing
        : message.StartsWith("unsupported schema version") ? ModelAliasManifestErrorKind.UnsupportedSchemaVersion
        : ModelAliasManifestErrorKind.Malformed;
}

/// <summary>One raw string that means one canonical model, for a span of
/// time. A null bound means "since forever" or "still current".</summary>
public sealed record ModelAlias(string Raw, long? ValidFromSeconds, long? ValidUntilSeconds);

public sealed record ManifestModel(string Canonical, string Display, string? Family,
                                   IReadOnlyList<ModelAlias>? Aliases);

public sealed record ManifestProviderEntry(IReadOnlyList<ManifestModel> Models, IReadOnlyList<string> NonModels);

/// <summary>
/// <c>shared/pricing/model_aliases.json</c>: which raw model strings mean
/// which canonical model, and which strings are not models at all.
///
/// Shipped as data so a renamed model can be corrected without a release. The
/// schema version is checked on load, and a version from the future is refused
/// rather than read with its unknown fields ignored.
/// </summary>
public sealed class ModelAliasManifest
{
    public const int SupportedSchemaVersion = 1;

    public IReadOnlyDictionary<string, ManifestProviderEntry> Providers { get; }

    private ModelAliasManifest(IReadOnlyDictionary<string, ManifestProviderEntry> providers) =>
        Providers = providers;

    /// <summary>Reads and validates the manifest at <paramref name="path"/>.
    /// The version is read on its own first, so a future file reports as
    /// unsupported rather than as unreadable.</summary>
    public static ModelAliasManifest Load(string path)
    {
        byte[] bytes;
        try
        {
            bytes = File.ReadAllBytes(path);
        }
        catch (Exception error)
        {
            throw new ModelAliasManifestException($"missing: {path} ({error.Message})");
        }

        int version;
        try
        {
            using var document = JsonDocument.Parse(bytes);
            version = document.RootElement.TryGetProperty("schemaVersion", out var found) && found.TryGetInt32(out var read)
                ? read : 0;
        }
        catch (JsonException error)
        {
            throw new ModelAliasManifestException($"malformed: {error.Message}");
        }
        if (version != SupportedSchemaVersion)
        {
            throw new ModelAliasManifestException(
                $"unsupported schema version {version}: this build reads version {SupportedSchemaVersion}", version);
        }

        try
        {
            var decoded = JsonSerializer.Deserialize<ManifestDocument>(bytes)
                ?? throw new ModelAliasManifestException("malformed: the manifest is empty");
            var providers = new Dictionary<string, ManifestProviderEntry>();
            foreach (var (key, entry) in decoded.Providers ?? [])
            {
                providers[key] = new ManifestProviderEntry(
                    (entry?.Models ?? []).Select(model => new ManifestModel(
                        model.Canonical ?? "", model.Display ?? model.Canonical ?? "", model.Family,
                        (model.Aliases ?? []).Where(alias => alias?.Raw is not null).Select(alias => new ModelAlias(
                            alias.Raw!, Seconds(alias.ValidFrom), Seconds(alias.ValidUntil))).ToList()
                    )).ToList(),
                    entry?.NonModels ?? []);
            }
            return new ModelAliasManifest(providers);
        }
        catch (JsonException error)
        {
            throw new ModelAliasManifestException($"malformed: {error.Message}");
        }
    }

    private static long? Seconds(DateTimeOffset? moment) =>
        moment is null ? null : moment.Value.ToUnixTimeSeconds();

    private sealed class ManifestDocument
    {
        [JsonPropertyName("schemaVersion")]
        public int? SchemaVersion { get; set; }

        [JsonPropertyName("providers")]
        public Dictionary<string, ProviderEntryDto?>? Providers { get; set; }
    }

    private sealed class ProviderEntryDto
    {
        [JsonPropertyName("models")]
        public ModelDto[]? Models { get; set; }

        [JsonPropertyName("nonModels")]
        public string[]? NonModels { get; set; }
    }

    private sealed class ModelDto
    {
        [JsonPropertyName("canonical")]
        public string? Canonical { get; set; }

        [JsonPropertyName("display")]
        public string? Display { get; set; }

        [JsonPropertyName("family")]
        public string? Family { get; set; }

        [JsonPropertyName("aliases")]
        public AliasDto[]? Aliases { get; set; }
    }

    private sealed class AliasDto
    {
        [JsonPropertyName("raw")]
        public string? Raw { get; set; }

        [JsonPropertyName("validFrom")]
        public DateTimeOffset? ValidFrom { get; set; }

        [JsonPropertyName("validUntil")]
        public DateTimeOffset? ValidUntil { get; set; }
    }
}
