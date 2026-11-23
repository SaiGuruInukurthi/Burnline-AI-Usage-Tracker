//
//  AchievementTests.cs
//  Burnline (Windows port)
//
//  Copyright (C) 2026 Challapalli Harshavardhan Reddy
//  Licensed under the GNU Affero General Public License v3. See LICENSE and NOTICE.
//

using System.Globalization;
using BurnlineCore.Models;
using BurnlineCore.Money;
using BurnlineCore.Time;
using BurnlineCore.Usage;
using Xunit;

namespace BurnlineCoreTests.Models;

public sealed class AchievementTests
{
    // Whole UTC midnights.
    private const long January1TwentySix = 1_767_225_600; // 2026-01-01
    private const long May31TwentySix = 1_780_185_600;   // 2026-05-31 (a Sunday)
    private const long June7TwentySix = 1_780_790_400;   // 2026-06-07 (the week's end)
    private const long April10TwentySeven = 1_807_315_200; // 2027-04-10

    private static readonly LocalCalendar Utc = new(TimeZoneInfo.Utc);

    private static long Midnight(int year, int month, int day) =>
        new DateTimeOffset(new DateOnly(year, month, day).ToDateTime(TimeOnly.MinValue),
            TimeSpan.Zero).ToUnixTimeSeconds();

    private static ActivityDay Day(int year, int month, int day,
        long input = 300_000, long cached = 700_000, long output = 100_000,
        int quarterHours = 4, int sessions = 0,
        IReadOnlyDictionary<string, UsageTotals>? providers = null,
        CacheSavings savings = default)
    {
        var date = new DateOnly(year, month, day);
        var start = Midnight(year, month, day);
        return new ActivityDay(
            new LocalDay(date, start, start + 86_400),
            new TimeWindow(start, start + 86_400),
            new UsageTotals(1, new TokenCounts(input, cached, 0, 0, output),
                Nanodollars.Zero, 0, savings),
            sessions, providers ?? new Dictionary<string, UsageTotals>(), quarterHours);
    }

    private static List<ActivityDay> Run(int year, int month, int firstDay, int count,
        Func<int, bool> active)
    {
        var days = new List<ActivityDay>();
        for (var offset = 0; offset < count; offset++)
        {
            var date = new DateOnly(year, month, firstDay).AddDays(offset);
            days.Add(active(date.Day)
                ? Day(date.Year, date.Month, date.Day)
                : new ActivityDay(
                    new LocalDay(date, Midnight(date.Year, date.Month, date.Day),
                        Midnight(date.Year, date.Month, date.Day) + 86_400),
                    new TimeWindow(Midnight(date.Year, date.Month, date.Day),
                        Midnight(date.Year, date.Month, date.Day) + 86_400),
                    UsageTotals.Zero, 0,
                    new Dictionary<string, UsageTotals>(), 0));
        }
        return days;
    }

    private static AchievementHistory History(List<ActivityDay> days, long now,
        IReadOnlyList<AchievementHistory.Session>? sessions = null,
        IReadOnlyList<AchievementHistory.QuotaCycle>? weekly = null,
        IReadOnlyList<IReadOnlyDictionary<long, long>>? projectTokens = null,
        IReadOnlyList<int>? modelsPerDay = null,
        string? appVersion = null) =>
        new(days, sessions ?? Array.Empty<AchievementHistory.Session>(),
            weeklyCycles: weekly, projectTokens: projectTokens, modelsPerDay: modelsPerDay,
            calendar: Utc, now: now, appVersion: appVersion);

    [Fact(DisplayName = "The rung ladder spreads a ladder over six metals in three grades")]
    public void Rung_ladder_spreads_the_ladder()
    {
        var (metal, grade) = MetalExtensions.Rung(0, 18);
        Assert.Equal(Metal.Bronze, metal);
        Assert.Equal(1, grade);

        var mid = MetalExtensions.Rung(8, 18);
        Assert.Equal(Metal.Gold, mid.Metal);
        Assert.Equal(3, mid.Grade);

        var top = MetalExtensions.Rung(17, 18);
        Assert.Equal(Metal.Ember, top.Metal);
        Assert.Equal(3, top.Grade);

        // A ladder of one is the whole height: the rarest metal, top grade.
        var single = MetalExtensions.Rung(0, 1);
        Assert.Equal(Metal.Ember, single.Metal);
        Assert.Equal(3, single.Grade);

        var rungs = new HashSet<string>(Enumerable.Range(0, 18)
            .Select(index => MetalExtensions.Rung(index, 18))
            .Select(rung => $"{rung.Metal}:{rung.Grade}"));
        Assert.Equal(18, rungs.Count);
    }

