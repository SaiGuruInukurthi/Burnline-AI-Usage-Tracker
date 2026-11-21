//
//  QuotaCycle.cs
//  Burnline (Windows port)
//
//  Copyright (C) 2026 Challapalli Harshavardhan Reddy
//  Licensed under the GNU Affero General Public License v3. See LICENSE and NOTICE.
//

namespace BurnlineCore.Quota;

/// <summary>
/// One quota window the store's history can see: when it began, when it
/// reset, and the most of its limit seen used. The shared piece of the
/// achievements model, needed by quota history and the Limits page.
/// </summary>
public sealed record QuotaCycle(
    string Provider,
    string Key,
    long StartSeconds,
    long EndSeconds,
    double Peak,
    bool IsConfirmedClosed);

/// <summary>One point of the open window's readings.</summary>
public sealed record LimitReading(long AtSeconds, double Percent);

/// <summary>
/// One quota window's story for the Limits page: how the open window has
/// filled since it began, how full the windows before it got, and the
/// usage this machine sent in it. Built from recorded observations only, so
/// it shows what was seen, never an interpolation between sightings.
/// </summary>
public sealed record LimitHistory(
    IReadOnlyList<LimitReading> Readings,
    IReadOnlyList<QuotaCycle> Past,
    Usage.UsageTotals? Usage = null)
{
    /// <summary>Past windows kept: enough to see a habit, few enough to read at once.</summary>
    public const int PastLimit = 12;

    /// <summary>
    /// The window's history from every observation of its quota and every
    /// cycle recorded: readings from its start on, and the cycles of the
    /// same quota that ended by then.
    /// </summary>
    public static LimitHistory Of(QuotaSnapshot window, IReadOnlyList<QuotaSnapshot> observations,
                                  IReadOnlyList<QuotaCycle> cycles, Usage.UsageTotals? usage = null)
    {
        long start = window.WindowStartedAtSeconds ?? window.ObservedAtSeconds;
        var readings = observations
            .Where(point => point.Key == window.Key && point.ObservedAtSeconds >= start && point.PercentageUsed is not null)
            .Select(point => new LimitReading(point.ObservedAtSeconds, point.PercentageUsed!.Value))
            .OrderBy(point => point.AtSeconds)
            .ToList();
        var past = cycles
            .Where(cycle => cycle.Provider == window.Provider && cycle.Key == window.Key && cycle.EndSeconds <= start)
            .OrderBy(cycle => cycle.EndSeconds)
            .TakeLast(PastLimit)
            .ToList();
        return new LimitHistory(readings, past, usage);
    }

    /// <summary>Past windows that reached their limit, ending within <paramref name="seconds"/> of <paramref name="now"/>.</summary>
    public int CappedWithin(long seconds, long now) =>
        Past.Count(cycle => cycle.Peak >= 100 && now - cycle.EndSeconds <= seconds);

    /// <summary>The mean of past windows' peaks; null before any closed.</summary>
    public double? AveragePeak =>
        Past.Count == 0 ? null : Past.Average(cycle => cycle.Peak);
}
