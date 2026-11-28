//
//  FoundMedalsTests.cs
//  Burnline (Windows port)
//
//  Copyright (C) 2026 Challapalli Harshavardhan Reddy
//  Licensed under the GNU Affero General Public License v3. See LICENSE and NOTICE.
//

using Xunit;
using BurnlineCore.Models;
using BurnlineUI.Medals;

namespace BurnlineUITests.Medals;

public sealed class FoundMedalsTests
{
    // A small catalogue: three categories, graded and ungraded metals.
    private static AchievementBadge Badge(
        AchievementKind kind, Metal metal, int? grade, string category, string? tier = null) =>
        new(kind, tier, metal, grade, null, $"{kind.Raw()} {metal} {grade}", "requirement", false, null);

    private static readonly IReadOnlyList<AchievementBadge> Catalogue =
    [
        Badge(AchievementKind.Streak, Metal.Gold, 1, "streaks", "3"),
        Badge(AchievementKind.Streak, Metal.Platinum, 2, "streaks", "7"),
        Badge(AchievementKind.LifetimeTokens, Metal.Gold, 1, "volume", "1000000"),
        Badge(AchievementKind.LifetimeTokens, Metal.Bronze, 1, "volume", "10000"),
        Badge(AchievementKind.NightOwl, Metal.Silver, null, "sessions", "1"),
        Badge(AchievementKind.DeepDive, Metal.Gold, 2, "explorer", "1000000000"),
    ];

    private static Achievement Found(AchievementKind kind, string tier, long awardedAt) =>
        new(kind, tier, null, 0, awardedAt);

    [Fact(DisplayName = "Found medals rank by metal, then grade, then latest")]
    public void Found_medals_rank_by_metal_grade_and_date()
    {
        var found = new List<Achievement>
        {
            Found(AchievementKind.NightOwl, "1", 1_790_000_000),
            Found(AchievementKind.LifetimeTokens, "1000000", 1_790_000_050),
            Found(AchievementKind.Streak, "7", 1_790_000_100),
        };

        var picked = FoundMedals.Significant(found, Catalogue, count: 3);

        Assert.Equal(
            new[] { AchievementKind.Streak, AchievementKind.LifetimeTokens, AchievementKind.NightOwl },
            picked.Select(medal => medal.Achievement.Kind));
    }

    [Fact(DisplayName = "The same metal ranks the higher grade first, then the later award")]
    public void Same_metal_ranks_grade_then_date()
    {
        var found = new List<Achievement>
        {
            Found(AchievementKind.Streak, "3", 1_790_000_100),
            Found(AchievementKind.Streak, "7", 1_790_000_050),
        };

        var picked = FoundMedals.Significant(found, Catalogue, count: 2);

        Assert.Equal("7", picked[0].Achievement.Tier);
    }

    [Fact(DisplayName = "One category is shown before a second from any")]
    public void One_category_before_a_second()
    {
        // The two finest are both streaks; the third pick must be another shelf.
        var found = new List<Achievement>
        {
            Found(AchievementKind.Streak, "7", 1_790_000_300),
            Found(AchievementKind.Streak, "3", 1_790_000_200),
            Found(AchievementKind.LifetimeTokens, "1000000", 1_790_000_100),
            Found(AchievementKind.NightOwl, "1", 1_790_000_000),
        };

        var picked = FoundMedals.Significant(found, Catalogue, count: 3);

        Assert.Equal(AchievementKind.Streak, picked[0].Achievement.Kind);
        Assert.Equal(AchievementKind.LifetimeTokens, picked[1].Achievement.Kind);
        Assert.Equal(AchievementKind.NightOwl, picked[2].Achievement.Kind);
    }

    [Fact(DisplayName = "The count caps what is picked and the rest wait on the shelves")]
    public void Count_caps_the_picks()
    {
        var found = new List<Achievement>
        {
            Found(AchievementKind.Streak, "7", 1_790_000_300),
            Found(AchievementKind.LifetimeTokens, "1000000", 1_790_000_200),
        };

        var picked = FoundMedals.Significant(found, Catalogue, count: 1);

        Assert.Single(picked);
        Assert.Equal(AchievementKind.Streak, picked[0].Achievement.Kind);
    }

    [Fact(DisplayName = "A medal the catalogue does not know is left out")]
    public void Unknown_medals_are_left_out()
    {
        var found = new List<Achievement>
        {
            Found(AchievementKind.HotCache, "2026-05-31", 1_790_000_300),
            Found(AchievementKind.NightOwl, "1", 1_790_000_000),
        };

        var picked = FoundMedals.Significant(found, Catalogue, count: 4);

        Assert.Single(picked);
        Assert.Equal(AchievementKind.NightOwl, picked[0].Achievement.Kind);
    }

    [Fact(DisplayName = "Four medals are shown by default")]
    public void Four_are_shown_by_default()
    {
        Assert.Equal(4, FoundMedals.Shown);
    }
}
