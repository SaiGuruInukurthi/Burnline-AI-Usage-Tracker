//
//  RetentionTests.cs
//  Burnline (Windows port)
//
//  Copyright (C) 2026 Challapalli Harshavardhan Reddy
//  Licensed under the GNU Affero General Public License v3. See LICENSE and NOTICE.
//

using BurnlineCore.Models;
using Xunit;

namespace BurnlineCoreTests.Models;

public sealed class RetentionTests
{
    [Theory]
    [InlineData(90, 7_776_000L)]
    [InlineData(180, 15_552_000L)]
    [InlineData(365, 31_536_000L)]
    [InlineData(0, -1L)]
    public void The_detail_window_in_seconds(int days, long seconds)
    {
        var retention = DetailRetentionExtensions.FromDays(days);
        var window = retention.WindowSeconds();
        Assert.Equal(days == 0 ? null : seconds, window);
    }

    [Fact(DisplayName = "The default detail window keeps half a year")]
    public void TheDefaultDetailWindowKeepsHalfAYear()
    {
        Assert.Equal(DetailRetention.HalfYear, DetailRetentionExtensions.Default);
        Assert.Equal(15_552_000L, DetailRetention.HalfYear.WindowSeconds());
    }

    [Theory]
    [InlineData(45, 180)]
    [InlineData(90, 90)]
    [InlineData(-7, 180)]
    public void An_offered_detail_setting_falls_back_to_the_default(int offered, int expectedDays)
    {
        Assert.Equal(expectedDays, (int)DetailRetentionExtensions.FromDays(offered));
    }

    [Theory]
    [InlineData(0, -1L)]
    [InlineData(1, 31_536_000L)]
    [InlineData(2, 63_072_000L)]
    [InlineData(5, 157_680_000L)]
    public void The_history_span_in_seconds(int years, long seconds)
    {
        var retention = HistoryRetentionExtensions.FromYears(years);
        var window = retention.WindowSeconds();
        Assert.Equal(years == 0 ? null : seconds, window);
    }

    [Fact(DisplayName = "Lifetime history is the default: nothing is deleted unless asked")]
    public void LifetimeHistoryIsTheDefault()
    {
        Assert.Equal(HistoryRetention.Forever, HistoryRetentionExtensions.Default);
        Assert.Null(HistoryRetention.Forever.WindowSeconds());
    }

    [Fact(DisplayName = "An unoffered history span falls back to keeping everything")]
    public void AnUnofferedHistorySpanFallsBackToKeepingEverything()
    {
        Assert.Equal(HistoryRetention.Forever, HistoryRetentionExtensions.FromYears(3));
        Assert.Equal(HistoryRetention.OneYear, HistoryRetentionExtensions.FromYears(1));
    }
}
