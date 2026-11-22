//
//  LocalCalendarRangeTests.cs
//  Burnline (Windows port)
//
//  Copyright (C) 2026 Challapalli Harshavardhan Reddy
//  Licensed under the GNU Affero General Public License v3. See LICENSE and NOTICE.
//

using BurnlineCore.Time;
using Xunit;

namespace BurnlineCoreTests.Time;

/// <summary>
/// The range machinery the dashboard's presets resolve through: months,
/// preset windows, previous periods and every width of bucket. Every edge
/// comes from a zone, never from dividing epoch seconds (EC-T1).
/// </summary>
public sealed class LocalCalendarRangeTests
{
    // 1 November 2026, midnight UTC, and the Eastern fall-back facts that
    // follow from it: the local day starts at 04:00Z (still on -4), the
    // clock falls back at 06:00Z, and the day ends at Nov 2 05:00Z: 25 hours.
    private static readonly long Nov1 = TestZones.Unix(2026, 11, 1, 0, 0, TimeSpan.Zero);
    private static readonly long FallBack = TestZones.Unix(2026, 11, 1, 6, 0, TimeSpan.Zero);
    private static readonly LocalCalendar Utc = new(TimeZoneInfo.Utc);

    [Fact(DisplayName = "the month containing an instant runs from its first day to the next month's")]
    public void the_month_containing_an_instant_runs_wall_to_wall()
    {
        var midNovember = TestZones.Unix(2026, 11, 15, 9, 30, TimeSpan.Zero);

        var month = Utc.MonthContaining(midNovember);

        Assert.Equal(TestZones.Unix(2026, 11, 1, 0, 0, TimeSpan.Zero), month.StartUtcSeconds);
        Assert.Equal(TestZones.Unix(2026, 12, 1, 0, 0, TimeSpan.Zero), month.EndUtcSeconds);
    }

    [Fact(DisplayName = "December's month ends in January of the next year")]
    public void decembers_month_ends_in_january_of_the_next_year()
    {
        var midDecember = TestZones.Unix(2026, 12, 15, 9, 30, TimeSpan.Zero);

        var month = Utc.MonthContaining(midDecember);

        Assert.Equal(TestZones.Unix(2026, 12, 1, 0, 0, TimeSpan.Zero), month.StartUtcSeconds);
        Assert.Equal(TestZones.Unix(2027, 1, 1, 0, 0, TimeSpan.Zero), month.EndUtcSeconds);
    }

    [Fact(DisplayName = "EC-T1 a fall-back month still runs from midnight to midnight")]
    public void a_fall_back_month_still_runs_from_midnight_to_midnight()
    {
        var calendar = new LocalCalendar(TestZones.Eastern());

        var month = calendar.MonthContaining(FallBack - 60);

        Assert.Equal(TestZones.Unix(2026, 11, 1, 0, 0, TimeSpan.FromHours(-4)), month.StartUtcSeconds);
        Assert.Equal(TestZones.Unix(2026, 12, 1, 0, 0, TimeSpan.FromHours(-5)), month.EndUtcSeconds);
    }

    [Fact(DisplayName = "the days ending with today list oldest first and walk real boundaries")]
    public void days_ending_with_today_list_oldest_first()
    {
        var noon = TestZones.Unix(2026, 11, 22, 12, 0, TimeSpan.Zero);

        var days = Utc.DaysEndingWith(noon, 7);

        Assert.Equal(7, days.Count);
        Assert.Equal(new DateOnly(2026, 11, 16), days[0].Date);
        Assert.Equal(new DateOnly(2026, 11, 22), days[^1].Date);
        for (var index = 1; index < days.Count; index++)
            Assert.Equal(days[index - 1].EndUtcSeconds, days[index].StartUtcSeconds);
    }

