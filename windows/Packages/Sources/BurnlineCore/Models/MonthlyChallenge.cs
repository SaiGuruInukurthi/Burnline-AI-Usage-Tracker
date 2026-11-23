//
//  MonthlyChallenge.cs
//  Burnline (Windows port)
//
//  Copyright (C) 2026 Challapalli Harshavardhan Reddy
//  Licensed under the GNU Affero General Public License v3. See LICENSE and NOTICE.
//

using System.Globalization;
using BurnlineCore.Quota;
using BurnlineCore.Time;
using BurnlineCore.Usage;

namespace BurnlineCore.Models;

/// <summary>
/// One month's challenge, from a fixed schedule that starts in September
/// 2026. Every challenge rewards rest, restraint or craft, never more
/// usage, and each month's medal is set in its birthstone.
/// </summary>
public sealed record MonthlyChallenge(int Year, int Month, MonthlyChallengeKind Kind,
    /// <summary>Where a counted challenge stands, a count or a share of one.</summary>
    double? Current,
    /// <summary>What a counted challenge asks for; null when there is
    /// nothing to beat.</summary>
    double? Target,
    /// <summary>Whether the month so far meets it. Judged on the whole
    /// month once it is over.</summary>
    bool OnTrack)
{
    public string Tier => MonthlyChallenge.TierOf(Year, Month);
    public string Summary => Kind.Summary();

    public const double CacheKeeperShare = 0.7;
    public const int ShowingUpDays = 15;
    public const double SteadyWeeksCeiling = 80.0;
    public const int DeepFocusSessions = 10;
    public const long DeepFocusSeconds = 3_600;
    public const int WeekendsOffDays = 4;
    public const int FullRosterDays = 10;
    public const double OneThingWellShare = 0.8;
    public const double CalmLimitsCeiling = 90.0;

    /// <summary>A month needs this many active days before resting or
    /// caching in it means anything: an idle month rests by default.</summary>
    public const int MinimumActiveDays = 5;

    /// <summary>Sessions starting before this hour count as late.</summary>
    public const int LateHour = 5;

    /// <summary>The schedule, by year and month. No challenge runs before
    /// it starts.</summary>
    public static readonly IReadOnlyDictionary<string, MonthlyChallengeKind> Schedule =
        new Dictionary<string, MonthlyChallengeKind>
        {
            ["2026-09"] = MonthlyChallengeKind.UnderTheLimit,
            ["2026-10"] = MonthlyChallengeKind.CacheKeeper,
            ["2026-11"] = MonthlyChallengeKind.ShowingUp,
            ["2026-12"] = MonthlyChallengeKind.LightsOut,
            ["2027-01"] = MonthlyChallengeKind.NewGround,
            ["2027-02"] = MonthlyChallengeKind.SteadyWeeks,
            ["2027-03"] = MonthlyChallengeKind.DeepFocus,
            ["2027-04"] = MonthlyChallengeKind.BetterCache,
            ["2027-05"] = MonthlyChallengeKind.WeekendsOff,
            ["2027-06"] = MonthlyChallengeKind.SpreadOut,
            ["2027-07"] = MonthlyChallengeKind.Rested,
            ["2027-08"] = MonthlyChallengeKind.FullRoster,
            ["2027-09"] = MonthlyChallengeKind.OneThingWell,
            ["2027-10"] = MonthlyChallengeKind.CalmLimits,
            ["2027-11"] = MonthlyChallengeKind.UnderTheLimit,
            ["2027-12"] = MonthlyChallengeKind.CacheKeeper,
            ["2028-01"] = MonthlyChallengeKind.ShowingUp,
            ["2028-02"] = MonthlyChallengeKind.LightsOut,
            ["2028-03"] = MonthlyChallengeKind.NewGround,
            ["2028-04"] = MonthlyChallengeKind.SteadyWeeks,
            ["2028-05"] = MonthlyChallengeKind.DeepFocus,
            ["2028-06"] = MonthlyChallengeKind.BetterCache,
            ["2028-07"] = MonthlyChallengeKind.WeekendsOff,
            ["2028-08"] = MonthlyChallengeKind.SpreadOut,
            ["2028-09"] = MonthlyChallengeKind.Rested,
            ["2028-10"] = MonthlyChallengeKind.FullRoster,
            ["2028-11"] = MonthlyChallengeKind.OneThingWell,
            ["2028-12"] = MonthlyChallengeKind.CalmLimits,
        };

    /// <summary>Every scheduled month, earliest first, as <c>yyyy-MM</c>.</summary>
    public static IReadOnlyList<string> Months =>
        [.. Schedule.Keys.OrderBy(tier => tier, StringComparer.Ordinal)];

    public static string TierOf(int year, int month) =>
        $"{year.ToString("D4", CultureInfo.InvariantCulture)}-{month.ToString("D2", CultureInfo.InvariantCulture)}";

    /// <summary>"2026-11" as (2026, 11).</summary>
    public static bool MonthOf(string tier, out int year, out int month)
    {
        year = 0;
        month = 0;
        var parts = tier.Split('-');
        if (parts.Length != 2
            || !int.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out year)
            || !int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out month)
            || month is < 1 or > 12)
        {
            year = 0;
            month = 0;
            return false;
        }
        return true;
    }

    /// <summary>This month's challenge and how it stands, or null outside
    /// the schedule.</summary>
    public static MonthlyChallenge? CurrentOf(AchievementHistory history)
    {
        var today = history.Calendar.DayContaining(history.Now);
        return Judge(today.Date.Year, today.Date.Month, history);
    }

    /// <summary>The challenges met in months already over.</summary>
    public static IReadOnlyList<Achievement> Earned(AchievementHistory history)
    {
        var earned = new List<Achievement>();
        foreach (var tier in Months)
        {
            if (!MonthOf(tier, out var year, out var month)
                || MonthWindow(year, month, history.Calendar) is not { } window
                || window.EndUtcSeconds > history.Now
                || Judge(year, month, history) is not { OnTrack: true })
                continue;
            earned.Add(new Achievement(AchievementKind.Monthly, tier,
                null, (long)Schedule[tier].RawInt(), window.EndUtcSeconds));
        }
        return earned;
    }

    /// <summary>How the month's challenge stands on what has happened in
    /// it so far.</summary>
    public static MonthlyChallenge? Judge(int year, int month, AchievementHistory history)
    {
        var tier = TierOf(year, month);
        if (!Schedule.TryGetValue(tier, out var kind)
            || MonthWindow(year, month, history.Calendar) is not { } window)
            return null;

        var days = history.Days.Where(day => day.Day.Date.Year == year && day.Day.Date.Month == month).ToList();
        if (days.Count == 0)
            return null;
        var over = window.EndUtcSeconds <= history.Now;
        var active = days.Count(day => day.IsActive);
        var busy = active >= MinimumActiveDays;
        bool InMonth(long instant) =>
            instant >= window.StartUtcSeconds && instant < window.EndUtcSeconds;
        var sessions = history.Sessions.Where(session => InMonth(session.StartedAt)).ToList();

        bool Held(IEnumerable<AchievementHistory.QuotaCycle> cycles, double ceiling, bool inclusive = false)
        {
            var kept = cycles.ToList();
            var within = kept.All(cycle => inclusive ? cycle.Peak <= ceiling : cycle.Peak < ceiling);
            return within && (!over || kept.Count > 0);
        }

        static MonthlyChallenge Counted(int year, int month, MonthlyChallengeKind kind,
                                        double value, double target, bool needsBusy, bool busy) =>
            new(year, month, kind, value, target, value >= target && (!needsBusy || busy));

        static MonthlyChallenge Status(int year, int month, MonthlyChallengeKind kind, bool onTrack) =>
            new(year, month, kind, null, null, onTrack);

        var rate = Achievements.CacheRate(days.Select(day => day.Totals.Tokens).ToList());

        switch (kind)
        {
            case MonthlyChallengeKind.UnderTheLimit:
                return Status(year, month, kind,
                    Held(history.WeeklyCycles, QuotaThresholds.Exhausted));
            case MonthlyChallengeKind.SteadyWeeks:
                return Status(year, month, kind, Held(history.WeeklyCycles, SteadyWeeksCeiling));
            case MonthlyChallengeKind.CalmLimits:
                return Status(year, month, kind,
                    Held(history.FiveHourCycles, CalmLimitsCeiling, inclusive: true));
            case MonthlyChallengeKind.CacheKeeper:
                return Counted(year, month, kind, rate ?? 0, CacheKeeperShare, needsBusy: true, busy);
            case MonthlyChallengeKind.ShowingUp:
                return Counted(year, month, kind, active, ShowingUpDays, needsBusy: false, busy: false);
            case MonthlyChallengeKind.LightsOut:
            {
                var late = sessions.Any(session =>
                    Wall(session.StartedAt, history.Calendar).Hour < LateHour);
                return Status(year, month, kind, !late && busy);
            }
            case MonthlyChallengeKind.NewGround:
            {
                var hadHistory = history.Days.Count > 0
                                 && history.Days[0].Window.StartUtcSeconds < window.StartUtcSeconds;
                return Status(year, month, kind,
                    hadHistory && history.ModelFirstUses.Any(InMonth));
            }
            case MonthlyChallengeKind.DeepFocus:
            {
                var long_ = sessions.Count(session =>
                    session.EndedAt is long end
                    && end - session.StartedAt >= DeepFocusSeconds
                    && end - session.StartedAt <= Achievements.MarathonCeiling);
                return Counted(year, month, kind, long_, DeepFocusSessions, needsBusy: false, busy: false);
            }
            case MonthlyChallengeKind.BetterCache:
            {
                var (previousYear, previousMonth) = month == 1 ? (year - 1, 12) : (year, month - 1);
                var previous = history.Days
                    .Where(day => day.Day.Date.Year == previousYear && day.Day.Date.Month == previousMonth)
                    .ToList();
                double? target = previous.Count(day => day.IsActive) >= MinimumActiveDays
                    ? Achievements.CacheRate(previous.Select(day => day.Totals.Tokens).ToList())
                    : null;
                if (target is not double theTarget)
                    return new MonthlyChallenge(year, month, kind, rate, null, false);
                return new MonthlyChallenge(year, month, kind, rate ?? 0, theTarget,
                    busy && (rate ?? 0) > theTarget);
            }
            case MonthlyChallengeKind.WeekendsOff:
            {
                var off = days.Count(day =>
                    Wall(day.Window.StartUtcSeconds, history.Calendar).DayOfWeek
                        is DayOfWeek.Saturday or DayOfWeek.Sunday
                    && !day.IsActive
                    && day.Window.EndUtcSeconds <= history.Now);
                return Counted(year, month, kind, off, WeekendsOffDays, needsBusy: true, busy);
            }
            case MonthlyChallengeKind.SpreadOut:
            {
                var monthWeeks = WeeksStarting(window, history.Days, history.Calendar);
                var missed = monthWeeks.Any(week =>
                    week.Window.EndUtcSeconds <= history.Now
                    && !week.Days.Any(day => day.IsActive));
                return Status(year, month, kind, !missed && active > 0);
            }
            case MonthlyChallengeKind.Rested:
            {
                var monthWeeks = WeeksStarting(window, history.Days, history.Calendar)
                    .Where(week => week.Window.EndUtcSeconds <= window.EndUtcSeconds)
                    .ToList();
                var unrested = monthWeeks.Any(week =>
                    week.Window.EndUtcSeconds <= history.Now
                    && week.Days.All(day => day.IsActive));
                return Status(year, month, kind, !unrested && busy);
            }
            case MonthlyChallengeKind.FullRoster:
            {
                var tracked = history.Days
                    .SelectMany(day => day.Providers.Where(pair => pair.Value.Events > 0))
                    .Select(pair => pair.Key)
                    .Distinct()
                    .ToList();
                if (tracked.Count < 2)
                    return Counted(year, month, kind, 0, FullRosterDays, needsBusy: false, busy: false);
                var together = days.Count(day => tracked.All(provider =>
                    day.Providers.TryGetValue(provider, out var totals) && totals.Events > 0));
                return Counted(year, month, kind, together, FullRosterDays, needsBusy: false, busy: false);
            }
            case MonthlyChallengeKind.OneThingWell:
            {
                var byProject = new Dictionary<long, long>();
                for (var index = 0; index < history.Days.Count && index < history.ProjectTokens.Count; index++)
                    foreach (var (project, tokens) in history.ProjectTokens[index])
                        byProject[project] = (byProject.TryGetValue(project, out var held) ? held : 0) + tokens;
                var total = byProject.Values.Sum();
                var share = total > 0
                    ? (byProject.Count > 0 ? byProject.Values.Max() : 0) / (double)total
                    : 0;
                return Counted(year, month, kind, share, OneThingWellShare, needsBusy: true, busy);
            }
            default:
                return null;
        }
    }

    private static DateTime Wall(long instant, LocalCalendar calendar) =>
        TimeZoneInfo.ConvertTime(DateTimeOffset.FromUnixTimeSeconds(instant), calendar.Zone).DateTime;

    /// <summary>The calendar weeks that begin in the month, each with its
    /// tracked days.</summary>
    private static IReadOnlyList<(TimeWindow Window, IReadOnlyList<ActivityDay> Days)> WeeksStarting(
        TimeWindow month, IReadOnlyList<ActivityDay> days, LocalCalendar calendar)
    {
        var weeks = new SortedDictionary<long, (TimeWindow, List<ActivityDay>)>();
        foreach (var day in days)
        {
            var week = calendar.WeekContaining(day.Window.StartUtcSeconds);
            if (week.StartUtcSeconds < month.StartUtcSeconds
                || week.StartUtcSeconds >= month.EndUtcSeconds) continue;
            if (!weeks.TryGetValue(week.StartUtcSeconds, out var entry))
                weeks[week.StartUtcSeconds] = entry = (week, []);
            entry.Item2.Add(day);
        }
        return weeks.Values.Select(entry => (entry.Item1, (IReadOnlyList<ActivityDay>)entry.Item2)).ToList();
    }

    /// <summary>The month's wall-clock span: the first of the month at
    /// midnight to the first of the next, in the zone.</summary>
    public static TimeWindow? MonthWindow(int year, int month, LocalCalendar calendar)
    {
        var (nextYear, nextMonth) = month == 12 ? (year + 1, 1) : (year, month + 1);
        try
        {
            var start = TimeZoneInfo.ConvertTimeToUtc(
                new DateTime(year, month, 1, 0, 0, 0, DateTimeKind.Unspecified), calendar.Zone);
            var end = TimeZoneInfo.ConvertTimeToUtc(
                new DateTime(nextYear, nextMonth, 1, 0, 0, 0, DateTimeKind.Unspecified), calendar.Zone);
            return new TimeWindow(
                (long)start.Subtract(DateTime.UnixEpoch).TotalSeconds,
                (long)end.Subtract(DateTime.UnixEpoch).TotalSeconds);
        }
        catch (ArgumentOutOfRangeException)
        {
            return null;
        }
    }
}

