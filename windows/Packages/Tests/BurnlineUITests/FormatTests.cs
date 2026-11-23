//
//  FormatTests.cs
//  Burnline (Windows port)
//
//  Copyright (C) 2026 Challapalli Harshavardhan Reddy
//  Licensed under the GNU Affero General Public License v3. See LICENSE and NOTICE.
//

using System.Globalization;
using BurnlineCore.Money;
using BurnlineCore.Providers;
using BurnlineUI;
using Xunit;

namespace BurnlineUITests;

public sealed class FormatTests
{
    [Theory(DisplayName = "Token figures read the way the tray reads them")]
    [InlineData(842, "842")]
    [InlineData(12_400, "12.4K")]
    [InlineData(18_600_000, "18.6M")]
    [InlineData(1_200_000_000, "1.2B")]
    [InlineData(999, "999")]
    [InlineData(999_949, "999.9K")]
    [InlineData(999_950, "1M")]
    public void token_figures(long count, string expected) =>
        Assert.Equal(expected, Format.Tokens(count));

    [Fact(DisplayName = "Cost formats in the locale, USD always")]
    public void cost_formats_usd()
    {
        var culture = CultureInfo.GetCultureInfo("en-US");
        Assert.Equal("$12.84", Format.Cost(new Nanodollars(12_840_000_000), culture));
        Assert.Equal("$1,240.00", Format.Cost(new Nanodollars(1_240_000_000_000), culture));
        Assert.Equal("$0.00", Format.Cost(Nanodollars.Zero, culture));
    }

    [Theory(DisplayName = "Dashboard figures carry up to three significant figures without trailing zeros")]
    [InlineData(842, "842")]
    [InlineData(44_400, "44.4K")]
    [InlineData(1_540_000, "1.54M")]
    [InlineData(135_000_000, "135M")]
    [InlineData(5_980_000_000, "5.98B")]
    [InlineData(7_000, "7K")]
    [InlineData(999_600_000, "1B")]
    public void dashboard_figures(long count, string expected) =>
        Assert.Equal(expected, Format.Figure(count));

    [Theory(DisplayName = "Percentages round to the whole")]
    [InlineData(77.6, "78%")]
    [InlineData(0, "0%")]
    [InlineData(100, "100%")]
    public void percentages_round(double value, string expected) =>
        Assert.Equal(expected, Format.Percent(value));

    [Theory(DisplayName = "Shares of a whole carry one decimal place")]
    [InlineData(0.0, "0%")]
    [InlineData(-0.5, "0%")]
    [InlineData(0.0005, "<0.1%")]
    [InlineData(0.263, "26.3%")]
    [InlineData(1.0, "100.0%")]
    public void shares_carry_one_decimal(double fraction, string expected) =>
        Assert.Equal(expected, Format.Share(fraction));

    [Theory(DisplayName = "Axis labels pick the shape the axis can afford")]
    [InlineData(0, "0")]
    [InlineData(150, "$150")]
    [InlineData(2.5, "$2.50")]
    [InlineData(300_000_000, "$300M")]
    public void axis_labels(double dollars, string expected) =>
        Assert.Equal(expected, Format.AxisCost(dollars));

    [Fact(DisplayName = "Claude's quota is named for the whole account, Codex's for Codex")]
    public void quota_labels()
    {
        Assert.Equal("Claude", Format.QuotaLabel("claude_code"));
        Assert.Equal("Codex", Format.QuotaLabel("codex"));
    }
}