    [Fact(DisplayName = "Compact renders big figures the human way")]
    public void Compact_renders_the_human_way()
    {
        Assert.Equal("1.5T", AchievementBadge.Compact(1_500_000_000_000));
        Assert.Equal("10B", AchievementBadge.Compact(10_000_000_000));
        Assert.Equal("1.2M", AchievementBadge.Compact(1_200_000));
        Assert.Equal("1K", AchievementBadge.Compact(1_000));
        Assert.Equal("999", AchievementBadge.Compact(999));
    }

    [Fact(DisplayName = "Cache master months and metres agree with the Mac's figures")]
    public void Cache_master_and_metre_helpers()
    {
        Assert.Equal(0, AchievementBadge.CacheMasterMonths(7));
        Assert.Equal(1, AchievementBadge.CacheMasterMonths(30));
        Assert.Equal(12, AchievementBadge.CacheMasterMonths(365));

        Assert.Equal("828 m", AchievementBadge.Meters(828));
        Assert.Equal("10 km", AchievementBadge.Meters(10_000));
        Assert.Equal("408 km", AchievementBadge.Meters(408_000));
    }

    [Fact(DisplayName = "The catalogue lists every medal, and hides the years to come")]
    public void Catalogue_counts()
    {
        var full = AchievementBadge.Catalogue(["claude_code", "codex"]);
        Assert.Equal(156, full.Count);

        var through2026 = AchievementBadge.Catalogue(["claude_code", "codex"], 2026);
        Assert.Equal(132, through2026.Count);
        Assert.Equal(28, full.Count(badge => badge.Kind == AchievementKind.Monthly));
        Assert.Equal(4, through2026.Count(badge => badge.Kind == AchievementKind.Monthly));
        Assert.DoesNotContain(through2026, badge => badge.Kind == AchievementKind.Monthly
            && (badge.Tier!.StartsWith("2027") || badge.Tier.StartsWith("2028")));

        // The one-off medals keep their metal and their secrets.
        Assert.Contains(full, badge => badge.Kind == AchievementKind.Odometer
            && badge.Metal == Metal.Silver && badge.Secret);
        Assert.Contains(full, badge => badge.Kind == AchievementKind.AlphaTester
            && badge.Metal == Metal.Ember && badge.Tier == "0.1");
    }

    [Fact(DisplayName = "Lifetime tokens are awarded on the day they cross")]
    public void Lifetime_tokens_cross_on_the_day()
    {
        var history = History([Day(2026, 3, 1, input: 1_000_000, cached: 0, output: 200_000)],
            Midnight(2026, 3, 2));

        var earned = Achievements.Earned(history);

        var million = Assert.Single(earned, award =>
            award.Kind == AchievementKind.LifetimeTokens && award.Tier == "1000000");
        Assert.Equal(Midnight(2026, 3, 1), million.AwardedAt);
        Assert.DoesNotContain(earned,
            award => award.Kind == AchievementKind.LifetimeTokens && award.Tier == "6000000");
    }

    [Fact(DisplayName = "An overflowing history is clamped, never wrapped")]
    public void Overflow_is_clamped()
    {
        var huge = Day(2026, 3, 1, input: 9_000_000_000_000_000_000, cached: 0, output: 0);
        var history = History([huge, huge], Midnight(2026, 3, 3));

        var earned = Achievements.Earned(history);

        // Every token rung, every landmark and the odometer, all on the
        // first day, at the clamped ceiling rather than a wrapped figure.
        Assert.Contains(earned, award => award.Kind == AchievementKind.LifetimeTokens
            && award.Tier == "3000000000000"
            && award.AwardedAt == Midnight(2026, 3, 1));
        Assert.Contains(earned, award => award.Kind == AchievementKind.Landmark
            && award.Tier == Landmark.All[^1].Tokens.ToString(CultureInfo.InvariantCulture));
        Assert.Contains(earned, award => award.Kind == AchievementKind.Odometer);
    }

