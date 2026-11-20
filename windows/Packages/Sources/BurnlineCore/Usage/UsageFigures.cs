//
//  UsageFigures.cs
//  Burnline (Windows port)
//
//  Copyright (C) 2026 Challapalli Harshavardhan Reddy
//  Licensed under the GNU Affero General Public License v3. See LICENSE and NOTICE.
//

using BurnlineCore.Time;

namespace BurnlineCore.Usage;

/// <summary>One local calendar day's totals.</summary>
public sealed record LocalDayFigures(LocalDay Day, UsageTotals Totals);

/// <summary>
/// Groups ordered usage events into local calendar days. Only days with
/// events appear: an empty day is presented explicitly where it is shown
/// (EC-U1) and is not invented here.
/// </summary>
public static class UsageFigures
{
    public static IReadOnlyList<LocalDayFigures> ByLocalDay(
        IEnumerable<UsageEvent> events, LocalCalendar calendar)
    {
        var days = new List<LocalDayFigures>();
        var open = false;
        var day = default(LocalDay);
        var totals = UsageTotals.Zero;
        var lastTimestamp = long.MinValue;

        foreach (var usage in events)
        {
            if (usage.TimestampUtcSeconds < lastTimestamp)
                throw new ArgumentException("events must arrive in timestamp order to be grouped", nameof(events));
            lastTimestamp = usage.TimestampUtcSeconds;

            var containing = calendar.DayContaining(usage.TimestampUtcSeconds);
            if (!open || containing != day)
            {
                if (open)
                    days.Add(new LocalDayFigures(day, totals));
                day = containing;
                totals = UsageTotals.Zero;
                open = true;
            }
            totals = totals.Plus(usage);
        }

        if (open)
            days.Add(new LocalDayFigures(day, totals));
        return days;
    }
}
