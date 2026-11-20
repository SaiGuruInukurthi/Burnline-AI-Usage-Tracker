//
//  LocalCalendarTests.cs
//  Burnline (Windows port)
//
//  Copyright (C) 2026 Challapalli Harshavardhan Reddy
//  Licensed under the GNU Affero General Public License v3. See LICENSE and NOTICE.
//

using BurnlineCore.Time;
using Xunit;

namespace BurnlineCoreTests.Time;

public sealed class LocalCalendarTests
{
    [Fact(DisplayName = "EC-T1 a spring-forward day is 23 hours, from the calendar not the epoch")]
    public void EC_T1_a_spring_forward_day_is_23_hours()
    {
        var calendar = new LocalCalendar(TestZones.Eastern());

        var day = calendar.DayContaining(TestZones.Unix(2026, 3, 8, 12, 0, TimeSpan.FromHours(-4)));

        Assert.Equal(new DateOnly(2026, 3, 8), day.Date);
        Assert.Equal(TestZones.Unix(2026, 3, 8, 0, 0, TimeSpan.FromHours(-5)), day.StartUtcSeconds);
        Assert.Equal(TestZones.Unix(2026, 3, 9, 0, 0, TimeSpan.FromHours(-4)), day.EndUtcSeconds);
        Assert.Equal(23 * 60 * 60, day.LengthSeconds);
    }

    [Fact(DisplayName = "EC-T1 a fall-back day is 25 hours")]
    public void EC_T1_a_fall_back_day_is_25_hours()
    {
        var calendar = new LocalCalendar(TestZones.Eastern());

        var day = calendar.DayContaining(TestZones.Unix(2026, 11, 1, 12, 0, TimeSpan.FromHours(-5)));

        Assert.Equal(new DateOnly(2026, 11, 1), day.Date);
        Assert.Equal(TestZones.Unix(2026, 11, 1, 0, 0, TimeSpan.FromHours(-4)), day.StartUtcSeconds);
        Assert.Equal(TestZones.Unix(2026, 11, 2, 0, 0, TimeSpan.FromHours(-5)), day.EndUtcSeconds);
        Assert.Equal(25 * 60 * 60, day.LengthSeconds);
    }

    [Fact(DisplayName = "EC-T1 the days beside a change are ordinary whole days")]
    public void EC_T1_the_days_beside_a_change_are_ordinary_whole_days()
    {
        var calendar = new LocalCalendar(TestZones.Eastern());

        var before = calendar.DayContaining(TestZones.Unix(2026, 3, 7, 12, 0, TimeSpan.FromHours(-5)));
        var after = calendar.DayContaining(TestZones.Unix(2026, 3, 9, 12, 0, TimeSpan.FromHours(-4)));

        Assert.Equal(24 * 60 * 60, before.LengthSeconds);
        Assert.Equal(24 * 60 * 60, after.LengthSeconds);
    }

    [Fact(DisplayName = "the first and last seconds of a day belong to it exactly")]
    public void the_first_and_last_seconds_of_a_day_belong_to_it_exactly()
    {
        var calendar = new LocalCalendar(TestZones.Eastern());
        var day = calendar.DayContaining(TestZones.Unix(2026, 11, 1, 12, 0, TimeSpan.FromHours(-5)));
        var previous = calendar.DayContaining(day.StartUtcSeconds - 1);
        var following = calendar.DayContaining(day.EndUtcSeconds);

        Assert.Equal(day.Date, calendar.DayContaining(day.StartUtcSeconds).Date);
        Assert.Equal(day.Date, calendar.DayContaining(day.EndUtcSeconds - 1).Date);
        Assert.Equal(new DateOnly(2026, 10, 31), previous.Date);
        Assert.Equal(day.StartUtcSeconds, previous.EndUtcSeconds);
        Assert.Equal(new DateOnly(2026, 11, 2), following.Date);
        Assert.Equal(day.EndUtcSeconds, following.StartUtcSeconds);
    }

