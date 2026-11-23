//
//  MonthlyChallengeTests.cs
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

public sealed class MonthlyChallengeTests
{
    // Anchors: whole UTC midnights.
    private const long September1 = 1_788_220_800;   // 2026-09-01
    private const long October1 = 1_790_812_800;     // 2026-10-01
    private const long November1 = 1_793_491_200;    // 2026-11-01
    private const long December1 = 1_796_083_200;    // 2026-12-01
    private const long January1TwentySeven = 1_797_532_800; // 2027-01-01
    private const long May1 = 1_795_251_200;         // 2027-05-01
    private const long October1TwentySeven = 1_794_166_400; // 2027-10-01
    private const long November1TwentySeven = 1_796_844_800; // 2027-11-01
    private const long January1TwentyNine = 1_834_668_800;  // 2029-01-01

    private static readonly LocalCalendar Utc = new(TimeZoneInfo.Utc);

    private static ActivityDay Active(int year, int month, int day,
        long input = 300_000, long cached = 700_000)
    {
        var date = new DateOnly(year, month, day);
        var start = new DateTimeOffset(date.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero)
            .ToUnixTimeSeconds();
        return new ActivityDay(
            new LocalDay(date, start, start + 86_400),
            new TimeWindow(start, start + 86_400),
            new UsageTotals(1, new TokenCounts(input, cached, 0, 0, 100_000),
                Nanodollars.Zero, 0, default),
            0, new Dictionary<string, UsageTotals>(), 0);
    }

    private static ActivityDay Quiet(int year, int month, int day)
    {
        var date = new DateOnly(year, month, day);
        var start = new DateTimeOffset(date.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero)
            .ToUnixTimeSeconds();
        return new ActivityDay(
            new LocalDay(date, start, start + 86_400),
            new TimeWindow(start, start + 86_400),
            UsageTotals.Zero,
            0, new Dictionary<string, UsageTotals>(), 0);
    }

    private static List<ActivityDay> Span(int year, int month, int firstDay, int count,
        Func<int, bool> active)
    {
        var days = new List<ActivityDay>();
        for (var offset = 0; offset < count; offset++)
        {
            var date = new DateOnly(year, month, firstDay).AddDays(offset);
            days.Add(active(date.Day)
                ? Active(date.Year, date.Month, date.Day)
                : Quiet(date.Year, date.Month, date.Day));
        }
        return days;
    }

    private static AchievementHistory History(List<ActivityDay> days, long now,
        IReadOnlyList<AchievementHistory.Session>? sessions = null,
        IReadOnlyList<AchievementHistory.QuotaCycle>? weekly = null,
        IReadOnlyList<AchievementHistory.QuotaCycle>? fiveHourCycles = null) =>
        new(days, sessions ?? Array.Empty<AchievementHistory.Session>(),
            weeklyCycles: weekly, fiveHourCycles: fiveHourCycles, calendar: Utc, now: now);

    private static AchievementHistory EmptyHistory(long now) =>
        new(Array.Empty<ActivityDay>(), Array.Empty<AchievementHistory.Session>(),
            calendar: Utc, now: now);

    [Fact(DisplayName = "The schedule runs September 2026 through December 2028 in a fourteen kind cycle")]
    public void Schedule_covers_twenty_eight_months_in_cycle()
    {
        Assert.Equal(28, MonthlyChallenge.Months.Count);
        Assert.Equal("2026-09", MonthlyChallenge.Months[0]);
        Assert.Equal("2028-12", MonthlyChallenge.Months[^1]);
        Assert.Equal(MonthlyChallengeKind.UnderTheLimit,
            MonthlyChallenge.Judge(2026, 9, History([Quiet(2026, 9, 15)], December1))!.Kind);
        Assert.Equal(MonthlyChallengeKind.CalmLimits,
            MonthlyChallenge.Judge(2027, 10, History([Quiet(2027, 10, 15)], November1TwentySeven))!.Kind);
        // 28 months over a 14-kind cycle lands the last month on the
        // fourteenth kind again.
        Assert.Equal(MonthlyChallengeKind.CalmLimits,
            MonthlyChallenge.Judge(2028, 12, History([Quiet(2028, 12, 15)], January1TwentyNine))!.Kind);
    }

