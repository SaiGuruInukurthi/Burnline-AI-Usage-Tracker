//
//  ChartScaleTests.cs
//  Burnline (Windows port)
//
//  Copyright (C) 2026 Challapalli Harshavardhan Reddy
//  Licensed under the GNU Affero General Public License v3. See LICENSE and NOTICE.
//

using BurnlineUI;
using Xunit;

namespace BurnlineUITests;

public sealed class ChartScaleTests
{
    [Fact(DisplayName = "The axis tops the largest bar on a 1-2-2.5-5 ladder")]
    public void Axis_max_fits_the_largest_bar_on_the_ladder()
    {
        Assert.Equal(5, ChartScale.AxisMax(4));        // 4 -> 5
        Assert.Equal(5, ChartScale.AxisMax(5));        // exactly on the rung
        Assert.Equal(10, ChartScale.AxisMax(6));       // 6 -> next power
        Assert.Equal(20, ChartScale.AxisMax(12.4));    // 12.4 -> 2 * 10
        Assert.Equal(25, ChartScale.AxisMax(24));      // 24 -> 2.5 * 10
        Assert.Equal(1_000_000, ChartScale.AxisMax(999_600));
        Assert.Equal(1_000_000_000, ChartScale.AxisMax(999_600_000));
    }

    [Fact(DisplayName = "An empty or negative chart still has an axis")]
    public void Axis_max_survives_degenerate_input()
    {
        Assert.Equal(1, ChartScale.AxisMax(0));
        Assert.Equal(1, ChartScale.AxisMax(-5));
        Assert.Equal(1, ChartScale.AxisMax(double.NaN));
    }

    [Fact(DisplayName = "The axis draws four gridlines, the top one labelled")]
    public void The_division_count_is_the_chart_the_mac_draws()
    {
        Assert.Equal(4, ChartScale.Divisions);
    }
}
