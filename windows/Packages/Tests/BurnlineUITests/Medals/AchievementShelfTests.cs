//
//  AchievementShelfTests.cs
//  Burnline (Windows port)
//
//  Copyright (C) 2026 Challapalli Harshavardhan Reddy
//  Licensed under the GNU Affero General Public License v3. See LICENSE and NOTICE.
//

using Xunit;
using System.Globalization;
using BurnlineCore.Models;
using BurnlineCore.Providers;
using BurnlineCore.Time;
using BurnlineCore.Usage;
using BurnlineServices.Aggregation;
using BurnlineUI.Medals;

namespace BurnlineUITests.Medals;

public sealed class AchievementShelfTests
{
    private static ActivitySnapshot Snapshot(
        IReadOnlyList<AchievementBadge> catalogue,
        IReadOnlyList<Achievement>? achievements = null,
        IReadOnlyList<AchievementProgress>? progress = null,
        Streaks? streaks = null) =>
        new([], streaks ?? new Streaks([]), UsageTotals.Zero, catalogue,
            achievements ?? [], progress ?? [], null, null, []);

    private static Achievement Achievement(AchievementKind kind, string tier, long awardedAt) =>
        new(kind, tier, null, 0, awardedAt);

    private static LocalDay Day(int index) =>
        new(new DateOnly(2026, 11, 1).AddDays(index), 0, 86_400);

    private static ActivityDay Active(int index) => new(
        Day(index), new TimeWindow(0, 86_400), UsageTotals.Zero, 0,
        new Dictionary<string, UsageTotals>(), 4);

    private static IReadOnlyList<AchievementBadge> Volume() =>
        new AchievementShelf(Snapshot(AchievementBadge.Catalogue(ProviderKeys.All)))
            .Badges(AchievementCategory.Volume);

    private static AchievementBadge LadderBadge(char letter) => new(
        AchievementKind.LifetimeTokens, letter.ToString(), Metal.Bronze, 1, null,
        $"medal {letter}", "requirement", false, null);

    private static IReadOnlyList<AchievementBadge> Ladder() =>
        "abcdefghij".Select(LadderBadge).ToList();

    [Fact(DisplayName = "A shelf of eight or fewer shows whole")]
    public void Small_shelf_shows_whole()
    {
        var badges = Ladder().Take(8).ToList();
        var window = AchievementShelf.Window(badges, 8, _ => false);

        Assert.Equal(badges, window);
    }

    [Fact(DisplayName = "The window opens on the first unearned medal")]
    public void Window_opens_on_the_frontier()
    {
        var badges = Ladder();
        Assert.Equal(10, badges.Count);

        var allUnearned = AchievementShelf.Window(badges, 8, _ => false);
        Assert.Equal(badges.Take(8), allUnearned);

        var three = badges.Take(3).ToHashSet();
        var early = AchievementShelf.Window(badges, 8, three.Contains);
        Assert.Equal(badges.Take(8), early);

        var six = badges.Take(6).ToHashSet();
        var middle = AchievementShelf.Window(badges, 8, six.Contains);
        Assert.Equal(badges.Skip(2).Take(8), middle);

        var all = AchievementShelf.Window(badges, 8, _ => true);
        Assert.Equal(badges.Skip(2), all);
    }

    [Fact(DisplayName = "Repeatable medals keep every instance under one badge")]
    public void Repeatable_medals_group_under_one_badge()
    {
        var catalogue = AchievementBadge.Catalogue(ProviderKeys.All);
        var shelf = new AchievementShelf(Snapshot(catalogue, [
            Achievement(AchievementKind.PerfectWeek, "2026-05-31", 1_790_000_000),
            Achievement(AchievementKind.PerfectWeek, "2026-06-07", 1_790_500_000),
        ]));

        var badge = catalogue.First(b => b.Kind == AchievementKind.PerfectWeek);
        Assert.Equal(2, shelf.Earned(badge).Count);
        Assert.Equal(1, shelf.EarnedCount);
    }

    [Fact(DisplayName = "A streak medal counts every run that reached it")]
    public void Streak_medal_counts_every_reaching_run()
    {
        // Three active days, a quiet day, two active days: runs of 3 and 2.
        var quiet = new ActivityDay(
            Day(3), new TimeWindow(0, 86_400), UsageTotals.Zero, 0,
            new Dictionary<string, UsageTotals>(), 0);
        var days = new List<ActivityDay> { Active(0), Active(1), Active(2), quiet, Active(4), Active(5) };
        var catalogue = AchievementBadge.Catalogue(ProviderKeys.All);
        var shelf = new AchievementShelf(Snapshot(catalogue, streaks: new Streaks(days)));

        var three = catalogue.First(b => b.Kind == AchievementKind.Streak && b.Threshold == 3);
        var seven = catalogue.First(b => b.Kind == AchievementKind.Streak && b.Threshold == 7);

        Assert.Equal(1, shelf.Reached(three));
        Assert.Equal(0, shelf.Reached(seven));
        Assert.Equal(3, shelf.LongestStreak);
    }