    [Fact(DisplayName = "a range of zero days is empty and a negative one is refused")]
    public void a_range_of_zero_days_is_empty_and_a_negative_one_is_refused()
    {
        Assert.Empty(Utc.DaysEndingWith(Nov1, 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => Utc.DaysEndingWith(Nov1, -1));
    }

    [Fact(DisplayName = "the last-N-days presets end with today and start at that day count's midnight")]
    public void last_n_days_presets_end_with_today()
    {
        var noon = TestZones.Unix(2026, 11, 22, 12, 0, TimeSpan.Zero);

        var week = Utc.Window(RangePreset.Last7Days, noon);

        Assert.Equal(TestZones.Unix(2026, 11, 16, 0, 0, TimeSpan.Zero), week.StartUtcSeconds);
        Assert.Equal(TestZones.Unix(2026, 11, 23, 0, 0, TimeSpan.Zero), week.EndUtcSeconds);
    }

    [Fact(DisplayName = "year-to-date starts at New Year's midnight in the zone")]
    public void year_to_date_starts_at_new_years_midnight()
    {
        var noon = TestZones.Unix(2026, 11, 22, 12, 0, TimeSpan.Zero);

        var year = Utc.Window(RangePreset.YearToDate, noon);

        Assert.Equal(TestZones.Unix(2026, 1, 1, 0, 0, TimeSpan.Zero), year.StartUtcSeconds);
        Assert.Equal(TestZones.Unix(2026, 11, 23, 0, 0, TimeSpan.Zero), year.EndUtcSeconds);
    }

    [Fact(DisplayName = "all-time starts at the earliest usage's day, or today on an empty store")]
    public void all_time_starts_at_the_earliest_day_or_today()
    {
        var noon = TestZones.Unix(2026, 11, 22, 12, 0, TimeSpan.Zero);
        var earliest = noon - 10 * 86_400;

        var tracked = Utc.Window(RangePreset.All, noon, earliest);
        Assert.Equal(TestZones.Unix(2026, 11, 12, 0, 0, TimeSpan.Zero), tracked.StartUtcSeconds);
        Assert.Equal(TestZones.Unix(2026, 11, 23, 0, 0, TimeSpan.Zero), tracked.EndUtcSeconds);

        var empty = Utc.Window(RangePreset.All, noon);
        Assert.Equal(TestZones.Unix(2026, 11, 22, 0, 0, TimeSpan.Zero), empty.StartUtcSeconds);
    }

    [Fact(DisplayName = "a whole-week window steps back a week at the same clock time")]
    public void a_whole_week_window_steps_back_a_week_at_the_same_clock_time()
    {
        var noon = TestZones.Unix(2026, 11, 22, 12, 0, TimeSpan.Zero);
        var week = Utc.Window(RangePreset.Last7Days, noon);

        var previous = Utc.Previous(week, throughUtcSeconds: noon);

        Assert.Equal(TestZones.Unix(2026, 11, 9, 0, 0, TimeSpan.Zero), previous.StartUtcSeconds);
        // The comparison stops where the running week stops counting: noon
        // a week ago, so yesterday-until-now compares with the same point
        // in its own period.
        Assert.Equal(noon - 7 * 86_400, previous.EndUtcSeconds);
    }

    [Fact(DisplayName = "EC-T1 a whole week across fall-back steps back at the same local midnights")]
    public void a_whole_week_across_fall_back_steps_back_at_local_midnights()
    {
        var calendar = new LocalCalendar(TestZones.Eastern());
        // The seven local days 26 October through 1 November, crossing the
        // fall-back, so the window is 169 hours long.
        var week = new TimeWindow(
            TestZones.Unix(2026, 10, 26, 0, 0, TimeSpan.FromHours(-4)),
            TestZones.Unix(2026, 11, 2, 0, 0, TimeSpan.FromHours(-5)));

        var previous = calendar.Previous(week);

        Assert.Equal(TestZones.Unix(2026, 10, 19, 0, 0, TimeSpan.FromHours(-4)), previous.StartUtcSeconds);
        Assert.Equal(TestZones.Unix(2026, 10, 26, 0, 0, TimeSpan.FromHours(-4)), previous.EndUtcSeconds);
        // The fall-back hour belongs to the later week only, so a week of
        // local midnights before it is exactly one hour shorter.
        Assert.Equal(week.LengthSeconds - 3600, previous.LengthSeconds);
    }

    [Fact(DisplayName = "a window that is not whole days steps back its own length")]
    public void a_window_that_is_not_whole_days_steps_back_its_own_length()
    {
        var start = TestZones.Unix(2026, 11, 22, 9, 15, TimeSpan.Zero);
        var window = new TimeWindow(start, start + 3600);

        var previous = Utc.Previous(window);

        Assert.Equal(start - 3600, previous.StartUtcSeconds);
        Assert.Equal(start, previous.EndUtcSeconds);
    }

    [Fact(DisplayName = "minute buckets are fixed spans aligned to the epoch")]
    public void minute_buckets_are_fixed_spans()
    {
        var start = TestZones.Unix(2026, 11, 22, 9, 0, TimeSpan.Zero);

        var buckets = Utc.Buckets(BucketWidth.Minute, new TimeWindow(start + 10, start + 130));

        Assert.Equal(3, buckets.Count);
        Assert.Equal(start, buckets[0].StartUtcSeconds);
        Assert.Equal(start + 60, buckets[1].StartUtcSeconds);
        Assert.Equal(start + 120, buckets[2].StartUtcSeconds);
    }

    [Fact(DisplayName = "the first and last day buckets reach outside a range that starts at noon")]
    public void day_buckets_reach_outside_a_range_that_starts_at_noon()
    {
        var noon = TestZones.Unix(2026, 11, 22, 12, 0, TimeSpan.Zero);
        var tomorrowNoon = noon + 86_400;

        var buckets = Utc.Buckets(BucketWidth.Day, new TimeWindow(noon, tomorrowNoon));

        Assert.Equal(2, buckets.Count);
        Assert.Equal(TestZones.Unix(2026, 11, 22, 0, 0, TimeSpan.Zero), buckets[0].StartUtcSeconds);
        Assert.Equal(TestZones.Unix(2026, 11, 24, 0, 0, TimeSpan.Zero), buckets[1].EndUtcSeconds);
    }

    [Fact(DisplayName = "EC-T1 an hour of the repeated clock is its own bucket, and adjacent hours never overlap")]
    public void an_hour_of_the_repeated_clock_is_its_own_bucket()
    {
        var calendar = new LocalCalendar(TestZones.Eastern());
        var first = TestZones.Unix(2026, 11, 1, 5, 30, TimeSpan.Zero);
        var second = TestZones.Unix(2026, 11, 1, 6, 30, TimeSpan.Zero);

        var firstBucket = calendar.Bucket(BucketWidth.Hour, first);
        var secondBucket = calendar.Bucket(BucketWidth.Hour, second);

        Assert.Equal(TestZones.Unix(2026, 11, 1, 5, 0, TimeSpan.Zero), firstBucket.StartUtcSeconds);
        Assert.Equal(FallBack, firstBucket.EndUtcSeconds);
        Assert.Equal(FallBack, secondBucket.StartUtcSeconds);
        Assert.Equal(FallBack + 3600, secondBucket.EndUtcSeconds);
    }

    [Fact(DisplayName = "EC-T1 a half-hour fall-back splits the hour at the transition too")]
    public void a_half_hour_fall_back_splits_the_hour_at_the_transition()
    {
        var calendar = new LocalCalendar(TestZones.HalfHour());
        // The zone's clock falls back half an hour at 02:00 local on
        // 1 November, which is 15:00Z on 31 October.
        var first = TestZones.Unix(2026, 10, 31, 14, 45, TimeSpan.Zero);
        var second = TestZones.Unix(2026, 10, 31, 15, 15, TimeSpan.Zero);

        var firstBucket = calendar.Bucket(BucketWidth.Hour, first);
        var secondBucket = calendar.Bucket(BucketWidth.Hour, second);

        Assert.Equal(TestZones.Unix(2026, 10, 31, 14, 0, TimeSpan.Zero), firstBucket.StartUtcSeconds);
        Assert.Equal(TestZones.Unix(2026, 10, 31, 15, 0, TimeSpan.Zero), firstBucket.EndUtcSeconds);
        Assert.Equal(TestZones.Unix(2026, 10, 31, 15, 0, TimeSpan.Zero), secondBucket.StartUtcSeconds);
        Assert.Equal(TestZones.Unix(2026, 10, 31, 16, 0, TimeSpan.Zero), secondBucket.EndUtcSeconds);
    }

    [Fact(DisplayName = "in a zone offset by half an hour an hour starts half past the UTC hour")]
    public void a_half_hour_zone_starts_its_hours_half_past()
    {
        var kolkata = TimeZoneInfo.CreateCustomTimeZone(
            "Test/PlusHalfHour", TimeSpan.FromHours(5) + TimeSpan.FromMinutes(30),
            "Test/PlusHalfHour", "Test/PlusHalfHour");
        var calendar = new LocalCalendar(kolkata);
        var instant = TestZones.Unix(2026, 11, 2, 16, 53, TimeSpan.Zero);

        var bucket = calendar.Bucket(BucketWidth.Hour, instant);

        Assert.Equal(1800, bucket.StartUtcSeconds % 3600);
        Assert.Equal(3600, bucket.LengthSeconds);
        Assert.True(bucket.StartUtcSeconds <= instant && instant < bucket.EndUtcSeconds);
    }

    [Fact(DisplayName = "month buckets walk month boundaries, and weeks walk the configured first day")]
    public void month_and_week_buckets_walk_their_boundaries()
    {
        var midNovember = TestZones.Unix(2026, 11, 15, 9, 0, TimeSpan.Zero);

        var months = Utc.Buckets(BucketWidth.Month, new TimeWindow(midNovember, midNovember + 90 * 86_400));
        Assert.Equal(4, months.Count);
        Assert.Equal(TestZones.Unix(2026, 11, 1, 0, 0, TimeSpan.Zero), months[0].StartUtcSeconds);
        Assert.Equal(TestZones.Unix(2027, 3, 1, 0, 0, TimeSpan.Zero), months[^1].EndUtcSeconds);

        // 22 November 2026 is a Sunday, the configured first day, so its
        // week bucket is exactly seven days.
        var sunday = TestZones.Unix(2026, 11, 22, 12, 0, TimeSpan.Zero);
        var week = Utc.Bucket(BucketWidth.Week, sunday);
        Assert.Equal(TestZones.Unix(2026, 11, 22, 0, 0, TimeSpan.Zero), week.StartUtcSeconds);
        Assert.Equal(TestZones.Unix(2026, 11, 29, 0, 0, TimeSpan.Zero), week.EndUtcSeconds);
    }

    [Fact(DisplayName = "a preset width follows the range's length, and compaction can refuse minutes")]
    public void automatic_widths_follow_the_range_length()
    {
        Assert.Equal(BucketWidth.Minute, BucketWidths.Automatic(new TimeWindow(0, 6 * 3_600)));
        Assert.Equal(BucketWidth.Hour, BucketWidths.Automatic(new TimeWindow(0, 6 * 3_600 + 1)));
        Assert.Equal(BucketWidth.Hour, BucketWidths.Automatic(new TimeWindow(0, 48 * 3_600)));
        Assert.Equal(BucketWidth.Day, BucketWidths.Automatic(new TimeWindow(0, 48 * 3_600 + 1)));
        Assert.Equal(BucketWidth.Day, BucketWidths.Automatic(new TimeWindow(0, 90 * 86_400)));
        Assert.Equal(BucketWidth.Week, BucketWidths.Automatic(new TimeWindow(0, 90 * 86_400 + 1)));
        Assert.Equal(BucketWidth.Week, BucketWidths.Automatic(new TimeWindow(0, 731 * 86_400)));
        Assert.Equal(BucketWidth.Month, BucketWidths.Automatic(new TimeWindow(0, 731 * 86_400 + 1)));
        Assert.True(BucketWidths.Compare(BucketWidth.Minute, BucketWidth.Month) < 0);
    }
}