    [Fact(DisplayName = "A streak that freezes earns the streak, the freeze and the rest")]
    public void Streak_freeze_and_rest()
    {
        // The frozen day must not be the last one: today short is merely
        // waiting, so a further quiet day follows it.
        var days = Run(2026, 3, 1, 10, day => day <= 8);
        var history = History(days, Midnight(2026, 3, 11));

        var earned = Achievements.Earned(history);

        Assert.Contains(earned, award => award.Kind == AchievementKind.Streak
            && award.Tier == "3" && award.AwardedAt == Midnight(2026, 3, 3));
        Assert.Contains(earned, award => award.Kind == AchievementKind.Streak
            && award.Tier == "7");
        Assert.Contains(earned, award => award.Kind == AchievementKind.FreezeUsed
            && award.AwardedAt == Midnight(2026, 3, 9));
        Assert.Contains(earned, award => award.Kind == AchievementKind.RestDay
            && award.AwardedAt == Midnight(2026, 3, 9));
    }

    [Fact(DisplayName = "First sessions carry their provider, and the night owl reads the wall clock")]
    public void First_sessions_and_night_owl()
    {
        var sessions = new[]
        {
            new AchievementHistory.Session(Midnight(2026, 3, 1) + 9 * 3_600, null, "claude_code"),
            new AchievementHistory.Session(Midnight(2026, 3, 2) + 10 * 3_600, null, "codex"),
            new AchievementHistory.Session(Midnight(2026, 3, 5) + 3 * 3_600, null, "codex"),
        };
        var history = History(Run(2026, 3, 1, 5, day => true), Midnight(2026, 3, 6),
            sessions: sessions);

        var earned = Achievements.Earned(history);

        Assert.Contains(earned, award => award.Kind == AchievementKind.FirstSession
            && award.Tier == "claude_code" && award.Provider == "claude_code");
        Assert.Contains(earned, award => award.Kind == AchievementKind.FirstSession
            && award.Tier == "codex");
        Assert.Contains(earned, award => award.Kind == AchievementKind.NightOwl
            && award.AwardedAt == Midnight(2026, 3, 5) + 3 * 3_600);
        Assert.DoesNotContain(earned, award => award.Kind == AchievementKind.EarlyBird);
    }

    [Fact(DisplayName = "Two providers in one day award the two")]
    public void Providers_in_a_day()
    {
        var providers = new Dictionary<string, UsageTotals>
        {
            ["claude_code"] = new(1, TokenCounts.Zero, Nanodollars.Zero, 0, default),
            ["codex"] = new(1, TokenCounts.Zero, Nanodollars.Zero, 0, default),
        };
        var history = History([Day(2026, 3, 1, providers: providers)], Midnight(2026, 3, 2));

        var earned = Achievements.Earned(history);

        Assert.Contains(earned, award => award.Kind == AchievementKind.ProvidersInADay
            && award.Tier == "2");
        Assert.DoesNotContain(earned, award => award.Kind == AchievementKind.ProvidersInADay
            && award.Tier == "3");
    }

    [Fact(DisplayName = "The explorer shelf watches projects and models")]
    public void Explorer_shelf()
    {
        var days = new List<ActivityDay>
        {
            Day(2026, 1, 1),
        };
        for (var day = 2; day <= 31; day++)
            days.Add(Run(2026, 1, 1, 31, _ => false)[^1]);
        var projects = new Dictionary<long, long> { [1] = 600_000_000 };
        var returning = Day(2026, 2, 1);
        days.Add(returning);

        var tokens = new List<IReadOnlyDictionary<long, long>> { projects };
        for (var day = 2; day <= 31; day++)
            tokens.Add(new Dictionary<long, long>());
        tokens.Add(new Dictionary<long, long>
        {
            [1] = 600_000_000,
            [2] = 1_000,
            [3] = 1_000,
            [4] = 1_000,
            [5] = 1_000,
        });

        var history = History(days, Midnight(2026, 2, 3),
            projectTokens: tokens, modelsPerDay: days.Select(day =>
                day.Day.Date == new DateOnly(2026, 2, 1) ? 5 : 1).ToList());

        var earned = Achievements.Earned(history);

        Assert.Contains(earned, award => award.Kind == AchievementKind.DeepDive
            && award.Tier == "1000000000");
        Assert.Contains(earned, award => award.Kind == AchievementKind.ProjectHopper
            && award.Tier == "5");
        Assert.Contains(earned, award => award.Kind == AchievementKind.ModelHopper);
        Assert.Contains(earned, award => award.Kind == AchievementKind.Comeback
            && award.Tier == "30" && award.AwardedAt == Midnight(2026, 2, 1));
    }

