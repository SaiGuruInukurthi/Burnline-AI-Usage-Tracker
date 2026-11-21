//
//  NanodollarsTests.cs
//  Burnline (Windows port)
//
//  Copyright (C) 2026 Challapalli Harshavardhan Reddy
//  Licensed under the GNU Affero General Public License v3. See LICENSE and NOTICE.
//

using BurnlineCore.Money;
using Xunit;

namespace BurnlineCoreTests.Money;

public sealed class NanodollarsTests
{
    [Fact(DisplayName = "a plain decimal dollar string parses exactly")]
    public void a_plain_decimal_dollar_string_parses_exactly()
    {
        Assert.Equal(15_000_000_000L, Nanodollars.FromDecimalString("15")!.Value.Value);
        Assert.Equal(300_000_000L, Nanodollars.FromDecimalString("0.30")!.Value.Value);
        Assert.Equal(12_500_000_000L, Nanodollars.FromDecimalString("12.5")!.Value.Value);
        Assert.Equal(100_000_000L, Nanodollars.FromDecimalString("0.1")!.Value.Value);
        Assert.Equal(1L, Nanodollars.FromDecimalString("0.000000001")!.Value.Value);
        Assert.Equal(0L, Nanodollars.FromDecimalString("0")!.Value.Value);
        // Leading zeros are notation, not value.
        Assert.Equal(300_000_000L, Nanodollars.FromDecimalString("00.30")!.Value.Value);
    }

    [Fact(DisplayName = "a negative amount parses exactly")]
    public void a_negative_amount_parses_exactly()
    {
        Assert.Equal(-1_500_000_000L, Nanodollars.FromDecimalString("-1.5")!.Value.Value);
        Assert.Equal(-300_000_000L, Nanodollars.FromDecimalString("-0.30")!.Value.Value);
        Assert.Equal(0L, Nanodollars.FromDecimalString("-0")!.Value.Value);
    }

    [Fact(DisplayName = "anything that is not a plain decimal is refused")]
    public void anything_that_is_not_a_plain_decimal_is_refused()
    {
        Assert.Null(Nanodollars.FromDecimalString(""));
        Assert.Null(Nanodollars.FromDecimalString("."));
        Assert.Null(Nanodollars.FromDecimalString("-."));
        Assert.Null(Nanodollars.FromDecimalString("1."));
        Assert.Null(Nanodollars.FromDecimalString(".5"));
        Assert.Null(Nanodollars.FromDecimalString("-.5"));
        Assert.Null(Nanodollars.FromDecimalString("1e5"));
        Assert.Null(Nanodollars.FromDecimalString("+1"));
        Assert.Null(Nanodollars.FromDecimalString("1 000"));
        Assert.Null(Nanodollars.FromDecimalString("1,5"));
        Assert.Null(Nanodollars.FromDecimalString("12.34.5"));
        // A tenth fractional digit would need rounding, so the price would not be exact.
        Assert.Null(Nanodollars.FromDecimalString("0.0000000001"));
        // Unicode digits are digits to char.IsDigit but not to a price.
        Assert.Null(Nanodollars.FromDecimalString("١٢"));
        Assert.Null(Nanodollars.FromDecimalString("٣.٥"));
    }

    [Fact(DisplayName = "an amount beyond the range is refused, never wrapped")]
    public void an_amount_beyond_the_range_is_refused_never_wrapped()
    {
        // The largest representable dollar amount, accepted exactly.
        Assert.Equal(long.MaxValue, Nanodollars.FromDecimalString("9223372036.854775807")!.Value.Value);
        Assert.Null(Nanodollars.FromDecimalString("9223372036.854775808"));
        Assert.Null(Nanodollars.FromDecimalString("9223372038"));
        Assert.Null(Nanodollars.FromDecimalString("99999999999999999999"));
    }
}
