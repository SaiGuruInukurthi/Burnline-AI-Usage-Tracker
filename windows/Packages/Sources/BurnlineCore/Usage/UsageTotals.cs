//
//  UsageTotals.cs
//  Burnline (Windows port)
//
//  Copyright (C) 2026 Challapalli Harshavardhan Reddy
//  Licensed under the GNU Affero General Public License v3. See LICENSE and NOTICE.
//

using BurnlineCore.Models;
using BurnlineCore.Money;

namespace BurnlineCore.Usage;

/// <summary>
/// What cache reads saved over a span: the money they did not cost, the
/// tokens that saving covers, and every cache token the span read or
/// wrote. The saved sum covers only the covered tokens; the third figure
/// says how much cache traffic there was at all.
/// </summary>
public readonly record struct CacheSavings(
    Nanodollars Saved,
    long CoveredCacheTokens,
    long CacheTokens)
{
    public CacheSavings() : this(Nanodollars.Zero, 0, 0) { }
}

/// <summary>
/// Sums over a span of history: what lifetime and long-range figures show.
/// The cost is the sum over priced events only, and unpriced events are
/// counted beside it: an unknown cost must be visible as one, never folded
/// away as zero, so a total can always say both what it knows and how much
/// it does not (EC-U3). Every add is checked: a total that overflows is an
/// error, never a wrapped figure.
/// </summary>
public sealed record UsageTotals(
    long Events,
    TokenCounts Tokens,
    Nanodollars Cost,
    long UnpricedEvents,
    CacheSavings CacheSavings)
{
    public static UsageTotals Zero { get; } =
        new(0, TokenCounts.Zero, Nanodollars.Zero, 0, default);

    /// <summary>Events whose cost is known. Unpriced ones are the rest.</summary>
    public long PricedEvents => Events - UnpricedEvents;

    /// <summary>
    /// The share of events whose cost is included, which every headline cost
    /// carries; null with no events at all.
    /// </summary>
    public double? CostCoverage => Events == 0 ? null : (double)(Events - UnpricedEvents) / Events;

    /// <summary>One event's contribution, folded into a running total.</summary>
    public UsageTotals Plus(UsageEvent usage)
    {
        var tokens = new TokenCounts(
            input: checked(Tokens.Input + usage.InputTokens),
            cachedInput: checked(Tokens.CachedInput + usage.CachedInputTokens),
            cacheWrite: checked(Tokens.CacheWrite + usage.CacheWriteTokens),
            cacheWriteOneHour: checked(Tokens.CacheWriteOneHour + usage.CacheWrite1hTokens),
            output: checked(Tokens.Output + usage.OutputTokens),
            reasoning: checked(Tokens.Reasoning + usage.ReasoningTokens));
        var cacheTokens = checked(usage.CachedInputTokens + usage.CacheWriteTokens);
        return new UsageTotals(
            checked(Events + 1),
            tokens,
            // An unpriced event contributes nothing to the cost sum and is
            // counted beside it instead: the sum states what it knows, never
            // a null that would read as "no usage at all".
            Cost + (usage.Cost ?? Nanodollars.Zero),
            checked(UnpricedEvents + (usage.Cost is null ? 1 : 0)),
            // Savings accumulate: each event adds what it saved, and its
            // cache traffic joins the totals whether or not it saved.
            new CacheSavings(
                checked(CacheSavings.Saved + (usage.CacheSavings ?? Nanodollars.Zero)),
                checked(CacheSavings.CoveredCacheTokens + (usage.CacheSavings is null ? 0 : cacheTokens)),
                checked(CacheSavings.CacheTokens + cacheTokens)));
    }

    /// <summary>Both spans' totals together; throws only if a sum overflows.</summary>
    public UsageTotals Add(UsageTotals other)
    {
        static long Sum(long a, long b) => checked(a + b);
        var tokens = new TokenCounts(
            input: Sum(Tokens.Input, other.Tokens.Input),
            cachedInput: Sum(Tokens.CachedInput, other.Tokens.CachedInput),
            cacheWrite: Sum(Tokens.CacheWrite, other.Tokens.CacheWrite),
            cacheWriteOneHour: Sum(Tokens.CacheWriteOneHour, other.Tokens.CacheWriteOneHour),
            output: Sum(Tokens.Output, other.Tokens.Output),
            reasoning: Sum(Tokens.Reasoning, other.Tokens.Reasoning));
        return new UsageTotals(
            Sum(Events, other.Events),
            tokens,
            checked(Cost + other.Cost),
            Sum(UnpricedEvents, other.UnpricedEvents),
            new CacheSavings(
                checked(CacheSavings.Saved + other.CacheSavings.Saved),
                Sum(CacheSavings.CoveredCacheTokens, other.CacheSavings.CoveredCacheTokens),
                Sum(CacheSavings.CacheTokens, other.CacheSavings.CacheTokens)));
    }

    public static UsageTotals Sum(IEnumerable<UsageEvent> events)
    {
        var totals = Zero;
        foreach (var usage in events)
            totals = totals.Plus(usage);
        return totals;
    }
}
