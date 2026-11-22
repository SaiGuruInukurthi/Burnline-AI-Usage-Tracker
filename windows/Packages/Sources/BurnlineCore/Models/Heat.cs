//
//  Heat.cs
//  Burnline (Windows port)
//
//  Copyright (C) 2026 Challapalli Harshavardhan Reddy
//  Licensed under the GNU Affero General Public License v3. See LICENSE and NOTICE.
//

using BurnlineCore.Money;

namespace BurnlineCore.Models;

/// <summary>
/// How hard usage is burning right now, judged against this person's own
/// history rather than fixed figures: what is hot for one is idle for
/// another. Measured in equivalent cost an hour, which follows real work
/// and compares fairly across providers, where processed tokens are mostly
/// cache re-reads.
///
/// The scale is three points from the history's busy stretches: the
/// typical one (the median), a busy one (the 75th percentile) and a peak
/// (the 95th). Heat climbs from 0 to 1 across them.
/// </summary>
public readonly record struct HeatScale
{
    /// <summary>The stretch the history is cut into, and the present measured over.</summary>
    public const long Span = 5 * 60;

    /// <summary>How far back the history is read.</summary>
    public const long Lookback = 30 * 86_400;

    /// <summary>Fewer busy stretches than this say too little; the default holds.</summary>
    public const int Fewest = 24;

    public Nanodollars Typical { get; }
    public Nanodollars Busy { get; }
    public Nanodollars Peak { get; }

    /// <summary>A scale that never runs backwards.</summary>
    public HeatScale(Nanodollars typical, Nanodollars busy, Nanodollars peak)
    {
        Typical = typical;
        Busy = busy.Value >= typical.Value ? busy : typical;
        Peak = peak.Value >= Busy.Value ? peak : Busy;
    }

    /// <summary>Until there is enough history: a scale for moderate agent use.</summary>
    public static HeatScale Starting { get; } = new(
        new Nanodollars(5 * Nanodollars.PerDollar),
        new Nanodollars(15 * Nanodollars.PerDollar),
        new Nanodollars(40 * Nanodollars.PerDollar));

    /// <summary>
    /// The scale from the costs of busy stretches <paramref name="spanSeconds"/>
    /// long, or the starting one when they are too few to say anything.
    /// </summary>
    public HeatScale(IReadOnlyList<long> spanCosts, long spanSeconds = Span)
    {
        var perHour = spanCosts
            .Where(cost => cost > 0)
            .Select(cost => checked(cost * (3_600 / spanSeconds)))
            .OrderBy(cost => cost)
            .ToArray();
        if (perHour.Length < Fewest)
        {
            this = Starting;
            return;
        }
        Typical = Percentile(perHour, 0.5);
        Busy = Percentile(perHour, 0.75);
        Peak = Percentile(perHour, 0.95);
    }

    private static Nanodollars Percentile(long[] sortedPerHour, double fraction) =>
        new(sortedPerHour[Math.Min(sortedPerHour.Length - 1, (int)((sortedPerHour.Length - 1) * fraction))]);

    /// <summary>
    /// 0 with nothing burning, a third at a typical pace, two thirds when
    /// busy, 1 at a peak and beyond.
    /// </summary>
    public double Heat(Nanodollars costPerHour)
    {
        var value = (double)costPerHour.Value;
        if (value <= 0) return 0;
        var points = new[] { 0d, (double)Typical.Value, (double)Busy.Value, (double)Peak.Value };
        for (var index = 1; index < points.Length; index++)
        {
            if (value < points[index])
            {
                var low = points[index - 1];
                var high = points[index];
                var within = high > low ? (value - low) / (high - low) : 1;
                return (index - 1 + within) / (points.Length - 1);
            }
        }
        return 1;
    }
}

/// <summary>Heat said in steps, for the tray's flame, which changes only when the step does.</summary>
public enum HeatStage
{
    Idle = 0,
    Warm = 1,
    Hot = 2,
    Blazing = 3,
}

public static class HeatStageExtensions
{
    /// <summary>The step heat <paramref name="heat"/> is in. Exactly two
    /// thirds already reads as hot: a pace that keeps up with a busy one is
    /// not called warm.</summary>
    public static HeatStage FromHeat(double heat) => heat switch
    {
        < 0.000_001 => HeatStage.Idle,
        < 2.0 / 3 => HeatStage.Warm,
        < 1 => HeatStage.Hot,
        _ => HeatStage.Blazing,
    };
}
