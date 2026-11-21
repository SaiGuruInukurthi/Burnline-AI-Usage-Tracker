//
//  PricingVersion.cs
//  Burnline (Windows port)
//
//  Copyright (C) 2026 Challapalli Harshavardhan Reddy
//  Licensed under the GNU Affero General Public License v3. See LICENSE and NOTICE.
//

namespace BurnlineCore.Pricing;

/// <summary>One row of the append-only pricing history. A price change adds a
/// version; it never edits one, so historical cost never moves.
///
/// A model's price is several rows: one per service tier, and for models that
/// charge more for long prompts, one per prompt-length band. A band row
/// applies to requests whose prompt exceeds <see cref="AbovePromptTokens"/>.
/// </summary>
public sealed record PricingVersion
{
    public long Id { get; }
    public long ModelId { get; }
    /// <summary>Inclusive.</summary>
    public long ValidFromSeconds { get; }
    /// <summary>Exclusive. Null while this is the current price.</summary>
    public long? ValidUntilSeconds { get; }
    public ServiceTier ServiceTier { get; }
    /// <summary>Zero for the base band.</summary>
    public long AbovePromptTokens { get; }
    public TokenRates Rates { get; }
    public string Source { get; }
    public PricingConfidence Confidence { get; }

    /// <summary>The source of a price the user entered. It outranks every
    /// other source for the time it covers.</summary>
    public const string UserSource = "user";

    public PricingVersion(long id, long modelId, long validFromSeconds, long? validUntilSeconds,
                          ServiceTier serviceTier, long abovePromptTokens, TokenRates rates,
                          string source, PricingConfidence confidence)
    {
        Id = id;
        ModelId = modelId;
        ValidFromSeconds = validFromSeconds;
        ValidUntilSeconds = validUntilSeconds;
        ServiceTier = serviceTier;
        AbovePromptTokens = abovePromptTokens;
        Rates = rates;
        Source = source;
        Confidence = confidence;
    }

    /// <summary>Whether this version priced events at <paramref name="atSeconds"/>.
    /// An event exactly on a price change belongs to the newer version.</summary>
    public bool Applies(long atSeconds) =>
        ValidFromSeconds <= atSeconds &&
        (ValidUntilSeconds is null || atSeconds < ValidUntilSeconds.Value);
}
