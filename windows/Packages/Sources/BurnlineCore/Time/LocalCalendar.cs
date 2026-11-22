//
//  LocalCalendar.cs
//  Burnline (Windows port)
//
//  Copyright (C) 2026 Challapalli Harshavardhan Reddy
//  Licensed under the GNU Affero General Public License v3. See LICENSE and NOTICE.
//

namespace BurnlineCore.Time;

/// <summary>
/// Local calendar days in one time zone, as the contracts require: the
/// edges are derived from the zone, never by dividing epoch seconds, so a
/// day is 23 or 25 hours across a daylight-saving change and a date a
/// zone skipped does not exist at all (EC-T1). A zone change simply makes
/// a new calendar; stored timestamps never move (EC-T2).
///
/// The edges are found by bisecting UTC seconds against the zone's wall
/// clock: "the local date of instant t" grows monotonically with t, so a
/// day's first instant is exact to the second without any transition
/// arithmetic of our own, and folds, gaps and skipped dates all come out
/// right.
/// </summary>
public sealed class LocalCalendar(TimeZoneInfo zone, DayOfWeek firstDayOfWeek = DayOfWeek.Sunday)
{
    private const long SecondsPerDay = 24 * 60 * 60;

    /// <summary>The zone every edge is derived from.</summary>
    public TimeZoneInfo Zone => zone;

    /// <summary>
    /// The day a week starts on, from the user's culture: Sunday for
    /// en-US. Only the week window consults it.
    /// </summary>
    public DayOfWeek FirstDayOfWeek => firstDayOfWeek;

    // Day arithmetic stays well inside these bounds, and the bisection
    // window below depends on them: no real zone shifts clocks by more
    // than two hours, so anything beyond six is a mistaken zone, and we
    // refuse it rather than guess around it.
    private const long MaxSupportedShiftSeconds = 6 * 60 * 60;

    private readonly long maxShiftSeconds = ShiftBudget(zone);

    private static long ShiftBudget(TimeZoneInfo zone)
    {
        var max = 0L;
        foreach (var rule in zone.GetAdjustmentRules())
            max = Math.Max(max, (long)Math.Abs(rule.DaylightDelta.TotalSeconds));
        if (max > MaxSupportedShiftSeconds)
            throw new ArgumentException(
                $"zone '{zone.Id}' shifts clocks by more than {MaxSupportedShiftSeconds / 3600} hours; refusing to bucket around it",
                nameof(zone));
        return max;
    }

    /// <summary>The day containing a UTC instant, exact at both edges.</summary>
    public LocalDay DayContaining(long utcSeconds)
    {
        var date = LocalDateOf(utcSeconds);
        var start = FirstInstantOf(date, utcSeconds);

        // The end is the first instant of whatever date follows: a day a
        // zone skipped has no instant, and this finds the next one that
        // exists without asking for it by name.
        var probe = start + SecondsPerDay + 12 * 60 * 60;
        var end = FirstInstantOf(LocalDateOf(probe), probe);
        return new LocalDay(date, start, end);
    }

    /// <summary>
    /// The next day's range: the day beginning where this one ends, which
    /// may be two calendar dates later when a date was skipped.
    /// </summary>
    public LocalDay NextDay(LocalDay day) => DayContaining(day.EndUtcSeconds);

    /// <summary>
    /// The week containing the instant, beginning on the configured first
    /// weekday. Built by walking day boundaries rather than asking the
    /// runtime for a week interval: around a date the zone skipped, a
    /// ready-made week would name days that do not exist. A week here is
    /// the run of consecutive days whose position after the first weekday
    /// keeps increasing, so a week missing a day is simply shorter.
    /// </summary>
    public TimeWindow WeekContaining(long utcSeconds)
    {
        var day = DayContaining(utcSeconds);
        var first = day;
        while (true)
        {
            var previous = DayContaining(first.StartUtcSeconds - 1);
            if (PositionInWeek(previous.StartUtcSeconds) >= PositionInWeek(first.StartUtcSeconds)) break;
            first = previous;
        }
        var last = day;
        while (true)
        {
            var next = DayContaining(last.EndUtcSeconds);
            if (PositionInWeek(next.StartUtcSeconds) <= PositionInWeek(last.StartUtcSeconds)) break;
            last = next;
        }
        return new TimeWindow(first.StartUtcSeconds, last.EndUtcSeconds);
    }

    /// <summary>Days after the configured first weekday: 0 for the first day of a week.</summary>
    private int PositionInWeek(long utcSeconds)
    {
        var local = TimeZoneInfo.ConvertTime(DateTimeOffset.FromUnixTimeSeconds(utcSeconds), zone);
        return ((int)local.DayOfWeek - (int)firstDayOfWeek + 7) % 7;
    }

    /// <summary>
    /// A date the zone never reached — skipped whole by a clock change —
    /// has no range, and saying so beats inventing one (EC-T1).
    /// </summary>
    public bool TryGetDay(DateOnly date, out LocalDay day)
    {
        // Noon rather than midnight: a date's noon always exists in a zone
        // that shifts by a few hours. The probes cover the gap between the
        // zone's current base offset and the offset in force on that date
        // — Samoa's base moved 24 hours in 2011, and a zone's base today
        // says nothing about a date back then.
        var noonWall = date.ToDateTime(TimeOnly.MinValue).AddHours(12);
        var anchor = new DateTimeOffset(noonWall, zone.BaseUtcOffset).ToUnixTimeSeconds();
        foreach (var probe in ProbesAround(anchor))
        {
            if (LocalDateOf(probe) == date)
            {
                day = DayContaining(probe);
                return true;
            }
        }

        // No instant of the zone lands inside the date: the clock change
        // jumped over it whole.
        day = default;
        return false;
    }

    private static IEnumerable<long> ProbesAround(long anchor)
    {
        yield return anchor;
        yield return anchor + SecondsPerDay;
        yield return anchor - SecondsPerDay;
        yield return anchor + 2 * SecondsPerDay;
        yield return anchor - 2 * SecondsPerDay;
    }

    private long FirstInstantOf(DateOnly date, long instantInside)
    {
        // The day's first instant lies within one stretched day of any
        // instant inside it; one below keeps the invariant that the low
        // bound is outside the day even at the exact edge.
        var low = instantInside - SecondsPerDay - maxShiftSeconds - 1;
        var high = instantInside;
        while (high - low > 1)
        {
            var middle = low + (high - low) / 2;
            if (LocalDateOf(middle) >= date)
                high = middle;
            else
                low = middle;
        }
        return high;
    }

    private DateOnly LocalDateOf(long utcSeconds) =>
        DateOnly.FromDateTime(
            TimeZoneInfo.ConvertTime(DateTimeOffset.FromUnixTimeSeconds(utcSeconds), zone).DateTime);
}
