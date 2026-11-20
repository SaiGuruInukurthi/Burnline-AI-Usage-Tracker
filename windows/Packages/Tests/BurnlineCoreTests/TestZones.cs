//
//  TestZones.cs
//  Burnline (Windows port)
//
//  Copyright (C) 2026 Challapalli Harshavardhan Reddy
//  Licensed under the GNU Affero General Public License v3. See LICENSE and NOTICE.
//

namespace BurnlineCoreTests;

/// <summary>
/// Zones built in memory for the calendar tests, so no case depends on
/// this machine's time-zone database. Every rule covers 2026 only, and
/// the transitions are fixed dates, which is exactly what the tests
/// want: known, printable instants.
/// </summary>
internal static class TestZones
{
    /// <summary>UTC seconds for a wall time in a stated offset.</summary>
    public static long Unix(int year, int month, int day, int hour, int minute, TimeSpan offset) =>
        new DateTimeOffset(year, month, day, hour, minute, 0, offset).ToUnixTimeSeconds();

    /// <summary>A zone with one daylight-saving rule over 2026.</summary>
    public static TimeZoneInfo Zone(
        string id, TimeSpan baseOffset, TimeSpan shift,
        (int Month, int Day, int Hour) spring, (int Month, int Day, int Hour) fall)
    {
        var rule = TimeZoneInfo.AdjustmentRule.CreateAdjustmentRule(
            new DateTime(2026, 1, 1), new DateTime(2026, 12, 31), shift,
            TimeZoneInfo.TransitionTime.CreateFixedDateRule(
                new DateTime(1, 1, 1, spring.Hour, 0, 0), spring.Month, spring.Day),
            TimeZoneInfo.TransitionTime.CreateFixedDateRule(
                new DateTime(1, 1, 1, fall.Hour, 0, 0), fall.Month, fall.Day));
        return TimeZoneInfo.CreateCustomTimeZone(id, baseOffset, id, id, id, new[] { rule });
    }

    /// <summary>The United States' 2026 shape: -5 base, +1 on Mar 8 at 02:00, back Nov 1 at 02:00.</summary>
    public static TimeZoneInfo Eastern() =>
        Zone("Test/Eastern", TimeSpan.FromHours(-5), TimeSpan.FromHours(1),
            (3, 8, 2), (11, 1, 2));

    /// <summary>Lord Howe's shape: a half-hour shift, which no whole-hour arithmetic can bucket.</summary>
    public static TimeZoneInfo HalfHour() =>
        Zone("Test/HalfHour", TimeSpan.FromHours(10) + TimeSpan.FromMinutes(30), TimeSpan.FromMinutes(30),
            (3, 8, 2), (11, 1, 2));

    /// <summary>A zone that springs forward exactly at midnight.</summary>
    public static TimeZoneInfo MidnightSpring() =>
        Zone("Test/MidnightSpring", TimeSpan.Zero, TimeSpan.FromHours(1),
            (3, 29, 0), (10, 25, 2));
}