    [Fact(DisplayName = "An earned medal is made of its stone or its metal")]
    public void Material_is_stone_or_metal()
    {
        var catalogue = AchievementBadge.Catalogue(ProviderKeys.All);
        var shelf = new AchievementShelf(Snapshot(catalogue));

        var monthly = catalogue.First(b => b.Kind == AchievementKind.Monthly);
        var ladder = catalogue.First(b => b.Kind == AchievementKind.LifetimeTokens && b.Grade == 2 && b.Metal == Metal.Gold);

        Assert.Equal(MetalPalette.StoneName(monthly.Stone!.Value), shelf.Material(monthly));
        Assert.Equal("Gold II", shelf.Material(ladder));
    }

    [Fact(DisplayName = "A repeatable medal's title names its period")]
    public void Repeatable_title_names_its_period()
    {
        var catalogue = AchievementBadge.Catalogue(ProviderKeys.All);
        var shelf = new AchievementShelf(Snapshot(catalogue, [
            Achievement(AchievementKind.Monthly, "2026-11", 1_796_000_000),
            Achievement(AchievementKind.PerfectWeek, "2026-05-31", 1_790_000_000),
            Achievement(AchievementKind.YearOfBuilding, "2026", 1_790_000_000),
            Achievement(AchievementKind.FoundingYear, "2026", 1_790_000_000),
        ]));

        var monthly = shelf.Achievements[0];
        var week = shelf.Achievements[1];
        var year = shelf.Achievements[2];
        var single = shelf.Achievements[3];

        var november = CultureInfo.CurrentCulture.DateTimeFormat.MonthNames[10];
        Assert.Equal($"{shelf.BadgeFor(monthly)!.Title} · {november} 2026", shelf.Title(monthly));
        Assert.Equal($"{shelf.BadgeFor(week)!.Title} · week of {AchievementText.Day("2026-05-31")}", shelf.Title(week));
        Assert.EndsWith(" · 2026", shelf.Title(year));
        Assert.Equal(shelf.BadgeFor(single)!.Title, shelf.Title(single));
    }

    [Fact(DisplayName = "The tally counts metals in order, skipping empty ones")]
    public void Tally_skips_empty_metals()
    {
        var catalogue = AchievementBadge.Catalogue(ProviderKeys.All);
        var shelf = new AchievementShelf(Snapshot(catalogue, [
            Achievement(AchievementKind.LifetimeTokens, "1000000", 1_790_000_000),
            Achievement(AchievementKind.LifetimeTokens, "50000000", 1_790_000_000),
            Achievement(AchievementKind.Monthly, "2026-09", 1_790_000_000),
        ]));

        var tally = shelf.Tally();

        Assert.Equal(new[] { Metal.Bronze, Metal.Gold }, tally.Select(entry => entry.Metal));
        Assert.Equal(new[] { 2, 1 }, tally.Select(entry => entry.Count));
    }

    [Fact(DisplayName = "Progress is found by its badge")]
    public void Progress_is_found_by_badge()
    {
        var catalogue = AchievementBadge.Catalogue(ProviderKeys.All);
        var streak = catalogue.First(b => b.Kind == AchievementKind.Streak && b.Threshold == 7);
        var shelf = new AchievementShelf(Snapshot(catalogue,
            progress: [new AchievementProgress(streak, 5, 7)]));

        Assert.Equal(5, shelf.ProgressOf(streak)!.Current);
        Assert.Null(shelf.ProgressOf(catalogue.First(b => b.Kind == AchievementKind.Landmark)));
    }

    [Fact(DisplayName = "The page's shelves omit the monthly card")]
    public void Categories_omit_monthly()
    {
        Assert.Equal(9, AchievementShelf.Categories.Count);
        Assert.DoesNotContain(AchievementCategory.Monthly, AchievementShelf.Categories);
        Assert.Equal(AchievementCategory.Volume, AchievementShelf.Categories[0]);
        Assert.Equal(AchievementCategory.Limited, AchievementShelf.Categories[^1]);
    }

    [Fact(DisplayName = "An unknown medal has no badge and is left off the shelf")]
    public void Unmatched_medals_are_left_off()
    {
        // A catalogue that knows no landmark badge.
        var reduced = AchievementBadge.Catalogue(ProviderKeys.All)
            .Where(b => b.Category != AchievementCategory.Landmarks)
            .ToList();
        var shelf = new AchievementShelf(Snapshot(reduced, [
            Achievement(AchievementKind.Landmark, "56000000", 1_790_000_000),
        ]));

        Assert.Null(shelf.BadgeFor(shelf.Achievements[0]));
        Assert.Equal(0, shelf.EarnedCount);
        Assert.Equal(AchievementKind.Landmark.Raw(), shelf.Title(shelf.Achievements[0]));
    }
}
