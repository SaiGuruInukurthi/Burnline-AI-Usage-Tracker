//
//  Buckets.cs
//  Burnline (Windows port)
//
//  Copyright (C) 2026 Challapalli Harshavardhan Reddy
//  Licensed under the GNU Affero General Public License v3. See LICENSE and NOTICE.
//

using BurnlineCore.Usage;

namespace BurnlineCore.Time;

/// <summary>
/// How wide a chart's buckets are. Minutes and quarter hours are fixed
/// lengths; hours and longer follow the user's calendar, so a day bucket on
/// a daylight-saving change is 23 or 25 hours long.
/// </summary>
public enum BucketWidth
{
    Minute,
    QuarterHour,
    Hour,
    Day,
    Week,
    Month,
}

public static class BucketWidths
{
    /// <summary>
    /// The width for a range, so a chart has between a few dozen and a few
    /// hundred points: up to 6 hours by minute, 48 hours by hour, 90 days by
    /// day, two years by week, longer by month.
    /// </summary>
    public static BucketWidth Automatic(TimeWindow window) =>
        window.LengthSeconds switch
        {
            <= 6 * 3_600 => BucketWidth.Minute,
            <= 48 * 3_600 => BucketWidth.Hour,
            <= 90 * 86_400 => BucketWidth.Day,
            <= 731 * 86_400 => BucketWidth.Week,
            _ => BucketWidth.Month,
        };

    /// <summary>The declaration order: minutes are the narrowest.</summary>
    public static int Compare(BucketWidth a, BucketWidth b) =>
        ((int)a).CompareTo((int)b);
}

/// <summary>
/// The ranges the dashboard offers: its presets plus any exact window a
/// comparison needs. A preset resolves on the user's calendar at the
/// moment it is asked for.
/// </summary>
public abstract record RangePreset
{
    private RangePreset() { }

    public static readonly RangePreset Today = new TodayPreset();
    public static readonly RangePreset Last7Days = new Last7DaysPreset();
    public static readonly RangePreset Last30Days = new Last30DaysPreset();
    public static readonly RangePreset Last90Days = new Last90DaysPreset();
    public static readonly RangePreset YearToDate = new YearToDatePreset();
    public static readonly RangePreset LastYear = new LastYearPreset();
    public static readonly RangePreset All = new AllPreset();

    /// <summary>An exact span, as a comparison or a custom range gives it.</summary>
    public sealed record Custom(TimeWindow Window) : RangePreset;

    private sealed record TodayPreset : RangePreset;
    private sealed record Last7DaysPreset : RangePreset;
    private sealed record Last30DaysPreset : RangePreset;
    private sealed record Last90DaysPreset : RangePreset;
    private sealed record YearToDatePreset : RangePreset;
    private sealed record LastYearPreset : RangePreset;
    private sealed record AllPreset : RangePreset;
}
