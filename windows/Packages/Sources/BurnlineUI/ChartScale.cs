//
//  ChartScale.cs
//  Burnline (Windows port)
//
//  Copyright (C) 2026 Challapalli Harshavardhan Reddy
//  Licensed under the GNU Affero General Public License v3. See LICENSE and NOTICE.
//

namespace BurnlineUI;

/// <summary>
/// The value axis the chart draws against. The Mac picks its axis the same
/// way: a 1-2-2.5-5 ladder times a power of ten, so the top gridline is a
/// number a person would have chosen, and the tallest bar always fits
/// under it.
/// </summary>
public static class ChartScale
{
    /// <summary>How many gridlines the axis draws, the top one labelled.</summary>
    public const int Divisions = 4;

    /// <summary>The smallest ladder value that fits above the largest bar.
    /// Zero or less draws against 1, so an empty chart still has an axis.</summary>
    public static double AxisMax(double largest)
    {
        if (double.IsNaN(largest) || largest <= 0)
            return 1;
        var power = Math.Pow(10, Math.Floor(Math.Log10(largest)));
        foreach (var step in new[] { 1.0, 2.0, 2.5, 5.0, 10.0 })
        {
            var candidate = step * power;
            if (candidate >= largest)
                return candidate;
        }
        return 10.0 * power;
    }
}