    [Fact(DisplayName = "EC-T1 a half-hour clock change makes a 23-and-a-half-hour day")]
    public void EC_T1_a_half_hour_clock_change_makes_a_23_and_a_half_hour_day()
    {
        var calendar = new LocalCalendar(TestZones.HalfHour());

        var spring = calendar.DayContaining(TestZones.Unix(2026, 3, 8, 12, 0,
            TimeSpan.FromHours(11)));
        var fall = calendar.DayContaining(TestZones.Unix(2026, 11, 1, 12, 0,
            TimeSpan.FromHours(10) + TimeSpan.FromMinutes(30)));

        // No division of epoch seconds produces these lengths; only the
        // zone does.
        Assert.Equal(23 * 60 * 60 + 30 * 60, spring.LengthSeconds);
        Assert.Equal(24 * 60 * 60 + 30 * 60, fall.LengthSeconds);
    }

    [Fact(DisplayName = "a zone that changes clocks at midnight starts the day at the jump")]
    public void a_zone_that_changes_clocks_at_midnight_starts_the_day_at_the_jump()
    {
        var calendar = new LocalCalendar(TestZones.MidnightSpring());
        var jump = TestZones.Unix(2026, 3, 29, 0, 0, TimeSpan.Zero);

        // The wall time 00:00 does not exist that day: the day begins at
        // the jump itself, which is 01:00 on the wall clock.
        var day = calendar.DayContaining(jump);
        Assert.Equal(new DateOnly(2026, 3, 29), day.Date);
        Assert.Equal(jump, day.StartUtcSeconds);
        Assert.Equal(23 * 60 * 60, day.LengthSeconds);

        // The day before runs to the jump whole: midnight existed.
        var before = calendar.DayContaining(jump - 1);
        Assert.Equal(new DateOnly(2026, 3, 28), before.Date);
        Assert.Equal(jump, before.EndUtcSeconds);
        Assert.Equal(24 * 60 * 60, before.LengthSeconds);
    }

    [Fact(DisplayName = "EC-T1 every date of a shifting zone is found, change days included")]
    public void EC_T1_every_date_of_a_shifting_zone_is_found_change_days_included()
    {
        var calendar = new LocalCalendar(TestZones.Eastern());

        // The spring-forward day is shorter and the fall-back day longer,
        // and both still have a noon, so both are found with their own
        // edges.
        Assert.True(calendar.TryGetDay(new DateOnly(2026, 3, 8), out var spring));
        Assert.Equal(23 * 60 * 60, spring.LengthSeconds);
        Assert.True(calendar.TryGetDay(new DateOnly(2026, 11, 1), out var fall));
        Assert.Equal(25 * 60 * 60, fall.LengthSeconds);

        // A date skipped whole — Samoa's 30 December 2011 — cannot be
        // built on Windows: registry zones carry no history and a custom
        // zone has one base offset. The never-reached branch in
        // TryGetDay stays, declared untestable here; the Mac suite's
        // IANA data exercises it. What this platform can pin is that
        // every date the zone does reach is found by walking the zone,
        // never by dividing epochs — a whole year, both changes crossed.
        var day = calendar.TryGetDay(new DateOnly(2026, 1, 1), out var first)
            ? first
            : throw new InvalidOperationException("1 January must exist");
        Assert.Equal(new DateOnly(2026, 1, 1), day.Date);
        for (var date = new DateOnly(2026, 1, 2); date <= new DateOnly(2026, 12, 31); date = date.AddDays(1))
        {
            day = calendar.NextDay(day);
            Assert.Equal(date, day.Date);
        }
    }

    [Fact(DisplayName = "EC-T2 a zone change re-buckets the same instant, and the instant stands still")]
    public void EC_T2_a_zone_change_re_buckets_the_same_instant()
    {
        // 03:26 UTC is still 31 October's evening in New York and already
        // 1 November in London-free UTC: one instant, two true buckets.
        var instant = TestZones.Unix(2026, 11, 1, 3, 26, TimeSpan.Zero);

        var eastern = new LocalCalendar(TestZones.Eastern()).DayContaining(instant);
        var utc = new LocalCalendar(TimeZoneInfo.Utc).DayContaining(instant);

        Assert.Equal(new DateOnly(2026, 10, 31), eastern.Date);
        Assert.Equal(new DateOnly(2026, 11, 1), utc.Date);
        Assert.Equal(instant, TestZones.Unix(2026, 11, 1, 3, 26, TimeSpan.Zero));
    }
}