    [Fact(DisplayName = "Around the clock needs every hour, and seven days every weekday")]
    public void Around_the_clock_and_seven_days()
    {
        var sessions = new List<AchievementHistory.Session>();
        for (var day = 0; day < 8; day++)
        {
            for (var hour = 0; hour < 3; hour++)
            {
                var at = Midnight(2026, 1, 1) + day * 86_400 + (day * 3 + hour) * 3_600;
                sessions.Add(new AchievementHistory.Session(at, at + 1_800, "codex"));
            }
        }
        var history = History(Run(2026, 1, 1, 8, day => true), Midnight(2026, 1, 9),
            sessions: sessions);

        var earned = Achievements.Earned(history);

        Assert.Contains(earned, award => award.Kind == AchievementKind.AroundTheClock);
        Assert.Contains(earned, award => award.Kind == AchievementKind.SevenDays);
    }

    [Fact(DisplayName = "A hot week earns the perfect week, the hot cache and the first cache master rung")]
    public void Hot_week_earns_three()
    {
        var week = new List<ActivityDay>();
        for (var day = 0; day < 7; day++)
        {
            var date = new DateOnly(2026, 5, 31).AddDays(day);
            week.Add(Day(date.Year, date.Month, date.Day,
                input: 100_000, cached: 900_000, output: 100_000));
        }
        var history = History(week, June7TwentySix + 86_400);

        var earned = Achievements.Earned(history);

        Assert.Contains(earned, award => award.Kind == AchievementKind.PerfectWeek
            && award.Tier == "2026-05-31" && award.AwardedAt == June7TwentySix);
        Assert.Contains(earned, award => award.Kind == AchievementKind.HotCache
            && award.Value == 900 && award.AwardedAt == June7TwentySix);
        Assert.Contains(earned, award => award.Kind == AchievementKind.CacheMaster
            && award.Tier == "7" && award.AwardedAt == June7TwentySix);
    }

    [Fact(DisplayName = "Steady hand counts busy weeks, resets at the top, and names the windows under the line")]
    public void Steady_hand_and_under_the_line()
    {
        var start = Midnight(2026, 1, 4);
        var cycle = (int index, double peak) => new AchievementHistory.QuotaCycle(
            "codex", "weekly", start + index * 7 * 86_400,
            start + (index + 1) * 7 * 86_400, peak, true);
        var history = History(Run(2026, 1, 4, 29, day => true), Midnight(2026, 2, 2),
            weekly:
            [
                cycle(0, 60),
                cycle(1, 80),
                cycle(2, 200),
                cycle(3, 60),
            ]);

        var earned = Achievements.Earned(history);

        // The run reaches two on the second busy week, and the exhausted
        // third week resets it: the rung is not reached again, and the
        // fourth week alone starts a fresh run of one.
        var first = Assert.Single(earned, award =>
            award.Kind == AchievementKind.SteadyHand && award.Tier == "2");
        Assert.Equal(start + 14 * 86_400, first.AwardedAt);
        Assert.DoesNotContain(earned, award => award.Kind == AchievementKind.SteadyHand
            && award.Tier == "4");

        var under = Assert.Single(earned, award => award.Kind == AchievementKind.UnderTheLine);
        Assert.Equal("codex:weekly:" + (start + 2 * 7 * 86_400), under.Tier);
        Assert.Equal(80, under.Value);
        Assert.Equal(start + 2 * 7 * 86_400, under.AwardedAt);
    }

    [Fact(DisplayName = "The limited editions arrive with the version, the year and the hundredth day")]
    public void Limited_editions()
    {
        var days = Run(2026, 1, 1, 100, day => true);
        var history = History(days, April10TwentySeven, appVersion: "0.1.5");

        var earned = Achievements.Earned(history);

        Assert.Contains(earned, award => award.Kind == AchievementKind.AlphaTester
            && award.Tier == "0.1" && award.AwardedAt == April10TwentySeven);
        Assert.Contains(earned, award => award.Kind == AchievementKind.FoundingYear);
        Assert.Contains(earned, award => award.Kind == AchievementKind.Anniversary);
        Assert.Contains(earned, award => award.Kind == AchievementKind.YearOfBuilding
            && award.Tier == "2026" && award.AwardedAt == Midnight(2026, 4, 10));
    }

