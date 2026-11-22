//
//  Countdown.cs
//  Burnline (Windows port)
//
//  Copyright (C) 2026 Challapalli Harshavardhan Reddy
//  Licensed under the GNU Affero General Public License v3. See LICENSE and NOTICE.
//

using System.Globalization;

namespace BurnlineCore.Time;

/// <summary>
/// Durations and moments as the tray, the dashboard and notifications
/// write them.
/// </summary>
public static class Countdown
{
    /// <summary>"1d 4h", "2h 48m", "52m", "under a minute". The two largest units.</summary>
    public static string Compact(long seconds)
    {
        if (seconds < 60) return "under a minute";
        var days = seconds / 86_400;
        var hours = seconds % 86_400 / 3_600;
        var minutes = seconds % 3_600 / 60;
        if (days > 0) return hours > 0 ? $"{days}d {hours}h" : $"{days}d";
        if (hours > 0) return minutes > 0 ? $"{hours}h {minutes}m" : $"{hours}h";
        return $"{minutes}m";
    }

    /// <summary>
    /// Seconds until <see cref="Compact"/> reads differently, so a live
    /// countdown redraws only when its text changes: once an hour while it
    /// shows days, once a minute while it shows minutes, and under a minute
    /// only when it reaches zero. Null once it has.
    /// </summary>
    public static long? NextChange(long remainingSeconds)
    {
        if (remainingSeconds <= 0) return null;
        if (remainingSeconds < 60) return remainingSeconds;
        if (remainingSeconds < 86_400) return remainingSeconds % 60 + 1;
        return remainingSeconds % 3_600 + 1;
    }

    /// <summary>
    /// "48 minutes", "2 hours 10 minutes", "9 hours", "3 days", for a
    /// sentence. Minutes are kept only while they matter.
    /// </summary>
    public static string Spoken(long seconds)
    {
        string Plural(long n, string noun) => $"{n} {noun}{(n == 1 ? "" : "s")}";
        if (seconds < 60) return "under a minute";
        var minutes = seconds / 60;
        if (minutes < 60) return Plural(minutes, "minute");
        var hours = minutes / 60;
        if (hours < 3 && minutes % 60 > 0)
            return $"{Plural(hours, "hour")} {Plural(minutes % 60, "minute")}";
        if (hours < 24) return Plural((seconds + 1_800) / 3_600, "hour");
        return Plural((seconds + 43_200) / 86_400, "day");
    }

    /// <summary>
    /// "11:20 PM" today, "9:00 AM tomorrow", "Tue 9:00 AM" within the week,
    /// "Nov 9, 9:00 AM" beyond, on the user's calendar and in their culture.
    /// </summary>
    public static string Moment(long instantSeconds, long nowSeconds, LocalCalendar calendar,
        CultureInfo? culture = null)
    {
        culture ??= CultureInfo.CurrentCulture;
        var local = TimeZoneInfo.ConvertTime(DateTimeOffset.FromUnixTimeSeconds(instantSeconds), calendar.Zone);
        string ShortTime() => local.ToString(culture.DateTimeFormat.ShortTimePattern, culture);

        var day = calendar.DayContaining(instantSeconds).Date;
        var today = calendar.DayContaining(nowSeconds);
        if (day == today.Date) return ShortTime();

        // The end instant of today's window belongs to tomorrow, wherever a
        // daylight-saving change put it.
        var tomorrow = calendar.DayContaining(today.EndUtcSeconds);
        if (day == tomorrow.Date) return ShortTime() + " tomorrow";

        if (instantSeconds - nowSeconds < 6 * 86_400 && instantSeconds > nowSeconds)
        {
            var weekday = culture.DateTimeFormat.GetAbbreviatedDayName(local.DayOfWeek);
            return $"{weekday} {ShortTime()}";
        }

        var month = culture.DateTimeFormat.GetAbbreviatedMonthName(local.Month);
        return $"{month} {local.Day}, {ShortTime()}";
    }
}
