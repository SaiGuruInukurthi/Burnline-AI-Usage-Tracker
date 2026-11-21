//
//  Pricer.cs
//  Burnline (Windows port)
//
//  Copyright (C) 2026 Challapalli Harshavardhan Reddy
//  Licensed under the GNU Affero General Public License v3. See LICENSE and NOTICE.
//

using BurnlineCore.Money;
using BurnlineCore.Models;

namespace BurnlineCore.Pricing;

/// <summary>Prices one event against its model's pricing history.
///
/// Selection, from the rows that apply at the event's time: rows of the
/// event's tier, falling back to standard for a tier the model has no rows
/// for; then the highest prompt-length band the prompt exceeds; then a
/// user's price over any other; then the most recently started. A model with
/// rows but none covering the instant is a gap, and stays unpriced rather
/// than borrowing today's price.
///
/// Each component is costed at its own rate. A cache read or write with no
/// rate of its own is costed at the input rate, and the result is marked
/// estimated. Reasoning is never added: both providers count it inside
/// output.
/// </summary>
public static class Pricer
{
    public static CostAttribution Price(TokenCounts tokens, ServiceTier? recorded, long atSeconds,
                                        IReadOnlyList<PricingVersion> versions)
    {
        if (versions.Count == 0)
            return CostAttribution.Unpriced(UnpricedReason.UnknownModel);

        var current = versions.Where(version => version.Applies(atSeconds)).ToList();
        var tier = recorded ?? ServiceTier.Standard;
        var estimated = recorded is null;
        var candidates = current.Where(version => version.ServiceTier == tier).ToList();
        if (candidates.Count == 0 && tier != ServiceTier.Standard)
        {
            candidates = current.Where(version => version.ServiceTier == ServiceTier.Standard).ToList();
            estimated = true;
        }

        // Input plus cache reads fits a long by construction; cache writes are
        // added in the unsigned range, since writes are not part of processed.
        var prompt = (ulong)tokens.Input + (ulong)tokens.CachedInput + (ulong)tokens.CacheWrite;
        PricingVersion? chosen = null;
        foreach (var version in candidates)
        {
            if (version.AbovePromptTokens != 0 && prompt <= (ulong)version.AbovePromptTokens)
                continue;
            if (chosen is null || Outranks(version, chosen))
                chosen = version;
        }
        if (chosen is null)
            return CostAttribution.Unpriced(UnpricedReason.NoPricingVersion);

        var cost = Cost(tokens, chosen.Rates, ref estimated);
        if (cost is null)
            return CostAttribution.Unpriced(UnpricedReason.NoPricingVersion);

        // Estimated is weaker than exact or reconstructed, never stronger
        // than unknown.
        var confidence = estimated && chosen.Confidence != PricingConfidence.Unknown
            ? PricingConfidence.Estimated
            : chosen.Confidence;
        return CostAttribution.Priced(cost.Value, chosen.Id, confidence);
    }

    /// <summary>Whether <paramref name="a"/> beats <paramref name="b"/> as the
    /// row that prices one request: the longer prompt band first, then a
    /// user's price over any other, then the more recently started, then the
    /// younger row so the choice never depends on load order.</summary>
    private static bool Outranks(PricingVersion a, PricingVersion b)
    {
        if (a.AbovePromptTokens != b.AbovePromptTokens)
            return a.AbovePromptTokens > b.AbovePromptTokens;
        var aUser = a.Source == PricingVersion.UserSource ? 1 : 0;
        var bUser = b.Source == PricingVersion.UserSource ? 1 : 0;
        if (aUser != bUser)
            return aUser > bUser;
        if (a.ValidFromSeconds != b.ValidFromSeconds)
            return a.ValidFromSeconds > b.ValidFromSeconds;
        return a.Id > b.Id;
    }

    /// <summary>Null when input or output has tokens but no rate: a price
    /// missing a main component would understate the cost, so none is given.
    /// A failure in the arithmetic itself is the same verdict, because a cost
    /// that cannot be computed exactly is not approximated here.</summary>
    private static Nanodollars? Cost(TokenCounts tokens, TokenRates rates, ref bool estimated)
    {
        var fiveMinute = tokens.CacheWrite - tokens.CacheWriteOneHour;
        var parts = new (long Count, Nanodollars? Rate)[]
        {
            (tokens.Input, rates.Input),
            (tokens.CachedInput, Rate(tokens.CachedInput, rates.CachedInput, rates.Input, ref estimated)),
            (fiveMinute, Rate(fiveMinute, rates.CacheWrite, rates.Input, ref estimated)),
            (tokens.CacheWriteOneHour,
                Rate(tokens.CacheWriteOneHour, rates.CacheWriteOneHour, rates.CacheWrite ?? rates.Input, ref estimated)),
            (tokens.Output, rates.Output),
        };
        var total = new Nanodollars(0);
        foreach (var (count, rate) in parts)
        {
            if (count <= 0)
                continue;
            if (rate is null)
                return null;
            try
            {
                var part = CostMath.Cost(count, rate.Value.Value);
                total = new Nanodollars(checked(total.Value + part.Value));
            }
            catch (OverflowException)
            {
                return null;
            }
        }
        return total;
    }

    /// <summary>A component's rate: its own when the price gives one, the
    /// input rate otherwise, and the price is marked estimated for the
    /// fallback when the component has tokens.</summary>
    private static Nanodollars? Rate(long count, Nanodollars? own, Nanodollars? fallback, ref bool estimated)
    {
        if (count > 0 && own is null)
            estimated = true;
        return own ?? fallback;
    }

    /// <summary>What caching saved on one event: its cache reads and writes
    /// costed as plain input, less what they cost at the version's own cache
    /// rates. Writes cost more than input, so an event that only writes saves
    /// a negative amount. Null when a cache component has no rate of its own:
    /// the input-rate fallback that prices it would show no saving where the
    /// true saving is unknown.</summary>
    public static Nanodollars? CacheSavings(TokenCounts tokens, TokenRates rates)
    {
        if (rates.Input is null)
            return null;

        var fiveMinute = tokens.CacheWrite - tokens.CacheWriteOneHour;
        var parts = new (long Count, Nanodollars? Rate)[]
        {
            (tokens.CachedInput, rates.CachedInput),
            (fiveMinute, rates.CacheWrite),
            (tokens.CacheWriteOneHour, rates.CacheWriteOneHour),
        };
        var saved = new Nanodollars(0);
        foreach (var (count, rate) in parts)
        {
            if (count <= 0)
                continue;
            if (rate is null)
                return null;
            try
            {
                var uncached = CostMath.Cost(count, rates.Input.Value.Value);
                var cached = CostMath.Cost(count, rate.Value.Value);
                saved = new Nanodollars(checked(saved.Value + (uncached.Value - cached.Value)));
            }
            catch (OverflowException)
            {
                return null;
            }
        }
        return saved;
    }
}