    [Fact(DisplayName = "A tier round trips through its month, and a stranger is refused")]
    public void Tier_round_trips()
    {
        Assert.Equal("2026-09", MonthlyChallenge.TierOf(2026, 9));
        Assert.True(MonthlyChallenge.MonthOf("2026-09", out var year, out var month));
        Assert.Equal((2026, 9), (year, month));
        // The month shape is validated, not the schedule: a thirteenth
        // month is unreadable, an unscheduled one is not.
        Assert.False(MonthlyChallenge.MonthOf("2026-13", out _, out _));
        Assert.False(MonthlyChallenge.MonthOf("not-a-month", out _, out _));
    }

    [Fact(DisplayName = "A month window is midnight to midnight on the wall calendar")]
    public void Month_window_is_wall_clock()
    {
        var window = MonthlyChallenge.MonthWindow(2026, 9, Utc);

        Assert.NotNull(window);
        Assert.Equal(September1, window!.Value.StartUtcSeconds);
        Assert.Equal(October1, window!.Value.EndUtcSeconds);
    }

    [Fact(DisplayName = "A month outside the schedule has no challenge at all")]
    public void Unscheduled_month_has_no_challenge()
    {
        Assert.Null(MonthlyChallenge.Judge(2026, 8, EmptyHistory(September1)));
    }

    [Fact(DisplayName = "Showing up fifteen days of the month stays on track")]
    public void Twenty_active_days_stay_on_track()
    {
        var days = Span(2026, 11, 1, 20, day => day <= 20);
        var challenge = MonthlyChallenge.Judge(2026, 11, History(days, December1));

        Assert.NotNull(challenge);
        Assert.Equal(MonthlyChallengeKind.ShowingUp, challenge!.Kind);
        Assert.True(challenge.OnTrack);
        Assert.Equal(20, challenge.Current);
        Assert.Equal(MonthlyChallenge.ShowingUpDays, challenge.Target);
    }

    [Fact(DisplayName = "Six quiet days leave showing up off track")]
    public void Six_active_days_miss_the_goal()
    {
        var days = Span(2026, 11, 1, 20, day => day <= 6);
        var challenge = MonthlyChallenge.Judge(2026, 11, History(days, December1));

        Assert.NotNull(challenge);
        Assert.False(challenge!.OnTrack);
    }

    [Fact(DisplayName = "A session before five keeps the lights out month off track, a late morning one does not")]
    public void Lights_out_judges_by_the_wall_hour()
    {
        // December 2026 is the lights-out month, and it must be busy
        // (five active days) for the challenge to stand at all.
        var judgedLate = MonthlyChallenge.Judge(2026, 12, History(
            Span(2026, 12, 1, 5, day => true), January1TwentySeven,
            [new AchievementHistory.Session(1_796_439_600, 1_796_446_800, "codex")]));
        var judgedEarly = MonthlyChallenge.Judge(2026, 12, History(
            Span(2026, 12, 1, 5, day => true), January1TwentySeven,
            [new AchievementHistory.Session(1_796_461_200, 1_796_468_400, "codex")]));

        Assert.NotNull(judgedLate);
        Assert.False(judgedLate!.OnTrack);
        Assert.NotNull(judgedEarly);
        Assert.True(judgedEarly!.OnTrack);
    }

    [Fact(DisplayName = "A month that is over with no windows held nothing")]
    public void Over_month_without_windows_is_not_held()
    {
        // September 2026 is the under-the-limit month; without a single
        // weekly window it cannot be held once the month is over.
        var challenge = MonthlyChallenge.Judge(2026, 9, History([Quiet(2026, 9, 15)], December1));

        Assert.NotNull(challenge);
        Assert.False(challenge!.OnTrack);
    }

