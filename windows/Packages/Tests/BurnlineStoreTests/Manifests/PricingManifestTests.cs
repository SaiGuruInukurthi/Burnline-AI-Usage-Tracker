//
//  PricingManifestTests.cs
//  Burnline (Windows port)
//
//  Copyright (C) 2026 Challapalli Harshavardhan Reddy
//  Licensed under the GNU Affero General Public License v3. See LICENSE and NOTICE.
//

using System.Text;
using BurnlineCore.Pricing;
using BurnlineStore.Manifests;
using Xunit;

namespace BurnlineStoreTests.Manifests;

public sealed class PricingManifestTests
{
    private static readonly string Gpt = """
        {"provider":"codex","model":"gpt-5","validFrom":"1970-01-01T00:00:00Z",
         "tier":"standard","source":"litellm","confidence":"exact",
         "perMillion":{"input":"3","output":"15","cachedInput":"0.30","cacheWrite":"3.75"}}
        """;

    private static string Manifest(params string[] entries) =>
        $$"""{"schemaVersion":1,"generatedAt":"2026-11-11T11:54:58Z","versions":[{{string.Join(",", entries)}}]}""";

    private static PricingManifest Decode(params string[] entries)
    {
        var text = entries.Length == 0
            ? """{"schemaVersion":1,"versions":[]}"""
            : Manifest(entries);
        return PricingManifest.Decode(Encoding.UTF8.GetBytes(text));
    }

    [Fact(DisplayName = "a manifest entry decodes with every field in place")]
    public void a_manifest_entry_decodes_with_every_field_in_place()
    {
        var manifest = Decode(Gpt);
        var entry = Assert.Single(manifest.Versions);
        Assert.Equal("codex", entry.Provider);
        Assert.Equal("gpt-5", entry.Model);
        Assert.Equal(DateTimeOffset.FromUnixTimeSeconds(0), entry.ValidFrom);
        Assert.Null(entry.ValidUntil);
        Assert.Equal(ServiceTier.Standard, entry.ParsedTier);
        // Absent means absent: the base band, not a band of zero.
        Assert.Null(entry.AbovePromptTokens);
        Assert.Equal("litellm", entry.Source);
        Assert.Equal(PricingConfidence.Exact, PricingConfidenceExtensions.ParseConfidence(entry.Confidence));
        var rates = entry.TokenRates();
        Assert.Equal(3_000_000_000L, rates.Input!.Value.Value);
        Assert.Equal(15_000_000_000L, rates.Output!.Value.Value);
        Assert.Equal(300_000_000L, rates.CachedInput!.Value.Value);
        Assert.Equal(3_750_000_000L, rates.CacheWrite!.Value.Value);
        Assert.Null(rates.CacheWriteOneHour);
        Assert.Null(rates.Reasoning);
    }

    [Fact(DisplayName = "a manifest from a future schema version is refused as unsupported, not malformed")]
    public void a_manifest_from_a_future_schema_version_is_refused_as_unsupported()
    {
        var ex = Assert.Throws<PricingManifestException>(
            () => PricingManifest.Decode(Encoding.UTF8.GetBytes("""{"schemaVersion":2,"versions":[]}""")));
        Assert.Equal("unsupported schema version 2: this build reads version 1", ex.Message);
    }

    [Fact(DisplayName = "a missing file reports as missing rather than unreadable")]
    public void a_missing_file_reports_as_missing()
    {
        var ex = Assert.Throws<PricingManifestException>(() => PricingManifest.Load(@"Z:\nowhere\pricing.json"));
        Assert.Equal(@"missing: Z:\nowhere\pricing.json", ex.Message);
    }

    [Fact(DisplayName = "text that is not JSON is refused as unreadable")]
    public void text_that_is_not_json_is_refused()
    {
        var ex = Assert.Throws<PricingManifestException>(
            () => PricingManifest.Decode("not json at all"u8.ToArray()));
        Assert.StartsWith("unreadable JSON:", ex.Message);
    }

    [Theory(DisplayName = "an entry that breaks a price rule is refused by name and field")]
    [InlineData("\"3x\"", "gpt-5 input: not a decimal rate")]
    [InlineData("\"-3\"", "gpt-5 input: not a decimal rate")]
    [InlineData("\"0.0000000001\"", "gpt-5 input: not a decimal rate")]
    public void an_entry_that_breaks_a_price_rule_is_refused(string input, string reason)
    {
        // The offending value goes in the input slot, as a number or a bad string.
        var entry = Gpt.Replace("\"input\":\"3\"", $"\"input\":{input}", StringComparison.Ordinal);
        var ex = Assert.Throws<PricingManifestException>(() => Decode(entry));
        Assert.Equal(reason, ex.Message);
    }

