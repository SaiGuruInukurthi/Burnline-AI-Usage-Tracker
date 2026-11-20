//
//  CostMath.cs
//  Burnline (Windows port)
//
//  Copyright (C) 2026 Challapalli Harshavardhan Reddy
//  Licensed under the GNU Affero General Public License v3. See LICENSE and NOTICE.
//

namespace BurnlineCore.Money;

/// <summary>
/// The cost formula from the contracts, computed in 128 bits with integer
/// round-half-to-even. Rates are nanodollars per million tokens, so the
/// product overflows 64 bits long before the result does.
/// </summary>
public static class CostMath
{
    public const long NanosPerMillion = 1_000_000;

    /// <summary>
    /// cost_nanos = round_half_even(tokens × nanos_per_million_tokens ÷ 1_000_000).
    /// A result that still does not fit is an error, never a wrapped value.
    /// </summary>
    /// <exception cref="OverflowException">
    /// The cost does not fit in nanodollars: an error, never a wrapped figure.
    /// </exception>
    public static Nanodollars Cost(long tokens, long nanosPerMillionTokens)
    {
        if (tokens < 0)
            throw new ArgumentOutOfRangeException(nameof(tokens), "token counts are non-negative facts");
        if (nanosPerMillionTokens < 0)
            throw new ArgumentOutOfRangeException(nameof(nanosPerMillionTokens), "rates are non-negative");

        Int128 product = checked((Int128)tokens * (Int128)nanosPerMillionTokens);
        Int128 cost = RoundHalfEvenDivide(product, NanosPerMillion);
        if (cost < long.MinValue || cost > long.MaxValue)
            throw new OverflowException(
                $"cost {cost} nanodollars does not fit in a nanodollar value; that is an error, never a wrapped figure");
        return new Nanodollars((long)cost);
    }

    /// <summary>Integer division that rounds an exact half to the even quotient.</summary>
    public static Int128 RoundHalfEvenDivide(Int128 dividend, Int128 divisor)
    {
        if (divisor <= 0)
            throw new ArgumentOutOfRangeException(nameof(divisor), "the divisor is positive");

        var negative = dividend < 0;
        var magnitude = negative ? -dividend : dividend;
        var quotient = magnitude / divisor;
        var twiceRemainder = (magnitude % divisor) * 2;
        if (twiceRemainder > divisor || (twiceRemainder == divisor && (quotient & 1) == 1))
            quotient += 1;
        return negative ? -quotient : quotient;
    }
}