/// <summary>The fourteen monthly challenges. Each rewards rest, restraint
/// or craft, never more usage.</summary>
public enum MonthlyChallengeKind
{
    UnderTheLimit = 1, CacheKeeper, ShowingUp, LightsOut, NewGround, SteadyWeeks,
    DeepFocus, BetterCache, WeekendsOff, SpreadOut, Rested, FullRoster,
    OneThingWell, CalmLimits,
}

public static class MonthlyChallengeKindExtensions
{
    /// <summary>The Mac's stored raw value, 1 to 14.</summary>
    public static int RawInt(this MonthlyChallengeKind kind) => (int)kind;

    public static string Title(this MonthlyChallengeKind kind) => kind switch
    {
        MonthlyChallengeKind.UnderTheLimit => "Under the Limit",
        MonthlyChallengeKind.CacheKeeper => "Cache Keeper",
        MonthlyChallengeKind.ShowingUp => "Showing Up",
        MonthlyChallengeKind.LightsOut => "Lights Out",
        MonthlyChallengeKind.NewGround => "New Ground",
        MonthlyChallengeKind.SteadyWeeks => "Steady Weeks",
        MonthlyChallengeKind.DeepFocus => "Deep Focus",
        MonthlyChallengeKind.BetterCache => "Better Cache",
        MonthlyChallengeKind.WeekendsOff => "Weekends Off",
        MonthlyChallengeKind.SpreadOut => "Spread Out",
        MonthlyChallengeKind.Rested => "Rested",
        MonthlyChallengeKind.FullRoster => "Full Roster",
        MonthlyChallengeKind.OneThingWell => "One Thing Well",
        MonthlyChallengeKind.CalmLimits => "Calm Limits",
        _ => "",
    };

