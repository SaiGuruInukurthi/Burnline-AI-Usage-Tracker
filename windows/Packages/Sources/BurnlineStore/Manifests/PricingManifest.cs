//
//  PricingManifest.cs
//  Burnline (Windows port)
//
//  Copyright (C) 2026 Challapalli Harshavardhan Reddy
//  Licensed under the GNU Affero General Public License v3. See LICENSE and NOTICE.
//

using System.Text.Json;
using System.Text.Json.Serialization;
using BurnlineCore.Money;
using BurnlineCore.Pricing;
using BurnlineCore.Providers;

namespace BurnlineStore.Manifests;

/// <summary>Why a manifest could not be read: the file is missing, its text
/// does not decode, or it names a schema version from the future.</summary>
public sealed class PricingManifestException(string message) : Exception(message);

/// <summary>
/// <c>shared/pricing/pricing.json</c>: the append-only history of model
/// prices. Generated from LiteLLM's public price list by
/// <c>shared/pricing/tools</c>, which only ever appends, and shipped with the
/// app; a newer copy may be fetched. Rates are decimal strings in US dollars
/// per million tokens, so no price passes through floating point on its way
/// to nanodollars.
/// </summary>
public sealed record PricingManifest
{
    public const int SupportedSchemaVersion = 1;

    /// <summary>The rates as written, still strings: parsing happens once,
    /// in <see cref="TokenRates"/>, on the exact decimal path.</summary>
    public sealed record Rates(
        [property: JsonPropertyName("input")] string? Input,
        [property: JsonPropertyName("cachedInput")] string? CachedInput,
        [property: JsonPropertyName("cacheWrite")] string? CacheWrite,
        [property: JsonPropertyName("cacheWriteOneHour")] string? CacheWriteOneHour,
        [property: JsonPropertyName("output")] string? Output);

    public sealed record Version(
        [property: JsonPropertyName("provider")] string Provider,
        [property: JsonPropertyName("model")] string Model,
        [property: JsonPropertyName("validFrom")] DateTimeOffset ValidFrom,
        [property: JsonPropertyName("validUntil")] DateTimeOffset? ValidUntil,
        [property: JsonPropertyName("tier")] string Tier,
        [property: JsonPropertyName("abovePromptTokens")] long? AbovePromptTokens,
        [property: JsonPropertyName("source")] string Source,
        [property: JsonPropertyName("confidence")] string Confidence,
        [property: JsonPropertyName("perMillion")] Rates PerMillion)
    {
        /// <summary>What identifies a version across copies of the manifest:
        /// the generator never changes a version once written, only adds
        /// new ones.</summary>
        public (string Provider, string Model, string Tier, long Band, DateTimeOffset ValidFrom, string Source)
            Identity => (Provider, Model, Tier, AbovePromptTokens ?? 0, ValidFrom, Source);

        /// <summary>The tier as the store spells it; validation at decode
        /// guarantees it is one of the five known words.</summary>
        public ServiceTier ParsedTier => TierOf(Tier) ?? ServiceTier.Standard;

        /// <summary>The rates in nanodollars per million tokens. Throws when a
        /// rate is not a non-negative decimal.</summary>
        public TokenRates TokenRates()
        {
            return new TokenRates(
                Parse(PerMillion.Input, "input"),
                Parse(PerMillion.CachedInput, "cachedInput"),
                Parse(PerMillion.CacheWrite, "cacheWrite"),
                Parse(PerMillion.CacheWriteOneHour, "cacheWriteOneHour"),
                Parse(PerMillion.Output, "output"));
        }

        private Nanodollars? Parse(string? text, string field)
        {
            if (text is null)
                return null;
            var value = Nanodollars.FromDecimalString(text);
            if (value is null || value.Value.Value < 0)
                throw new PricingManifestException($"{Model} {field}: not a decimal rate");
            return value;
        }
    }

    public int SchemaVersion { get; }
    public DateTimeOffset? GeneratedAt { get; }
    public IReadOnlyList<Version> Versions { get; }

    private PricingManifest(int schemaVersion, DateTimeOffset? generatedAt, IReadOnlyList<Version> versions)
    {
        SchemaVersion = schemaVersion;
        GeneratedAt = generatedAt;
        Versions = versions;
    }

