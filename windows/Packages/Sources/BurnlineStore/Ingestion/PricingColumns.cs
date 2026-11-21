//
//  PricingColumns.cs
//  Burnline (Windows port)
//
//  Copyright (C) 2026 Challapalli Harshavardhan Reddy
//  Licensed under the GNU Affero General Public License v3. See LICENSE and NOTICE.
//

using BurnlineCore.Models;
using BurnlineCore.Pricing;

namespace BurnlineStore.Ingestion;

/// <summary>A cost as the pricing columns of one event, with the cache
/// savings the price implies. Unpriced is all NULL, never a zero cost: zero
/// would say the usage was free when the truth is that it was never
/// priced.</summary>
internal sealed record PricingColumns
{
    public long? VersionId { get; }
    public long? CostNanos { get; }
    public string? Confidence { get; }
    /// <summary>Null when unpriced, or when the price has no cache rates of
    /// its own; the value for an event without cache tokens is zero.</summary>
    public long? CacheSavingsNanos { get; }

    public PricingColumns(CostAttribution cost, TokenCounts tokens, Func<long, TokenRates?> rates)
    {
        if (cost.IsPriced)
        {
            VersionId = cost.PricingVersionId;
            CostNanos = cost.Amount.Value;
            Confidence = cost.Confidence.ColumnValue();
            var versionRates = rates(cost.PricingVersionId);
            CacheSavingsNanos = versionRates is null ? null : Pricer.CacheSavings(tokens, versionRates)?.Value;
        }
    }
}
