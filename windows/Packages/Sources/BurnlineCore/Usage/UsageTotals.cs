//
//  UsageTotals.cs
//  Burnline (Windows port)
//
//  Copyright (C) 2026 Challapalli Harshavardhan Reddy
//  Licensed under the GNU Affero General Public License v3. See LICENSE and NOTICE.
//

using BurnlineCore.Money;

namespace BurnlineCore.Usage;

/// <summary>
/// Sums over any set of usage events. The cost is the sum over priced
/// events only, and unpriced events are counted beside it: an unknown
/// cost must be visible as one, not folded away, so a total can always
/// say both what it knows and how much it does not (the groundwork for
/// carrying partial coverage on the headline, EC-U3). Every add is
/// checked: a total that overflows is an error, never a wrapped figure.
/// </summary>
public sealed record UsageTotals(
    long Events,
    long InputTokens,
    long CachedInputTokens,
    long CacheWriteTokens,
    long CacheWrite1hTokens,
    long OutputTokens,
    long ReasoningTokens,
    Nanodollars Cost,
    long UnpricedEvents)
{
    public static UsageTotals Zero { get; } =
        new(0, 0, 0, 0, 0, 0, 0, Nanodollars.Zero, 0);

    /// <summary>Events whose cost is known. Unpriced ones are the rest.</summary>
    public long PricedEvents => Events - UnpricedEvents;

    public UsageTotals Plus(UsageEvent usage) => new(
        checked(Events + 1),
        checked(InputTokens + usage.InputTokens),
        checked(CachedInputTokens + usage.CachedInputTokens),
        checked(CacheWriteTokens + usage.CacheWriteTokens),
        checked(CacheWrite1hTokens + usage.CacheWrite1hTokens),
        checked(OutputTokens + usage.OutputTokens),
        checked(ReasoningTokens + usage.ReasoningTokens),
        // An unpriced event contributes nothing to the cost sum and is
        // counted beside it instead: the sum states what it knows, never
        // a null that would read as "no usage at all".
        Cost + (usage.Cost ?? Nanodollars.Zero),
        checked(UnpricedEvents + (usage.Cost is null ? 1 : 0)));

    public static UsageTotals Sum(IEnumerable<UsageEvent> events)
    {
        var totals = Zero;
        foreach (var usage in events)
            totals = totals.Plus(usage);
        return totals;
    }
}
