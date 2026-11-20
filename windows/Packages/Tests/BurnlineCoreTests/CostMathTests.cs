//
//  CostMathTests.cs
//  Burnline (Windows port)
//
//  Copyright (C) 2026 Challapalli Harshavardhan Reddy
//  Licensed under the GNU Affero General Public License v3. See LICENSE and NOTICE.
//

using BurnlineCore.Money;
using Xunit;

namespace BurnlineCoreTests;

public sealed class CostMathTests
{
    [Fact(DisplayName = "EC-R6 the contracts' example prices a billion tokens at $15 per million in 128 bits")]
    public void EC_R6_the_contracts_example_prices_a_billion_tokens_at_fifteen_dollars_a_million()
    {
        // Ten to the ninth tokens at $15 per million is 1.5e19 before the
        // divide: it overflows 64 bits on the way and lands at exactly
        // $15,000, never a float.
        var cost = CostMath.Cost(1_000_000_000L, 15_000_000_000L);
        Assert.Equal(new Nanodollars(15_000_000_000_000L), cost);
    }

    [Fact(DisplayName = "EC-R6 a result beyond the nanodollar range is an error, never wrapped")]
    public void EC_R6_a_result_beyond_the_nanodollar_range_is_an_error_never_wrapped()
    {
        Assert.Throws<OverflowException>(() => CostMath.Cost(long.MaxValue, 15_000_000_000L));
    }

    [Fact(DisplayName = "EC-R6 negative inputs are refused, not silently priced")]
    public void EC_R6_negative_inputs_are_refused_not_silently_priced()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => CostMath.Cost(-1, 15_000_000_000L));
        Assert.Throws<ArgumentOutOfRangeException>(() => CostMath.Cost(1_000, -1));
    }

    [Theory(DisplayName = "exact halves round to the even quotient")]
    [InlineData(5, 2, 2)]
    [InlineData(7, 2, 4)]
    [InlineData(1, 2, 0)]
    [InlineData(3, 2, 2)]
    [InlineData(-5, 2, -2)]
    [InlineData(-7, 2, -4)]
    public void exact_halves_round_to_the_even_quotient(long dividend, long divisor, long expected)
    {
        Assert.Equal((Int128)expected, CostMath.RoundHalfEvenDivide(dividend, divisor));
    }

    [Theory(DisplayName = "nanodollars format as exact dollars and cents")]
    [InlineData(0L, "$0.00")]
    [InlineData(1L, "$0.00")]
    [InlineData(999_999_999L, "$0.99")]
    [InlineData(1_234_567_890L, "$1.23")]
    [InlineData(-1_234_567_890L, "-$1.23")]
    [InlineData(12_350_000_000L, "$12.35")]
    public void nanodollars_format_as_dollars_and_cents_exactly(long nanos, string expected)
    {
        Assert.Equal(expected, new Nanodollars(nanos).FormatUsd());
    }

    [Fact(DisplayName = "the most negative nanodollar value formats without an absolute-value overflow")]
    public void the_most_negative_nanodollar_value_formats_without_an_absolute_value_overflow()
    {
        Assert.Equal("-$9223372036.85", new Nanodollars(long.MinValue).FormatUsd());
    }
}
