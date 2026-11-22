//
//  Activity.cs
//  Burnline (Windows port)
//
//  Copyright (C) 2026 Challapalli Harshavardhan Reddy
//  Licensed under the GNU Affero General Public License v3. See LICENSE and NOTICE.
//

using BurnlineCore.Time;
using BurnlineCore.Usage;

namespace BurnlineCore.Models;

/// <summary>
/// One local day of usage, as the heatmap, streaks and achievements read it.
/// </summary>
public sealed record ActivityDay(
    LocalDay Day, TimeWindow Window, UsageTotals Totals, int Sessions,
    IReadOnlyDictionary<string, UsageTotals> Providers, int ActiveQuarterHours)
{
    /// <summary>A day with at least one usage event, as active days are defined.</summary>
    public bool IsActive => Totals.Events > 0;
}

/// <summary>
/// What a streak asks of a day, and the freezes that carry it over a missed
/// one. A day counts once it has an hour of usage, in quarter hours that need
/// not be consecutive; every 90 days of a streak asks for a quarter hour
/// more, up to two hours, and a broken streak starts again at an hour. Each
/// week of counted days earns a freeze, two at most, and a freeze covers a
/// whole day that fell short without adding to the streak. Freezes belong to
/// their streak and go when it breaks. Today is never covered or broken:
/// until it is over it waits.
/// </summary>
public static class StreakRule
{
    public const int QuarterHourMinutes = 15;
    /// <summary>An hour.</summary>
    public const int BaseQuarterHours = 4;
    /// <summary>Two hours.</summary>
    public const int MaximumQuarterHours = 8;
    /// <summary>Days of a streak that add a quarter hour to what a day asks.</summary>
    public const int RampDays = 90;
    /// <summary>Counted days that earn a freeze.</summary>
    public const int FreezeEvery = 7;
    public const int MaximumFreezes = 2;

    /// <summary>The quarter hours a day asks for when the streak has counted
    /// <paramref name="length"/> days before it.</summary>
    public static int Required(int length) =>
        Math.Min(MaximumQuarterHours, BaseQuarterHours + length / RampDays);

    /// <summary>What became of a day.</summary>
    public enum OutcomeKind
    {
        /// <summary>It met the bar; the value is the streak's length through it.</summary>
        Counted,
        /// <summary>It fell short and a freeze covered it.</summary>
        Frozen,
        /// <summary>It fell short with no freeze, or with no streak to keep.</summary>
        Missed,
        /// <summary>Today, short of the bar so far.</summary>
        Waiting,
    }

    public readonly record struct StreakOutcome(OutcomeKind Kind, int Length)
    {
        public static StreakOutcome Counted(int length) => new(OutcomeKind.Counted, length);
        public static StreakOutcome Frozen => new(OutcomeKind.Frozen, 0);
        public static StreakOutcome Missed => new(OutcomeKind.Missed, 0);
        public static StreakOutcome Waiting => new(OutcomeKind.Waiting, 0);
    }

    public sealed record StreakStep(ActivityDay Day, StreakOutcome Outcome, int Required, int Freezes);

    /// <summary>Every day's outcome, in order. <paramref name="days"/> is
    /// consecutive and ends today.</summary>
    public static IReadOnlyList<StreakStep> Walk(IReadOnlyList<ActivityDay> days)
    {
        var length = 0;
        var freezes = 0;
        var steps = new StreakStep[days.Count];
        for (var index = 0; index < days.Count; index++)
        {
            var day = days[index];
            var required = Required(length);
            StreakOutcome outcome;
            if (day.ActiveQuarterHours >= required)
            {
                length += 1;
                if (length % FreezeEvery == 0)
                    freezes = Math.Min(MaximumFreezes, freezes + 1);
                outcome = StreakOutcome.Counted(length);
            }
            else if (index == days.Count - 1)
            {
                outcome = StreakOutcome.Waiting;
            }
            else if (length > 0 && freezes > 0)
            {
                freezes -= 1;
                outcome = StreakOutcome.Frozen;
            }
            else
            {
                length = 0;
                freezes = 0;
                outcome = StreakOutcome.Missed;
            }
            steps[index] = new StreakStep(day, outcome, required, freezes);
        }
        return steps;
    }
}

