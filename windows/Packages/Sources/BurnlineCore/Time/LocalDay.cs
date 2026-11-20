//
//  LocalDay.cs
//  Burnline (Windows port)
//
//  Copyright (C) 2026 Challapalli Harshavardhan Reddy
//  Licensed under the GNU Affero General Public License v3. See LICENSE and NOTICE.
//

namespace BurnlineCore.Time;

/// <summary>
/// One local calendar day as a half-open range of UTC epoch seconds. The
/// length is 24 hours only when no clock change happened: across a
/// daylight-saving change it is 23 or 25 hours, and a date can be skipped
/// entirely (EC-T1). The edges come from the zone, never from dividing
/// epoch seconds.
/// </summary>
public readonly record struct LocalDay(DateOnly Date, long StartUtcSeconds, long EndUtcSeconds)
{
    /// <summary>The day's length, shorter or longer than a day across a clock change.</summary>
    public long LengthSeconds => EndUtcSeconds - StartUtcSeconds;

    public bool Contains(long utcSeconds) =>
        utcSeconds >= StartUtcSeconds && utcSeconds < EndUtcSeconds;
}
