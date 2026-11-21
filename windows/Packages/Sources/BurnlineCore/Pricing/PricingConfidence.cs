//
//  PricingConfidence.cs
//  Burnline (Windows port)
//
//  Copyright (C) 2026 Challapalli Harshavardhan Reddy
//  Licensed under the GNU Affero General Public License v3. See LICENSE and NOTICE.
//

namespace BurnlineCore.Pricing;

/// <summary>How much to trust a price. Travels with every figure computed
/// from it, so a number never appears without the trust it carries.</summary>
public enum PricingConfidence
{
    Exact,
    Reconstructed,
    Estimated,
    Unknown,
}

public static class PricingConfidenceExtensions
{
    /// <summary>The pricing_confidence column's spelling.</summary>
    public static string ColumnValue(this PricingConfidence confidence) => confidence switch
    {
        PricingConfidence.Exact => "exact",
        PricingConfidence.Reconstructed => "reconstructed",
        PricingConfidence.Estimated => "estimated",
        _ => "unknown",
    };

    /// <summary>The column read back; anything unrecognised is unknown rather
    /// than guessed, because a stored confidence nobody wrote is corrupt.</summary>
    public static PricingConfidence ParseConfidence(string? column) => column switch
    {
        "exact" => PricingConfidence.Exact,
        "reconstructed" => PricingConfidence.Reconstructed,
        "estimated" => PricingConfidence.Estimated,
        _ => PricingConfidence.Unknown,
    };
}
