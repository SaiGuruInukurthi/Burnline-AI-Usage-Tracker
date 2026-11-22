//
//  ActivityTests.cs
//  Burnline (Windows port)
//
//  Copyright (C) 2026 Challapalli Harshavardhan Reddy
//  Licensed under the GNU Affero General Public License v3. See LICENSE and NOTICE.
//

using BurnlineCore.Models;
using BurnlineCore.Money;
using BurnlineCore.Time;
using BurnlineCore.Usage;
using Xunit;

namespace BurnlineCoreTests.Models;

public class ActivityTests
{
    private static long Epoch(int year, int month, int day) =>
        new DateTimeOffset(year, month, day, 0, 0, 0, TimeSpan.Zero).ToUnixTimeSeconds();

    private static LocalDay LocalDay(int year, int month, int day) =>
        new(new DateOnly(year, month, day), Epoch(year, month, day), Epoch(year, month, day) + 86_400);

    /// <summary>A day with the given quarter hours; the event counts only
    /// mark it active, as the streak rule reads the quarter hours.</summary>
    private static ActivityDay Day(int year, int month, int day, int quarterHours) =>
        new(LocalDay(year, month, day),
            new TimeWindow(Epoch(year, month, day), Epoch(year, month, day) + 86_400),
            new UsageTotals(quarterHours, TokenCounts.Zero, Nanodollars.Zero, 0, default),
            0, new Dictionary<string, UsageTotals>(), quarterHours);

    private static ActivityDay Counted(int index, int quarterHours = StreakRule.BaseQuarterHours) =>
        Day(2026, 10, 1 + index, quarterHours);

    [Fact]
    public void ACountedDayMeetsAnHourAndExtendsTheStreak()
    {
        var days = new[] { Counted(0), Counted(1), Counted(2) };

        var steps = StreakRule.Walk(days);

        Assert.Equal([
            new StreakRule.StreakStep(days[0], StreakRule.StreakOutcome.Counted(1), 4, 0),
            new StreakRule.StreakStep(days[1], StreakRule.StreakOutcome.Counted(2), 4, 0),
            new StreakRule.StreakStep(days[2], StreakRule.StreakOutcome.Counted(3), 4, 0),
        ], steps);
    }

    [Fact]
    public void AShortDayThatIsNotLastIsMissedAndResetsTheStreak()
    {
        var days = new[] { Counted(0), Day(2026, 10, 2, 1), Counted(2) };

        var steps = StreakRule.Walk(days);

        Assert.Equal(StreakRule.OutcomeKind.Missed, steps[1].Outcome.Kind);
        // The streak restarts: the day after is counted as the first of a new one.
        Assert.Equal(StreakRule.StreakOutcome.Counted(1), steps[2].Outcome);
    }

    [Fact]
    public void AShortTodayWaitsInsteadOfBreakingTheStreak()
    {
        var days = new[] { Counted(0), Day(2026, 10, 2, 1) };

        var steps = StreakRule.Walk(days);

        Assert.Equal(StreakRule.StreakOutcome.Waiting, steps[1].Outcome);
        Assert.Equal(4, steps[1].Required);
    }

    [Fact]
    public void AFreezeCoversAShortDayWithoutExtendingTheStreak()
    {
        var days = new List<ActivityDay>();
        for (var index = 0; index < 7; index++)
            days.Add(Counted(index));
        days.Add(Day(2026, 10, 8, 1));
        days.Add(Counted(8));

        var steps = StreakRule.Walk(days);

        // The seventh counted day earned the first freeze.
        Assert.Equal(1, steps[6].Freezes);
        // The short day spent it and kept the streak's length.
        Assert.Equal(StreakRule.StreakOutcome.Frozen, steps[7].Outcome);
        Assert.Equal(0, steps[7].Freezes);
        // The streak continues from seven, not eight.
        Assert.Equal(StreakRule.StreakOutcome.Counted(8), steps[8].Outcome);
    }

    [Fact]
    public void FreezesAreEarnedWeeklyAndCappedAtTwo()
    {
        var days = new List<ActivityDay>();
        for (var index = 0; index < 21; index++)
            days.Add(Counted(index));

        var steps = StreakRule.Walk(days);

        Assert.Equal(0, steps[5].Freezes);
        Assert.Equal(1, steps[6].Freezes);
        Assert.Equal(1, steps[12].Freezes);
        Assert.Equal(2, steps[13].Freezes);
        Assert.Equal(2, steps[20].Freezes);
    }

    [Fact]
    public void TheRequiredQuarterHoursRampEveryNinetyDaysUpToTwoHours()
    {
        Assert.Equal(4, StreakRule.Required(0));
        Assert.Equal(4, StreakRule.Required(89));
        Assert.Equal(5, StreakRule.Required(90));
        Assert.Equal(6, StreakRule.Required(180));
        Assert.Equal(8, StreakRule.Required(360));
        Assert.Equal(8, StreakRule.Required(10_000));

        // A streak long enough to ask for five sees it on the ninety-first day.
        var first = new DateTime(2026, 10, 1);
        var days = Enumerable.Range(0, 91).Select(index => new ActivityDay(
            LocalDayOf(first.AddDays(index)),
            new TimeWindow(0, 0), UsageTotals.Zero, 0,
            new Dictionary<string, UsageTotals>(), StreakRule.BaseQuarterHours)).ToList();
        var steps = StreakRule.Walk(days);
        Assert.Equal(4, steps[89].Required);
        Assert.Equal(5, steps[90].Required);
    }

    private static LocalDay LocalDayOf(DateTime date) =>
        new(new DateOnly(date.Year, date.Month, date.Day), 0, 0);