    [Fact(DisplayName = "A new medal is fresh for three days, an old one is not")]
    public void Freshness()
    {
        var award = new Achievement(AchievementKind.Streak, "3", null, 3, April10TwentySeven - 2 * 86_400);
        Assert.True(award.IsFresh(April10TwentySeven));
        Assert.False(award.IsFresh(April10TwentySeven + 2 * 86_400));
    }

    [Fact(DisplayName = "Progress proposes the next rung of each habit, nearest first")]
    public void Progress_next()
    {
        var days = new List<ActivityDay>();
        for (var day = 0; day < 8; day++)
        {
            var date = new DateOnly(2026, 3, 1).AddDays(day);
            days.Add(Day(date.Year, date.Month, date.Day,
                savings: new CacheSavings(new Nanodollars(2_000_000_000), 500_000, 1_000_000)));
        }
        var history = History(days, Midnight(2026, 3, 10));
        var earned = new[]
        {
            new Achievement(AchievementKind.CacheSavings, "10", null, 10, Midnight(2026, 3, 1)),
            new Achievement(AchievementKind.Streak, "3", null, 3, Midnight(2026, 3, 3)),
        };

        var progress = AchievementProgressExtensions.Next(history, earned,
            AchievementBadge.Catalogue(["codex"]));

        Assert.Equal(3, progress.Count);
        Assert.Equal(AchievementKind.Streak, progress[0].Badge.Kind);
        Assert.Equal("7", progress[0].Badge.Tier);
        Assert.Equal(8, progress[0].Current);
        Assert.Equal(AchievementKind.CacheSavings, progress[1].Badge.Kind);
        Assert.Equal("50", progress[1].Badge.Tier);
        Assert.Equal(16, progress[1].Current);
        Assert.Equal(AchievementKind.SteadyHand, progress[2].Badge.Kind);
        Assert.Equal("2", progress[2].Badge.Tier);
        Assert.Equal(0, progress[2].Current);
    }

    [Fact(DisplayName = "Personal records observe the bests without medal fanfare")]
    public void Personal_records()
    {
        var days = new List<ActivityDay>
        {
            Day(2026, 3, 1, input: 500_000, cached: 0, output: 100_000),
            Day(2026, 3, 2, input: 2_000_000, cached: 0, output: 200_000, sessions: 2),
            Day(2026, 3, 3, input: 500_000, cached: 0, output: 100_000, sessions: 1),
            Day(2026, 3, 4, input: 500_000, cached: 0, output: 100_000),
            new ActivityDay(
                new LocalDay(new DateOnly(2026, 3, 5), Midnight(2026, 3, 5),
                    Midnight(2026, 3, 5) + 86_400),
                new TimeWindow(Midnight(2026, 3, 5), Midnight(2026, 3, 5) + 86_400),
                UsageTotals.Zero, 0, new Dictionary<string, UsageTotals>(), 0),
        };
        var sessions = new[]
        {
            new AchievementHistory.Session(Midnight(2026, 3, 2) + 9 * 3_600,
                Midnight(2026, 3, 2) + 12 * 3_600, "codex"),
            new AchievementHistory.Session(Midnight(2026, 3, 2) + 14 * 3_600,
                Midnight(2026, 3, 2) + 14 * 3_600 + 1_800, "codex"),
            new AchievementHistory.Session(Midnight(2026, 3, 3) + 9 * 3_600,
                Midnight(2026, 3, 3) + 9 * 3_600 + 1_800, "codex"),
        };
        var history = History(days, Midnight(2026, 3, 5), sessions: sessions);

        var records = new PersonalRecords(history);

        Assert.NotNull(records.BiggestDay);
        Assert.Equal(2_200_000, records.BiggestDay!.Value);
        Assert.Equal(new DateOnly(2026, 3, 2), records.BiggestDay!.On.Date);
        Assert.NotNull(records.LongestSession);
        Assert.Equal(3 * 3_600, records.LongestSession!.Value);
        Assert.Equal(2, records.MostSessionsInADay!.Value);
        Assert.NotNull(records.LongestStreak);
        Assert.Equal(4, records.LongestStreak!.Value);
    }
}
