//
//  AchievementTextTests.cs
//  Burnline (Windows port)
//
//  Copyright (C) 2026 Challapalli Harshavardhan Reddy
//  Licensed under the GNU Affero General Public License v3. See LICENSE and NOTICE.
//

using Xunit;
using System.Globalization;
using BurnlineCore.Time;
using BurnlineUI.Medals;

namespace BurnlineUITests.Medals;

public sealed class AchievementTextTests
{
    [Fact(DisplayName = "A month tier reads as its month and year")]
    public void Month_tier_reads_as_month_and_year()
    {
        var november = CultureInfo.CurrentCulture.DateTimeFormat.MonthNames[10];

        Assert.Equal($"{november} 2026", AchievementText.Month("2026-11"));
    }

    [Fact(DisplayName = "A tier that is not a month reads as nothing")]
    public void Non_month_tier_reads_as_nothing()
    {
        Assert.Null(AchievementText.Month("2026-13"));
        Assert.Null(AchievementText.Month("2026-00"));
        Assert.Null(AchievementText.Month("2026-11-02"));
        Assert.Null(AchievementText.Month("nope"));
        Assert.Null(AchievementText.Month(""));
    }

    [Fact(DisplayName = "A day tier reads as the day and its month")]
    public void Day_tier_reads_as_day_and_month()
    {
        Assert.Equal("2 Nov", AchievementText.Day("2026-11-02"));
    }

    [Fact(DisplayName = "A day past the month's end normalises as the Mac's calendar does")]
    public void Day_past_month_end_normalises()
    {
        Assert.Equal("2 Mar", AchievementText.Day("2026-02-30"));
        Assert.Equal("1 Dec", AchievementText.Day("2026-11-31"));
    }

    [Fact(DisplayName = "A tier that is not a day reads as nothing")]
    public void Non_day_tier_reads_as_nothing()
    {
        Assert.Null(AchievementText.Day("2026-13-01"));
        Assert.Null(AchievementText.Day("2026-11-00"));
        Assert.Null(AchievementText.Day("2026-11"));
        Assert.Null(AchievementText.Day("[none]"));
    }

    [Fact(DisplayName = "An instant reads as its date in the calendar's zone")]
    public void Instant_reads_as_its_local_date()
    {
        var utc = new LocalCalendar(TimeZoneInfo.Utc);
        var instant = new DateTimeOffset(2026, 11, 2, 9, 0, 0, TimeSpan.Zero).ToUnixTimeSeconds();
        Assert.Equal("Nov 2, 2026", AchievementText.Date(instant, utc));

        // 23:30 UTC is already the next day in a zone two hours ahead.
        var ahead = new LocalCalendar(
            TimeZoneInfo.CreateCustomTimeZone("Test+2", TimeSpan.FromHours(2), "Test+2", "Test+2"));
        var late = new DateTimeOffset(2026, 11, 1, 23, 30, 0, TimeSpan.Zero).ToUnixTimeSeconds();
        Assert.Equal("Nov 2, 2026", AchievementText.Date(late, ahead));
    }
}