    [Fact]
    public void TheLatestOfEqualLongestRunsHoldsTheRecord()
    {
        var days = new List<ActivityDay>
        {
            Counted(0), Counted(1), Counted(2), Counted(3),
            Day(2026, 10, 5, 1), // missed, closes the first run
            Counted(6), Counted(7), Counted(8), Counted(9),
        };

        var streaks = new Streaks(days);

        Assert.Equal(2, streaks.Runs.Count);
        Assert.Equal(4, streaks.Longest);
        Assert.Equal(LocalDay(2026, 10, 10), streaks.LongestEnded);
        Assert.Equal(LocalDay(2026, 10, 10), streaks.Best!.End);
        Assert.Equal(LocalDay(2026, 10, 4), streaks.Runs[0].End);
        Assert.Equal(4, streaks.Current);
    }

    [Fact]
    public void ARunShorterThanAnHourNeverHoldsTheRecord()
    {
        var days = new List<ActivityDay> { Counted(0), Counted(1), Day(2026, 10, 3, 1) };

        var streaks = new Streaks(days);

        Assert.Null(streaks.Best);
        Assert.Equal(0, streaks.Longest);
        // The run itself is still listed.
        Assert.Equal(2, streaks.Runs[0].Length);
    }

    [Fact]
    public void AWaitingTodayKeepsTheCurrentStreakStandingOnYesterday()
    {
        var days = new List<ActivityDay>
        {
            Counted(0), Counted(1), Counted(2), Counted(3), Day(2026, 10, 5, 2),
        };

        var streaks = new Streaks(days);

        Assert.Equal(4, streaks.Current);
        Assert.False(streaks.TodayCounts);
        Assert.Equal(2, streaks.TodayQuarterHours);
        Assert.Equal(4, streaks.TodayRequired);
        // The open run is the last one listed.
        Assert.Equal(4, streaks.Runs[^1].Length);
        Assert.Equal(LocalDay(2026, 10, 4), streaks.Runs[^1].End);
    }

    [Fact]
    public void TodaysFiguresReadFromTheLastDayAndItsStep()
    {
        var days = new List<ActivityDay> { Counted(0), Day(2026, 10, 2, 1) };

        var streaks = new Streaks(days);

        Assert.Equal(1, streaks.Current);
        Assert.Equal(1, streaks.TodayQuarterHours);
        Assert.Equal(4, streaks.TodayRequired);
        Assert.Equal(0, streaks.Freezes);
    }

    [Fact]
    public void NoDaysLeavesTheStreakAtItsFloor()
    {
        var streaks = new Streaks(Array.Empty<ActivityDay>());

        Assert.Equal(0, streaks.Current);
        Assert.Equal(0, streaks.Longest);
        Assert.Null(streaks.LongestEnded);
        Assert.Null(streaks.Best);
        Assert.Empty(streaks.Runs);
        Assert.False(streaks.TodayCounts);
        Assert.Equal(0, streaks.TodayQuarterHours);
        Assert.Equal(StreakRule.BaseQuarterHours, streaks.TodayRequired);
        Assert.Equal(0, streaks.CountedThisMonth);
        Assert.Equal(0, streaks.CountedThisYear);
    }

    [Fact]
    public void CountedDaysThisMonthAndYearFollowTheLastDaysCalendar()
    {
        var days = new List<ActivityDay>
        {
            Day(2026, 10, 30, 4), // counted, another month
            Day(2026, 11, 28, 4), // counted
            Day(2026, 11, 29, 4), // counted
            Day(2026, 11, 30, 1), // today, waiting
        };

        var streaks = new Streaks(days);

        Assert.Equal(2, streaks.CountedThisMonth);
        Assert.Equal(3, streaks.CountedThisYear);
    }

    [Fact]
    public void ZeroIsLevelZeroAndAnEmptyRangeNeverColorsADay()
    {
        var empty = new HeatmapScale([]);
        Assert.Equal(0, empty.Level(5));

        var zeros = new HeatmapScale([0, 0, 0]);
        Assert.Equal(0, zeros.Level(0));
    }

    [Fact]
    public void HeatLevelsFollowTheRankOfTheDaysValue()
    {
        var scale = new HeatmapScale(Enumerable.Range(1, 10).Select(value => (double)value));

        // Ten distinct values: the integer division of the rank splits them
        // into 1-2, 3-5, 6-7 and 8-10, with the busiest always on top.
        Assert.Equal(1, scale.Level(1));
        Assert.Equal(1, scale.Level(2));
        Assert.Equal(2, scale.Level(3));
        Assert.Equal(2, scale.Level(5));
        Assert.Equal(3, scale.Level(6));
        Assert.Equal(3, scale.Level(7));
        Assert.Equal(4, scale.Level(8));
        Assert.Equal(4, scale.Level(10));
    }

    [Fact]
    public void AValueBetweenTwoPresentValuesTakesTheHigherOnesLevel()
    {
        var scale = new HeatmapScale(Enumerable.Range(1, 10).Select(value => (double)value));

        // 5.5 sits between 5 and 6, and shares 6's level.
        Assert.Equal(scale.Level(6), scale.Level(5.5));
        Assert.Equal(3, scale.Level(5.5));
    }

    [Fact]
    public void ARangeWithRemaindersStillRanksEveryDay()
    {
        var scale = new HeatmapScale([3.0, 1.0, 2.0]);

        // Three values: the integer division of two-thirds and one-third
        // leaves 1 on level 2, 2 on level 3, and 3 on the top.
        Assert.Equal(2, scale.Level(1));
        Assert.Equal(3, scale.Level(2));
        Assert.Equal(4, scale.Level(3));
    }

    [Fact]
    public void ASingleDistinctValueIsAlwaysTheTopLevel()
    {
        var scale = new HeatmapScale([7, 7, 7]);

        Assert.Equal(4, scale.Level(7));
    }
}