    [Fact(DisplayName = "Exactly ninety is calm enough, a hair above is not")]
    public void Calm_limits_bounds_are_inclusive()
    {
        var window = MonthlyChallenge.MonthWindow(2027, 10, Utc)!.Value;
        var calm = History(
            [Quiet(2027, 10, 12)], November1TwentySeven,
            fiveHourCycles: [new AchievementHistory.QuotaCycle(
                "codex", "five_hour", window.StartUtcSeconds + 5 * 86_400,
                window.StartUtcSeconds + 25 * 86_400, 90.0, true)]);
        var hot = History(
            [Quiet(2027, 10, 12)], November1TwentySeven,
            fiveHourCycles: [new AchievementHistory.QuotaCycle(
                "codex", "five_hour", window.StartUtcSeconds + 5 * 86_400,
                window.StartUtcSeconds + 25 * 86_400, 90.1, true)]);

        Assert.True(MonthlyChallenge.Judge(2027, 10, calm)!.OnTrack);
        Assert.False(MonthlyChallenge.Judge(2027, 10, hot)!.OnTrack);
    }

    [Fact(DisplayName = "Better cache compares this month's rate with the last busy one's")]
    public void Better_cache_uses_the_previous_busy_month_as_target()
    {
        // April 2027 is the better-cache month. March carries the target
        // rate (0.7); April beats it at 0.75 and loses at 0.6.
        var winning = MonthlyChallenge.Judge(2027, 4, MarchThenApril(0.75));
        var losing = MonthlyChallenge.Judge(2027, 4, MarchThenApril(0.6));

        Assert.True(winning!.OnTrack);
        Assert.Equal(0.75, winning.Current);
        Assert.Equal(0.7, winning.Target);
        Assert.False(losing!.OnTrack);
    }

    [Fact(DisplayName = "A better cache month with no busy predecessor has no target and cannot win")]
    public void Better_cache_without_a_target_cannot_be_on_track()
    {
        var days = Span(2027, 4, 1, 5, day => true);
        var challenge = MonthlyChallenge.Judge(2027, 4, History(days, May1));

        Assert.NotNull(challenge);
        Assert.False(challenge!.OnTrack);
        Assert.Null(challenge.Target);
    }

    [Fact(DisplayName = "A completed good month is earned once at its end")]
    public void Completed_good_month_is_earned()
    {
        var days = Span(2026, 11, 1, 30, day => day <= 20);
        var history = History(days, December1);

        var earned = MonthlyChallenge.Earned(history);

        var award = Assert.Single(earned);
        Assert.Equal(AchievementKind.Monthly, award.Kind);
        Assert.Equal("2026-11", award.Tier);
        Assert.Equal((long)MonthlyChallengeKind.ShowingUp.RawInt(), award.Value);
        Assert.Equal(December1, award.AwardedAt);
    }

    [Fact(DisplayName = "A failed or unfinished month is never earned")]
    public void Failed_or_unfinished_month_is_not_earned()
    {
        var quiet = Span(2026, 11, 1, 30, day => day <= 5);
        var unfinished = Span(2026, 11, 1, 30, day => day <= 20);

        Assert.Empty(MonthlyChallenge.Earned(History(quiet, December1)));
        Assert.Empty(MonthlyChallenge.Earned(History(unfinished, November1)));
    }

    [Fact(DisplayName = "Today's month is the current challenge")]
    public void Current_follows_the_clock()
    {
        var current = MonthlyChallenge.CurrentOf(History([Quiet(2026, 11, 1)], November1));

        Assert.NotNull(current);
        Assert.Equal(MonthlyChallengeKind.ShowingUp, current!.Kind);
        Assert.Equal(2026, current.Year);
        Assert.Equal(11, current.Month);
    }

    private static AchievementHistory MarchThenApril(double aprilRate)
    {
        var days = new List<ActivityDay>();
        for (var day = 1; day <= 5; day++)
            days.Add(Tuned(2027, 3, day, 0.7));
        for (var day = 1; day <= 5; day++)
            days.Add(Tuned(2027, 4, day, aprilRate));
        return History(days, May1);
    }

    private static ActivityDay Tuned(int year, int month, int day, double rate)
    {
        // cached / (input + cached) = rate exactly: each test rate is one
        // with an exact whole-token answer.
        var (input, cached) = rate switch
        {
            0.75 => (200_000L, 600_000L),
            0.7 => (300_000L, 700_000L),
            _ => (400_000L, 600_000L), // 0.6
        };
        return Active(year, month, day, input, cached);
    }
}