    [Fact(DisplayName = "a negative prompt-length band is refused")]
    public void a_negative_prompt_length_band_is_refused()
    {
        var entry = Gpt.Replace("\"source\":\"litellm\"", "\"abovePromptTokens\":-1,\"source\":\"litellm\"",
                                StringComparison.Ordinal);
        var ex = Assert.Throws<PricingManifestException>(() => Decode(entry));
        Assert.Equal("gpt-5: negative prompt-length band", ex.Message);
    }

    [Fact(DisplayName = "a validUntil that is not after validFrom is refused")]
    public void a_valid_until_that_is_not_after_valid_from_is_refused()
    {
        var entry = Gpt.Replace("\"tier\":\"standard\"",
                                "\"validUntil\":\"1969-12-31T23:59:59Z\",\"tier\":\"standard\"",
                                StringComparison.Ordinal);
        var ex = Assert.Throws<PricingManifestException>(() => Decode(entry));
        Assert.Equal("gpt-5: validUntil is not after validFrom", ex.Message);
    }

    [Fact(DisplayName = "an unknown provider is refused, because no event could ever carry it")]
    public void an_unknown_provider_is_refused()
    {
        var entry = Gpt.Replace("\"codex\"", "\"gemini\"", StringComparison.Ordinal);
        var ex = Assert.Throws<PricingManifestException>(() => Decode(entry));
        Assert.Equal("gpt-5: unknown provider gemini", ex.Message);
    }

    [Fact(DisplayName = "an unknown tier is refused rather than priced as standard")]
    public void an_unknown_tier_is_refused()
    {
        var entry = Gpt.Replace("\"tier\":\"standard\"", "\"tier\":\"turbo\"", StringComparison.Ordinal);
        var ex = Assert.Throws<PricingManifestException>(() => Decode(entry));
        Assert.Equal("gpt-5: unknown tier turbo", ex.Message);
    }

    [Fact(DisplayName = "an unknown confidence is refused")]
    public void an_unknown_confidence_is_refused()
    {
        var entry = Gpt.Replace("\"confidence\":\"exact\"", "\"confidence\":\"ballpark\"", StringComparison.Ordinal);
        var ex = Assert.Throws<PricingManifestException>(() => Decode(entry));
        Assert.Equal("gpt-5: unknown confidence ballpark", ex.Message);
    }

    [Fact(DisplayName = "the same version appearing twice is refused")]
    public void the_same_version_appearing_twice_is_refused()
    {
        var ex = Assert.Throws<PricingManifestException>(() => Decode(Gpt, Gpt));
        Assert.Equal("a version appears twice", ex.Message);
    }

    [Fact(DisplayName = "a copy that adds versions preserves the older manifest")]
    public void a_copy_that_adds_versions_preserves_the_older_manifest()
    {
        var older = Decode(Gpt);
        var band = Gpt.Replace("\"tier\":\"standard\"", "\"abovePromptTokens\":200000,\"tier\":\"standard\"",
                                StringComparison.Ordinal);
        var newer = Decode(Gpt, band);
        Assert.True(newer.Preserves(older));
        Assert.False(older.Preserves(newer));
    }

    [Fact(DisplayName = "EC-R9 a copy that rewrites a rate does not preserve the older manifest")]
    public void a_copy_that_rewrites_a_rate_does_not_preserve()
    {
        var older = Decode(Gpt);
        var rewritten = Gpt.Replace("\"input\":\"3\"", "\"input\":\"4\"", StringComparison.Ordinal);
        var newer = Decode(rewritten);
        Assert.False(newer.Preserves(older));
    }

    [Fact(DisplayName = "EC-R9 a copy that drops a version does not preserve the older manifest")]
    public void a_copy_that_drops_a_version_does_not_preserve()
    {
        var older = Decode(Gpt);
        var band = Gpt.Replace("\"tier\":\"standard\"", "\"abovePromptTokens\":200000,\"tier\":\"standard\"",
                                StringComparison.Ordinal);
        var newer = Decode(band);
        Assert.False(newer.Preserves(older));
    }
}
