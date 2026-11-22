//
//  Retention.cs
//  Burnline (Windows port)
//
//  Copyright (C) 2026 Challapalli Harshavardhan Reddy
//  Licensed under the GNU Affero General Public License v3. See LICENSE and NOTICE.
//

namespace BurnlineCore.Models;

/// <summary>
/// How long every event is kept in full. Older history is compacted into
/// 15-minute totals, which keep lifetime tokens, cost and charts exact but
/// drop per-event detail, so the database stays near the window's size.
/// </summary>
public enum DetailRetention
{
    NinetyDays = 90,
    HalfYear = 180,
    Year = 365,
    /// <summary>Keeps every event in full, forever.</summary>
    Forever = 0,
}

public static class DetailRetentionExtensions
{
    /// <summary>Small enough that a heavy user's database settles near
    /// 2 GB, long enough to drill into any session from the last six
    /// months.</summary>
    public static DetailRetention Default => DetailRetention.HalfYear;

    /// <summary>The settings value, stored as a number of days; 0 is
    /// forever.</summary>
    public static DetailRetention FromDays(int days)
    {
        foreach (DetailRetention value in Enum.GetValues<DetailRetention>())
            if ((int)value == days)
                return value;
        return Default;
    }

    /// <summary>The window in seconds; null keeps every event.</summary>
    public static long? WindowSeconds(this DetailRetention retention) =>
        retention == DetailRetention.Forever ? null : (long)(int)retention * 86_400;
}

/// <summary>
/// How far back history is kept at all. Unlike the detail window, which only
/// compacts, this deletes: usage older than it is gone from Burnline, and
/// comes back only while a provider still keeps it.
/// </summary>
public enum HistoryRetention
{
    Forever = 0,
    OneYear = 1,
    TwoYears = 2,
    FiveYears = 5,
}

public static class HistoryRetentionExtensions
{
    /// <summary>Lifetime history is the point of Burnline, so nothing is
    /// deleted unless the user asks.</summary>
    public static HistoryRetention Default => HistoryRetention.Forever;

    /// <summary>The settings value, stored as a number of years; 0 is
    /// forever.</summary>
    public static HistoryRetention FromYears(int years)
    {
        foreach (HistoryRetention value in Enum.GetValues<HistoryRetention>())
            if ((int)value == years)
                return value;
        return Default;
    }

    /// <summary>The span kept, in seconds; null keeps everything.</summary>
    public static long? WindowSeconds(this HistoryRetention retention) =>
        retention == HistoryRetention.Forever ? null : (long)(int)retention * 365 * 86_400;
}
