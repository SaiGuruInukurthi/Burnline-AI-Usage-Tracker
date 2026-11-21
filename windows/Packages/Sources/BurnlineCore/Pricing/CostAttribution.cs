//
//  CostAttribution.cs
//  Burnline (Windows port)
//
//  Copyright (C) 2026 Challapalli Harshavardhan Reddy
//  Licensed under the GNU Affero General Public License v3. See LICENSE and NOTICE.
//

using BurnlineCore.Money;

namespace BurnlineCore.Pricing;

/// <summary>Why an event has no cost. Kept beside the cost rather than folded
/// into it, because that reason is what Settings shows.</summary>
public enum UnpricedReason
{
    /// <summary>The model field was empty, or named a model Burnline has no
    /// prices for at all, such as a release newer than the bundled manifest.</summary>
    UnknownModel,

    /// <summary>The model has prices, but none covering the event's time.
    /// Never filled in from the current price.</summary>
    NoPricingVersion,

    /// <summary>The model field held something that is not a model, such as
    /// a synthetic marker. Never priced.</summary>
    NonModel,
}

/// <summary>An event's cost, or the reason it has none. A priced value rather
/// than a plain optional, so "unpriced" always says why and a null cost is
/// never mistaken for free.</summary>
public readonly record struct CostAttribution
{
    public bool IsPriced { get; }
    /// <summary>Valid only when <see cref="IsPriced"/>.</summary>
    public Nanodollars Amount { get; }
    /// <summary>Valid only when <see cref="IsPriced"/>.</summary>
    public long PricingVersionId { get; }
    /// <summary>Valid only when <see cref="IsPriced"/>.</summary>
    public PricingConfidence Confidence { get; }
    /// <summary>Valid only when unpriced.</summary>
    public UnpricedReason Reason { get; }

    private CostAttribution(bool isPriced, Nanodollars amount, long pricingVersionId,
                            PricingConfidence confidence, UnpricedReason reason)
    {
        IsPriced = isPriced;
        Amount = amount;
        PricingVersionId = pricingVersionId;
        Confidence = confidence;
        Reason = reason;
    }

    public static CostAttribution Priced(Nanodollars amount, long pricingVersionId, PricingConfidence confidence) =>
        new(isPriced: true, amount, pricingVersionId, confidence, UnpricedReason.UnknownModel);

    public static CostAttribution Unpriced(UnpricedReason reason) =>
        new(isPriced: false, new Nanodollars(0), pricingVersionId: 0, PricingConfidence.Unknown, reason);
}
