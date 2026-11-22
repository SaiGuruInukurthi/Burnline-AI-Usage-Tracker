//
//  CountdownTests.cs
//  Burnline (Windows port)
//
//  Copyright (C) 2026 Challapalli Harshavardhan Reddy
//  Licensed under the GNU Affero General Public License v3. See LICENSE and NOTICE.
//

using System.Globalization;
using BurnlineCore.Time;
using Xunit;

namespace BurnlineCoreTests.Time;

public sealed class CountdownTests
{
    private static readonly LocalCalendar Calendar = new(TimeZoneInfo.Utc);
    private static readonly CultureInfo Culture = CultureInfo.GetCultureInfo("en-US");

    [Theory]
    [InlineData(59L, "under a minute")]
    [InlineData(61L, "1m")]
    [InlineData(3_660L, "1h 1m")]
    [InlineData(3_720L, "1h 2m")]
    [InlineData(10_080L, "2h 48m")]
    [InlineData(86_400L, "1d")]
    [InlineData(90_000L, "1d 1h")]
    [InlineData(100_800L, "1d 4h")]
    [InlineData(1_728_000L, "20d")]
    public void compact_shows_the_two_largest_units(long seconds, string expected)
    {
        Assert.Equal(expected, Countdown.Compact(seconds));
    }

    [Theory]
    [InlineData(30L, "under a minute")]
    [InlineData(2_880L, "48 minutes")]
    [InlineData(7_800L, "2 hours 10 minutes")]
    [InlineData(10_200L, "2 hours 50 minutes")]
    [InlineData(32_400L, "9 hours")]
    [InlineData(43_200L, "12 hours")]
    [InlineData(86_400L, "1 day")]
    [InlineData(259_300L, "3 days")]
    public void spoken_keeps_minutes_only_while_they_matter(long seconds, string expected)
    {
        Assert.Equal(expected, Countdown.Spoken(seconds));
    }

    [Fact]
    public void spoken_hours_round_to_the_nearest_half_day_and_days_to_the_nearest()
    {
        // 35 hours rounds to 1 day; 43,200 + 21,600 keeps minutes out of it.
        Assert.Equal("1 day", Countdown.Spoken(35 * 3_600));
        Assert.Equal("2 days", Countdown.Spoken(2 * 86_400 + 21_600));
    }

    [Fact]
    public void next_change_redraws_only_when_the_text_changes()
    {
        Assert.Null(Countdown.NextChange(0));
        Assert.Equal(30L, Countdown.NextChange(30));
        Assert.Equal(31L, Countdown.NextChange(90));
        Assert.Equal(1L, Countdown.NextChange(90_000));
        Assert.Equal(1L, Countdown.NextChange(3_600));
    }

    [Fact]
    public void moment_names_today_tomorrow_this_week_and_beyond()
    {
        // Midnight Sunday 22 November 2026 UTC.
        const long now = 1_795_305_600;

        Assert.Equal("11:20 AM", Countdown.Moment(now + 11 * 3_600 + 20 * 60, now, Calendar, Culture));
        Assert.Equal("3:00 AM tomorrow", Countdown.Moment(now + 27 * 3_600, now, Calendar, Culture));
        // Midnight Wednesday 25 November is within the week.
        Assert.Equal("Wed 12:00 AM", Countdown.Moment(now + 3 * 86_400, now, Calendar, Culture));
        // Midnight Monday 30 November is beyond it.
        Assert.Equal("Nov 30, 12:00 AM", Countdown.Moment(now + 8 * 86_400, now, Calendar, Culture));
    }

    [Fact]
    public void moment_belongs_the_day_edge_to_tomorrow_wherever_a_zone_moved_it()
    {
        // New York turns back one hour on 1 November 2026: the local day
        // ending 2 November 00:00 EDT is 25 hours long. Its end instant
        // still reads "tomorrow" from anywhere inside 1 November.
        var zone = TimeZoneInfo.FindSystemTimeZoneById("Eastern Standard Time");
        var calendar = new LocalCalendar(zone);
        var culture = CultureInfo.GetCultureInfo("en-US");
        const long middayFirst = 1_793_534_400; // 1 November 2026, 12:00 UTC

        var day = calendar.DayContaining(middayFirst);
        var moment = Countdown.Moment(day.EndUtcSeconds - 1, middayFirst, calendar, culture);
        Assert.Equal("11:59 PM", moment);
        Assert.StartsWith("12:00 AM tomorrow",
            Countdown.Moment(day.EndUtcSeconds, middayFirst, calendar, culture));
    }
}