    /// <summary>Reads a manifest file; a missing file reports as missing
    /// rather than as unreadable.</summary>
    public static PricingManifest Load(string path)
    {
        byte[] contents;
        try
        {
            contents = File.ReadAllBytes(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new PricingManifestException($"missing: {path}");
        }
        return Decode(contents);
    }

    /// <summary>Decodes and validates, so a manifest that loads can be
    /// applied whole. The schema version is read on its own first, so a
    /// future file reports as unsupported rather than as malformed.</summary>
    public static PricingManifest Decode(byte[] json)
    {
        int schemaVersion;
        try
        {
            using var document = JsonDocument.Parse(json);
            if (!document.RootElement.TryGetProperty("schemaVersion", out var declared)
                || declared.ValueKind != JsonValueKind.Number
                || !declared.TryGetInt32(out schemaVersion))
                throw new PricingManifestException("unreadable JSON: schemaVersion is missing");
        }
        catch (PricingManifestException)
        {
            throw;
        }
        catch (JsonException ex)
        {
            throw new PricingManifestException($"unreadable JSON: {ex.Message}");
        }
        if (schemaVersion != SupportedSchemaVersion)
            throw new PricingManifestException(
                $"unsupported schema version {schemaVersion}: this build reads version {SupportedSchemaVersion}");

        ManifestDocument decoded;
        try
        {
            decoded = JsonSerializer.Deserialize<ManifestDocument>(json) ?? throw new PricingManifestException("unreadable JSON: empty");
        }
        catch (JsonException ex)
        {
            throw new PricingManifestException($"unreadable JSON: {ex.Message}");
        }

        var manifest = new PricingManifest(decoded.SchemaVersion, decoded.GeneratedAt, decoded.Versions);
        var seen = new HashSet<(string, string, string, long, DateTimeOffset, string)>();
        foreach (var entry in manifest.Versions)
        {
            if (entry.Provider is not (ProviderKeys.ClaudeCode or ProviderKeys.Codex))
                throw new PricingManifestException($"{entry.Model}: unknown provider {entry.Provider}");
            if ((entry.AbovePromptTokens ?? 0) < 0)
                throw new PricingManifestException($"{entry.Model}: negative prompt-length band");
            if (TierOf(entry.Tier) is null)
                throw new PricingManifestException($"{entry.Model}: unknown tier {entry.Tier}");
            if (ConfidenceOf(entry.Confidence) is null)
                throw new PricingManifestException($"{entry.Model}: unknown confidence {entry.Confidence}");
            if (entry.ValidUntil is { } until && until <= entry.ValidFrom)
                throw new PricingManifestException($"{entry.Model}: validUntil is not after validFrom");
            _ = entry.TokenRates();
            if (!seen.Add(entry.Identity))
                throw new PricingManifestException("a version appears twice");
        }
        return manifest;
    }

    /// <summary>Whether this manifest keeps every version of
    /// <paramref name="older"/> exactly as it was. A fetched copy that
    /// rewrote history, rather than adding to it, is refused: historical
    /// cost must not move because a file changed.</summary>
    public bool Preserves(PricingManifest older)
    {
        var mine = new Dictionary<(string, string, string, long, DateTimeOffset, string), Version>();
        foreach (var entry in Versions)
        {
            if (!mine.TryAdd(entry.Identity, entry))
                break;
        }
        return older.Versions.All(entry => mine.TryGetValue(entry.Identity, out var kept) && kept == entry);
    }

    /// <summary>The tier a manifest names, or null for a word Burnline does
    /// not store. Manifest tiers are read strictly, unlike a recorded tier,
    /// which falls back to standard: a price file is generated data, and
    /// unknown data in it is refused rather than guessed at.</summary>
    private static ServiceTier? TierOf(string tier) => tier switch
    {
        "standard" => ServiceTier.Standard,
        "priority" => ServiceTier.Priority,
        "fast" => ServiceTier.Fast,
        "flex" => ServiceTier.Flex,
        "ultrafast" => ServiceTier.Ultrafast,
        _ => null,
    };

    /// <summary>The confidence a manifest names, or null for a word the
    /// schema never stores.</summary>
    private static PricingConfidence? ConfidenceOf(string confidence) => confidence switch
    {
        "exact" => PricingConfidence.Exact,
        "reconstructed" => PricingConfidence.Reconstructed,
        "estimated" => PricingConfidence.Estimated,
        "unknown" => PricingConfidence.Unknown,
        _ => null,
    };

    private sealed class ManifestDocument
    {
        [JsonPropertyName("schemaVersion")] public int SchemaVersion { get; set; }
        [JsonPropertyName("generatedAt")] public DateTimeOffset? GeneratedAt { get; set; }
        [JsonPropertyName("versions")] public List<Version> Versions { get; set; } = [];
    }
}