/// <summary>
/// Runs of counted days under <see cref="StreakRule"/>. An unfinished today
/// does not end the current streak; it waits on the day's hour.
/// </summary>
public sealed record Streaks
{
    public int Current { get; }
    public int Longest { get; }
    /// <summary>The last day of the longest streak; the latest one on a tie.</summary>
    public LocalDay? LongestEnded { get; }
    /// <summary>The longest streak; the latest one on a tie.</summary>
    public StreakRun? Best { get; }
    /// <summary>Every streak, oldest first. The last is the current one while
    /// <see cref="Current"/> is above zero.</summary>
    public IReadOnlyList<StreakRun> Runs { get; }
    /// <summary>Whether today has met its bar yet. Until it does, the current
    /// streak stands on yesterday and waits.</summary>
    public bool TodayCounts { get; }
    /// <summary>Today's active quarter hours, and what today asks for.</summary>
    public int TodayQuarterHours { get; }
    public int TodayRequired { get; }
    /// <summary>Freezes the current streak holds.</summary>
    public int Freezes { get; }
    /// <summary>Counted days this month and this year.</summary>
    public int CountedThisMonth { get; }
    public int CountedThisYear { get; }

    /// <summary><paramref name="days"/> is every tracked day, oldest first
    /// and ending today.</summary>
    public Streaks(IReadOnlyList<ActivityDay> days)
    {
        var steps = StreakRule.Walk(days);
        var runs = new List<StreakRun>();
        StreakRun? open = null;
        foreach (var step in steps)
        {
            switch (step.Outcome.Kind)
            {
                case StreakRule.OutcomeKind.Counted:
                    open = new StreakRun(
                        open?.Start ?? step.Day.Day, step.Day.Day, step.Outcome.Length,
                        open?.Frozen ?? []);
                    break;
                case StreakRule.OutcomeKind.Frozen:
                    if (open is not null)
                        open = new StreakRun(open.Start, open.End, open.Length, [.. open.Frozen, step.Day.Day]);
                    break;
                case StreakRule.OutcomeKind.Missed:
                    if (open is not null)
                        runs.Add(open);
                    open = null;
                    break;
                case StreakRule.OutcomeKind.Waiting:
                    break;
            }
        }
        if (open is not null)
            runs.Add(open);

        // The latest of equal-length runs holds the record, as a tie should.
        StreakRun? best = null;
        foreach (var run in runs)
            if (run.Length >= (best?.Length ?? StreakRule.BaseQuarterHours))
                best = run;

        var today = days.Count > 0 ? days[^1].Day : (LocalDay?)null;
        var counted = steps
            .Where(step => step.Outcome.Kind == StreakRule.OutcomeKind.Counted)
            .Select(step => step.Day.Day)
            .ToList();
        Current = open?.Length ?? 0;
        Longest = best?.Length ?? 0;
        LongestEnded = best?.End;
        Best = best;
        Runs = runs;
        TodayCounts = steps.Count > 0 && steps[^1].Outcome.Kind == StreakRule.OutcomeKind.Counted;
        TodayQuarterHours = days.Count > 0 ? days[^1].ActiveQuarterHours : 0;
        TodayRequired = steps.Count > 0 ? steps[^1].Required : StreakRule.BaseQuarterHours;
        Freezes = open is null ? 0 : steps[^1].Freezes;
        CountedThisMonth = counted.Count(day => day.Date.Year == today?.Date.Year && day.Date.Month == today?.Date.Month);
        CountedThisYear = counted.Count(day => day.Date.Year == today?.Date.Year);
    }
}

/// <summary>
/// One unbroken run of counted days, first and last day included.
/// <see cref="StreakRun.Length"/> counts only the counted days;
/// <see cref="StreakRun.Frozen"/> holds the days a freeze covered.
/// </summary>
public sealed record StreakRun(LocalDay Start, LocalDay End, int Length, IReadOnlyList<LocalDay> Frozen);

/// <summary>
/// The heatmap's intensity levels, derived from the visible range rather
/// than fixed thresholds, so a light user and a heavy one both see a
/// gradient. A day's level is its rank among the range's distinct non-zero
/// values: the busiest day is always the top level, and zero is always
/// level 0.
/// </summary>
public sealed class HeatmapScale
{
    /// <summary>Levels above zero.</summary>
    public const int Levels = 4;

    private readonly List<double> sorted;

    public HeatmapScale(IEnumerable<double> values) =>
        sorted = values.Where(value => value > 0).Distinct().Order().ToList();

    /// <summary>0 for no usage, then 1 through <see cref="Levels"/>.</summary>
    public int Level(double value)
    {
        if (value <= 0 || sorted.Count == 0)
            return 0;
        // The number of distinct values above this one, as a share of all.
        // The list holds no duplicates, so BinarySearch finds the first index
        // whose value could be this one, or where it would slot in.
        var at = sorted.BinarySearch(value);
        if (at < 0)
            at = ~at;
        var above = sorted.Count - at - 1;
        var level = Levels - above * Levels / sorted.Count;
        return Math.Min(Math.Max(level, 1), Levels);
    }
}
