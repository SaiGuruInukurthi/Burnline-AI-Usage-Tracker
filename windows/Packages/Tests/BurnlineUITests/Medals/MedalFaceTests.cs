//
//  MedalFaceTests.cs
//  Burnline (Windows port)
//
//  Copyright (C) 2026 Challapalli Harshavardhan Reddy
//  Licensed under the GNU Affero General Public License v3. See LICENSE and NOTICE.
//

using Xunit;
using BurnlineCore.Models;
using BurnlineUI.Medals;

namespace BurnlineUITests.Medals;

public sealed class MedalFaceTests
{
    private static AchievementBadge Badge(AchievementKind kind, string? tier = "1", long? threshold = null,
                                          int? grade = null, Metal metal = Metal.Gold) =>
        new(kind, tier, metal, grade, null, "Title", "Requirement", false, threshold);

    [Fact(DisplayName = "A streak medal strikes its figure under the calendar")]
    public void A_streak_medal_strikes_its_figure()
    {
        var face = MedalFace.From(Badge(AchievementKind.Streak, threshold: 30, grade: 2));

        Assert.Equal(MedalSymbol.Calendar, face.Symbol);
        Assert.Equal("30", face.Label);
        Assert.Equal(2, face.Grade);
    }

    [Fact(DisplayName = "A ladder medal's figure is written the compact way")]
    public void A_ladder_medals_figure_is_written_compactly()
    {
        var face = MedalFace.From(Badge(AchievementKind.LifetimeTokens, threshold: 1_000_000));

        Assert.Equal(MedalSymbol.Flame, face.Symbol);
        Assert.Equal("1M", face.Label);
    }

    [Fact(DisplayName = "A landmark medal draws the landmark and its height")]
    public void A_landmark_medal_draws_the_landmark_and_its_height()
    {
        var pisa = Landmark.All[0];
        var face = MedalFace.From(Badge(AchievementKind.Landmark,
            tier: pisa.Tokens.ToString(System.Globalization.CultureInfo.InvariantCulture)));

        Assert.Equal(MedalSymbol.Building, face.Symbol);
        Assert.Equal("56m", face.Label);
        Assert.Same(pisa, face.LandmarkArt);
    }

    [Theory(DisplayName = "A Cache Master medal strikes the span its tier reached")]
    [InlineData(7L, "1W")]
    [InlineData(30L, "1MO")]
    [InlineData(365L, "1Y")]
    [InlineData(730L, "2Y")]
    public void A_cache_master_medal_strikes_its_span(long days, string span)
    {
        var face = MedalFace.From(Badge(AchievementKind.CacheMaster, threshold: days));

        Assert.Equal(MedalSymbol.BoltCircle, face.Symbol);
        Assert.Equal(span, face.Label);
    }

    [Fact(DisplayName = "The short faces carry their figures their own way")]
    public void The_short_faces_carry_their_figures()
    {
        Assert.Equal("30D", MedalFace.From(Badge(AchievementKind.Comeback, threshold: 30)).Label);
        Assert.Equal("$50", MedalFace.From(Badge(AchievementKind.CacheSavings, threshold: 50)).Label);
        Assert.Equal("2W", MedalFace.From(Badge(AchievementKind.SteadyHand, threshold: 2)).Label);
        Assert.Equal("5", MedalFace.From(Badge(AchievementKind.ModelHopper)).Label);
        Assert.Equal("2", MedalFace.From(Badge(AchievementKind.ProvidersInADay, tier: "2")).Label);
        Assert.Equal("2026", MedalFace.From(Badge(AchievementKind.FoundingYear, tier: "2026")).Label);
        Assert.Null(MedalFace.From(Badge(AchievementKind.Odometer, threshold: null)).Label);
    }

    [Fact(DisplayName = "A monthly medal takes the scheduled challenge's symbol and month")]
    public void A_monthly_medal_takes_its_challenges_symbol_and_month()
    {
        var face = MedalFace.From(Badge(AchievementKind.Monthly, tier: "2026-11"));

        // November 2026 is Showing Up.
        Assert.Equal(MedalSymbol.Calendar, face.Symbol);
        Assert.Equal("NOV", face.Label);
    }

    [Fact(DisplayName = "A monthly medal outside the schedule keeps the month and the flag")]
    public void A_monthly_medal_outside_the_schedule_keeps_the_month_and_the_flag()
    {
        var face = MedalFace.From(Badge(AchievementKind.Monthly, tier: "2025-01"));

        Assert.Equal(MedalSymbol.Flag, face.Symbol);
        Assert.Equal("JAN", face.Label);
    }

    [Fact(DisplayName = "The remaining singles strike their own symbols")]
    public void The_remaining_singles_strike_their_symbols()
    {
        Assert.Equal(MedalSymbol.Flask, MedalFace.From(Badge(AchievementKind.AlphaTester, tier: "0.1")).Symbol);
        Assert.Equal(MedalSymbol.Cake, MedalFace.From(Badge(AchievementKind.Anniversary)).Symbol);
        Assert.Equal(MedalSymbol.Hammer, MedalFace.From(Badge(AchievementKind.YearOfBuilding, tier: "2026")).Symbol);
        Assert.Equal(MedalSymbol.Cpu, MedalFace.From(Badge(AchievementKind.ModelHopper)).Symbol);
        Assert.Equal(MedalSymbol.GaugeOpen, MedalFace.From(Badge(AchievementKind.Odometer)).Symbol);
    }

    [Theory(DisplayName = "A height is written short and lower case")]
    [InlineData(330.0, "330m")]
    [InlineData(56.0, "56m")]
    [InlineData(8_849.0, "8.8km")]
    [InlineData(408_000.0, "408km")]
    public void A_height_is_written_short(double meters, string written) =>
        Assert.Equal(written, AchievementFace.Height(meters));

    [Theory(DisplayName = "A month label is the month's short name, upper case")]
    [InlineData("2026-11", "NOV")]
    [InlineData("2026-01", "JAN")]
    [InlineData("2026-13", null)]
    [InlineData("nonsense", null)]
    public void A_month_label_is_the_months_short_name(string tier, string? label) =>
        Assert.Equal(label, AchievementFace.MonthLabel(tier));

    [Theory(DisplayName = "A challenge's symbol is its own")]
    [InlineData(MonthlyChallengeKind.UnderTheLimit, MedalSymbol.GaugeNeedle)]
    [InlineData(MonthlyChallengeKind.LightsOut, MedalSymbol.MoonZzz)]
    [InlineData(MonthlyChallengeKind.CalmLimits, MedalSymbol.Leaf)]
    [InlineData(MonthlyChallengeKind.OneThingWell, MedalSymbol.Target)]
    public void A_challenges_symbol_is_its_own(MonthlyChallengeKind kind, MedalSymbol symbol) =>
        Assert.Equal(symbol, AchievementFace.ChallengeSymbol(kind));
}
