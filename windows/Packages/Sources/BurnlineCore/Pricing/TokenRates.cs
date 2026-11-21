//
//  TokenRates.cs
//  Burnline (Windows port)
//
//  Copyright (C) 2026 Challapalli Harshavardhan Reddy
//  Licensed under the GNU Affero General Public License v3. See LICENSE and NOTICE.
//

using BurnlineCore.Money;

namespace BurnlineCore.Pricing;

/// <summary>Per-million-token rates for each token component. A null rate
/// means the price of that component is not known, which is different from
/// free: the pricer falls back where it may and says so.</summary>
public sealed record TokenRates
{
    public Nanodollars? Input { get; }
    public Nanodollars? CachedInput { get; }
    /// <summary>The five-minute cache-write rate.</summary>
    public Nanodollars? CacheWrite { get; }
    public Nanodollars? CacheWriteOneHour { get; }
    public Nanodollars? Output { get; }
    public Nanodollars? Reasoning { get; }

    public TokenRates(Nanodollars? input = null, Nanodollars? cachedInput = null,
                      Nanodollars? cacheWrite = null, Nanodollars? cacheWriteOneHour = null,
                      Nanodollars? output = null, Nanodollars? reasoning = null)
    {
        Input = input;
        CachedInput = cachedInput;
        CacheWrite = cacheWrite;
        CacheWriteOneHour = cacheWriteOneHour;
        Output = output;
        Reasoning = reasoning;
    }
}