    public static string Summary(this MonthlyChallengeKind kind)
    {
        static string Percent(double share) => $"{(int)Math.Round(share * 100)}%";
        return kind switch
        {
            MonthlyChallengeKind.UnderTheLimit =>
                "Close every weekly window this month without reaching its limit.",
            MonthlyChallengeKind.CacheKeeper =>
                $"Serve {Percent(MonthlyChallenge.CacheKeeperShare)} of the month's input from the cache.",
            MonthlyChallengeKind.ShowingUp =>
                $"Be active on {MonthlyChallenge.ShowingUpDays} days this month.",
            MonthlyChallengeKind.LightsOut =>
                "Start no sessions between midnight and 5 a.m. all month.",
            MonthlyChallengeKind.NewGround => "Try a model you have never used before.",
            MonthlyChallengeKind.SteadyWeeks =>
                $"Keep every weekly window this month under {(int)MonthlyChallenge.SteadyWeeksCeiling}%.",
            MonthlyChallengeKind.DeepFocus =>
                $"Hold {MonthlyChallenge.DeepFocusSessions} sessions of an hour or more.",
            MonthlyChallengeKind.BetterCache =>
                "Serve more of your input from the cache than last month.",
            MonthlyChallengeKind.WeekendsOff =>
                $"Take {MonthlyChallenge.WeekendsOffDays} weekend days off entirely.",
            MonthlyChallengeKind.SpreadOut =>
                "Be active in every week that starts this month.",
            MonthlyChallengeKind.Rested =>
                "Take at least one day off in every full week of the month.",
            MonthlyChallengeKind.FullRoster =>
                $"Use every provider you track on the same day, {MonthlyChallenge.FullRosterDays} times.",
            MonthlyChallengeKind.OneThingWell =>
                $"Spend {Percent(MonthlyChallenge.OneThingWellShare)} of the month's tokens in one project.",
            MonthlyChallengeKind.CalmLimits =>
                $"Keep every 5-hour window this month at or under {(int)MonthlyChallenge.CalmLimitsCeiling}%.",
            _ => "",
        };
    }

    /// <summary>Whether it counts toward a target, so a bar can show it,
    /// rather than holding or breaking.</summary>
    public static bool IsCounted(this MonthlyChallengeKind kind) => kind switch
    {
        MonthlyChallengeKind.CacheKeeper or MonthlyChallengeKind.ShowingUp
            or MonthlyChallengeKind.DeepFocus or MonthlyChallengeKind.BetterCache
            or MonthlyChallengeKind.WeekendsOff or MonthlyChallengeKind.FullRoster
            or MonthlyChallengeKind.OneThingWell => true,
        _ => false,
    };
}
