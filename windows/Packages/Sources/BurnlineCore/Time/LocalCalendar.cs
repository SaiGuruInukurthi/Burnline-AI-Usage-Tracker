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

    /// <summary>
    /// The calendar month containing the instant, from the start of its
    /// first day to the start of the next month's.
    /// </summary>
    public TimeWindow MonthContaining(long utcSeconds)
    {
        var day = DayContaining(utcSeconds);
        var first = new DateOnly(day.Date.Year, day.Date.Month, 1);
        var next = first.Month == 12
            ? new DateOnly(first.Year + 1, 1, 1)
            : new DateOnly(first.Year, first.Month + 1, 1);
        return new TimeWindow(MonthStart(first), MonthStart(next));
    }

    /// <summary>
    /// The first instant of a month's first day. A month's first date always
    /// exists in a real zone, but the guard keeps a pathological one honest
    /// by taking the first existing day after it.
    /// </summary>
    private long MonthStart(DateOnly date)
    {
        if (TryGetDay(date, out var day)) return day.StartUtcSeconds;
        var probe = new DateTimeOffset(date.ToDateTime(TimeOnly.MinValue).AddHours(12), zone.BaseUtcOffset)
            .ToUnixTimeSeconds();
        return DayContaining(probe + SecondsPerDay).StartUtcSeconds;
    }

    /// <summary>
    /// The <paramref name="count"/> days ending with the day containing the
    /// instant, oldest first. This is the day ledger's range. Walks real day
    /// boundaries, so a skipped date is never listed.
    /// </summary>
    public IReadOnlyList<LocalDay> DaysEndingWith(long utcSeconds, int count)
    {
        if (count < 0)
            throw new ArgumentOutOfRangeException(nameof(count), "a range cannot hold a negative number of days");
        var days = new List<LocalDay>(count);
        var current = DayContaining(utcSeconds);
        for (var index = 0; index < count; index++)
        {
            days.Add(current);
            current = DayContaining(current.StartUtcSeconds - 1);
        }
        days.Reverse();
        return days;
    }

    /// <summary>
    /// The span a preset covers at <paramref name="now"/>, ending with the
    /// end of today. <see cref="RangePreset.All"/> starts with the day of
    /// <paramref name="earliestUtcSeconds"/>, the oldest instant tracked.
    /// </summary>
    public TimeWindow Window(RangePreset preset, long now, long? earliestUtcSeconds = null)
    {
        var today = DayWindow(now);

        TimeWindow LastDays(int count)
        {
            var days = DaysEndingWith(now, count);
            return new TimeWindow(days[0].StartUtcSeconds, today.EndUtcSeconds);
        }

        if (preset == RangePreset.Today) return today;
        if (preset == RangePreset.Last7Days) return LastDays(7);
        if (preset == RangePreset.Last30Days) return LastDays(30);
        if (preset == RangePreset.Last90Days) return LastDays(90);
        if (preset == RangePreset.LastYear) return LastDays(365);
        if (preset == RangePreset.YearToDate)
        {
            var year = DayContaining(now).Date.Year;
            return new TimeWindow(MonthStart(new DateOnly(year, 1, 1)), today.EndUtcSeconds);
        }
        if (preset == RangePreset.All)
        {
            var first = earliestUtcSeconds is long earliest
                ? DayContaining(earliest).StartUtcSeconds
                : today.StartUtcSeconds;
            return new TimeWindow(Math.Min(first, today.StartUtcSeconds), today.EndUtcSeconds);
        }
        if (preset is RangePreset.Custom custom) return custom.Window;
        throw new ArgumentException($"unknown range preset: {preset}", nameof(preset));
    }

    /// <summary>
    /// The span just before the window, up to the same point in it:
    /// <paramref name="throughUtcSeconds"/> is where the window stops
    /// counting, its end by default.
    ///
    /// A window of whole local days steps back that many days at the same
    /// clock time, so a 25-hour day before a daylight-saving change does not
    /// pull an hour of the wrong day in. Any other window steps back its
    /// length.
    /// </summary>
    public TimeWindow Previous(TimeWindow window, long? throughUtcSeconds = null)
    {
        var through = throughUtcSeconds ?? window.EndUtcSeconds;
        if (WholeLocalDays(window) is not int days)
            return new TimeWindow(
                window.StartUtcSeconds - window.LengthSeconds,
                through - window.LengthSeconds);
        return new TimeWindow(BackDays(window.StartUtcSeconds, days), BackDays(through, days));
    }

    /// <summary>
    /// How many local days the window spans, when it starts and ends at
    /// local midnight. The count runs to the end instant's own date, so a
    /// Monday-to-Monday window is seven days, not six.
    /// </summary>
    private int? WholeLocalDays(TimeWindow window)
    {
        var startDay = DayContaining(window.StartUtcSeconds);
        var lastDay = DayContaining(window.EndUtcSeconds - 1);
        if (startDay.StartUtcSeconds != window.StartUtcSeconds) return null;
        if (lastDay.EndUtcSeconds != window.EndUtcSeconds) return null;
        var days = LocalDateOf(window.EndUtcSeconds).DayNumber - startDay.Date.DayNumber;
        return days > 0 ? days : null;
    }

    /// <summary>
    /// The instant with the same local wall time, <paramref name="days"/>
    /// calendar days earlier. A wall time inside a repeated hour resolves to
    /// its first occurrence, the choice the Mac's date arithmetic makes.
    /// </summary>
    private long BackDays(long instant, int days)
    {
        var local = TimeZoneInfo.ConvertTime(DateTimeOffset.FromUnixTimeSeconds(instant), zone);
        var target = local.DateTime.AddDays(-days);
        var targetEpoch = new DateTimeOffset(target, TimeSpan.Zero).ToUnixTimeSeconds();
        var step = (long)days * SecondsPerDay;

        // The offsets in force around both ends of the step cover every
        // candidate; the largest offset gives the earliest instant, which
        // is the first occurrence of a repeated wall time.
        var offsets = new[]
        {
            zone.GetUtcOffset(DateTimeOffset.FromUnixTimeSeconds(instant)),
            zone.GetUtcOffset(DateTimeOffset.FromUnixTimeSeconds(instant - step - maxShiftSeconds)),
            zone.GetUtcOffset(DateTimeOffset.FromUnixTimeSeconds(instant - step + maxShiftSeconds)),
        };
        foreach (var offset in offsets.OrderByDescending(offset => offset.TotalSeconds))
        {
            var candidate = targetEpoch - (long)offset.TotalSeconds;
            if (TimeZoneInfo.ConvertTime(DateTimeOffset.FromUnixTimeSeconds(candidate), zone).DateTime == target)
                return candidate;
        }

        // The wall time falls in a spring-forward gap and never existed:
        // plain second arithmetic lands within a shift of the calendar
        // answer, which no comparison a dashboard makes can notice.
        return instant - step;
    }

    /// <summary>
    /// The buckets of a width that cover the window, oldest first. The
    /// first and last may reach outside it, as a day bucket does for a range
    /// that starts at noon; each is a real interval of the calendar.
    /// </summary>
    public IReadOnlyList<TimeWindow> Buckets(BucketWidth width, TimeWindow window)
    {
        if (window.StartUtcSeconds >= window.EndUtcSeconds) return Array.Empty<TimeWindow>();
        var buckets = new List<TimeWindow>();
        var current = Bucket(width, window.StartUtcSeconds);
        while (current.StartUtcSeconds < window.EndUtcSeconds)
        {
            buckets.Add(current);
            current = Bucket(width, current.EndUtcSeconds);
        }
        return buckets;
    }

    /// <summary>The bucket of a width that contains the instant.</summary>
    public TimeWindow Bucket(BucketWidth width, long utcSeconds) => width switch
    {
        BucketWidth.Minute => Fixed(60, utcSeconds),
        BucketWidth.QuarterHour => Fixed(900, utcSeconds),
        BucketWidth.Hour => HourContaining(utcSeconds),
        BucketWidth.Day => DayWindow(utcSeconds),
        BucketWidth.Week => WeekContaining(utcSeconds),
        BucketWidth.Month => MonthContaining(utcSeconds),
        _ => throw new ArgumentOutOfRangeException(nameof(width)),
    };

    /// <summary>The local day's window, half-open, on the zone's own clock.</summary>
    public TimeWindow DayWindow(long utcSeconds)
    {
        var day = DayContaining(utcSeconds);
        return new TimeWindow(day.StartUtcSeconds, day.EndUtcSeconds);
    }

    /// <summary>
    /// The hour containing the instant on the zone's own clock: in a zone
    /// offset by half an hour an hour starts half past the UTC hour. A
    /// clock change inside the hour splits it at the transition, so the hour
    /// before ends there and the one after begins there and adjacent hours
    /// never overlap — the same split the Mac's calendar makes of a repeated
    /// hour, built here from offsets rather than asked of the runtime,
    /// which offers no hour interval to query.
    /// </summary>
    private TimeWindow HourContaining(long utcSeconds)
    {
        var local = TimeZoneInfo.ConvertTime(DateTimeOffset.FromUnixTimeSeconds(utcSeconds), zone);
        var wall = new DateTime(local.Year, local.Month, local.Day, local.Hour, 0, 0);
        var wallEpoch = new DateTimeOffset(wall, TimeSpan.Zero).ToUnixTimeSeconds();
        var start = wallEpoch - (long)zone.GetUtcOffset(DateTimeOffset.FromUnixTimeSeconds(utcSeconds)).TotalSeconds;

        var offsetStart = zone.GetUtcOffset(DateTimeOffset.FromUnixTimeSeconds(start));
        var offsetLast = zone.GetUtcOffset(DateTimeOffset.FromUnixTimeSeconds(start + 3599));
        if (offsetStart == offsetLast) return new TimeWindow(start, start + 3600);

        // One clock change inside the hour: bisect for the first instant
        // on the new offset, which is the transition.
        var low = start;
        var high = start + 3599;
        while (high - low > 1)
        {
            var middle = low + (high - low) / 2;
            if (zone.GetUtcOffset(DateTimeOffset.FromUnixTimeSeconds(middle)) == offsetStart)
                low = middle;
            else
                high = middle;
        }

        if (utcSeconds < high) return new TimeWindow(start, high);
        var secondStart = Math.Max(start, high);
        return new TimeWindow(secondStart, secondStart + 3600);
    }

    /// <summary>A fixed-width bucket aligned to epoch seconds: a minute or a quarter hour.</summary>
    private static TimeWindow Fixed(long seconds, long utcSeconds)
    {
        var remainder = ((utcSeconds % seconds) + seconds) % seconds;
        var start = utcSeconds - remainder;
        return new TimeWindow(start, start + seconds);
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
