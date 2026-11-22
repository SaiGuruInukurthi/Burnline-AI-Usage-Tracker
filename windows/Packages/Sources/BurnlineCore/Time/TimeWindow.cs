//
//  TimeWindow.cs
//  Burnline (Windows port)
//
//  Copyright (C) 2026 Challapalli Harshavardhan Reddy
//  Licensed under the GNU Affero General Public License v3. See LICENSE and NOTICE.
//

namespace BurnlineCore.Time;

/// <summary>
/// A half-open span of UTC seconds: start inclusive, end exclusive.
/// </summary>
public readonly record struct TimeWindow(long StartUtcSeconds, long EndUtcSeconds)
{
    public long LengthSeconds => EndUtcSeconds - StartUtcSeconds;
}
