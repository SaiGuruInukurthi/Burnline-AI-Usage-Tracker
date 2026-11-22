//
//  HeatTests.cs
//  Burnline (Windows port)
//
//  Copyright (C) 2026 Challapalli Harshavardhan Reddy
//  Licensed under the GNU Affero General Public License v3. See LICENSE and NOTICE.
//

using BurnlineCore.Models;
using BurnlineCore.Money;
using Xunit;

namespace BurnlineCoreTests.Models;

/// <summary>
/// Heat is judged against the person's own history: the scale is built
/// from their busy stretches, and the flame only steps when a third of
/// the way is crossed.
/// </summary>
public sealed class HeatTests
{
    [Fact(DisplayName = "the starting scale describes moderate agent use")]
    public void TheStartingScaleDescribesModerateAgentUse()
    {
        Assert.Equal(new Nanodollars(5_000_000_000L), HeatScale.Starting.Typical);
        Assert.Equal(new Nanodollars(15_000_000_000L), HeatScale.Starting.Busy);
        Assert.Equal(new Nanodollars(40_000_000_000L), HeatScale.Starting.Peak);
    }

    [Fact(DisplayName = "a scale never runs backwards")]
    public void AScaleNeverRunsBackwards()
    {
        var clamped = new HeatScale(new Nanodollars(10), new Nanodollars(5), new Nanodollars(1));
        Assert.Equal(new Nanodollars(10), clamped.Busy);
        Assert.Equal(new Nanodollars(10), clamped.Peak);

        var raisedPeak = new HeatScale(new Nanodollars(10), new Nanodollars(20), new Nanodollars(15));
        Assert.Equal(new Nanodollars(20), raisedPeak.Busy);
        Assert.Equal(new Nanodollars(20), raisedPeak.Peak);
    }

    [Fact(DisplayName = "the scale is the median, the 75th and the 95th percentile of busy stretches")]
    public void TheScaleIsTheMedianThe75thAndThe95thPercentile()
    {
        // Twenty-four stretches costing 1 through 24 are twelve times that
        // an hour each: median 144, busy 216, peak 264.
        var costs = Enumerable.Range(1, 24).Select(step => (long)step).ToArray();

        var scale = new HeatScale(costs);

        Assert.Equal(new Nanodollars(144), scale.Typical);
        Assert.Equal(new Nanodollars(216), scale.Busy);
        Assert.Equal(new Nanodollars(264), scale.Peak);
    }

    [Fact(DisplayName = "fewer stretches than the fewest keep the starting scale")]
    public void FewerStretchesThanTheFewestKeepTheStartingScale()
    {
        var costs = Enumerable.Range(1, HeatScale.Fewest - 1).Select(step => (long)step).ToArray();

        var scale = new HeatScale(costs);

        Assert.Equal(HeatScale.Starting, scale);
    }

    [Fact(DisplayName = "empty stretches say nothing")]
    public void EmptyStretchesSayNothing()
    {
        var scale = new HeatScale(new[] { 0L, -3L });

        Assert.Equal(HeatScale.Starting, scale);
    }

    [Fact(DisplayName = "heat climbs by thirds across the scale's points")]
    public void HeatClimbsByThirdsAcrossTheScalesPoints()
    {
        var scale = new HeatScale(new Nanodollars(10_000_000_000L),
                                  new Nanodollars(20_000_000_000L),
                                  new Nanodollars(40_000_000_000L));
        var perHour = (long nanos) => new Nanodollars(nanos);

        Assert.Equal(0.0, scale.Heat(perHour(0)));
        Assert.Equal(0.0, scale.Heat(perHour(-5)));
        // Exactly typical is already a third of the way up.
        Assert.Equal(1.0 / 3, scale.Heat(perHour(10_000_000_000L)), 12);
        Assert.Equal(1.0 / 6, scale.Heat(perHour(5_000_000_000L)), 12);
        Assert.Equal(2.0 / 3, scale.Heat(perHour(20_000_000_000L)), 12);
        Assert.Equal(5.0 / 6, scale.Heat(perHour(30_000_000_000L)), 12);
        Assert.Equal(1.0, scale.Heat(perHour(40_000_000_000L)));
        Assert.Equal(1.0, scale.Heat(perHour(80_000_000_000L)));
    }

    [Fact(DisplayName = "an all-zero scale calls any burning a peak")]
    public void AnAllZeroScaleCallsAnyBurningAPeak()
    {
        var scale = new HeatScale(new Nanodollars(0), new Nanodollars(0), new Nanodollars(0));

        Assert.Equal(1.0, scale.Heat(new Nanodollars(1)));
    }

    [Fact(DisplayName = "the flame steps at two thirds, so a pace that keeps up with a busy one is not warm")]
    public void TheFlameStepsAtTwoThirds()
    {
        Assert.Equal(HeatStage.Idle, HeatStageExtensions.FromHeat(0));
        Assert.Equal(HeatStage.Idle, HeatStageExtensions.FromHeat(0.000_000_1));
        Assert.Equal(HeatStage.Warm, HeatStageExtensions.FromHeat(0.1));
        Assert.Equal(HeatStage.Warm, HeatStageExtensions.FromHeat(0.666_666_6));
        // Exactly two thirds already reads as hot.
        Assert.Equal(HeatStage.Hot, HeatStageExtensions.FromHeat(2.0 / 3));
        Assert.Equal(HeatStage.Hot, HeatStageExtensions.FromHeat(0.9));
        Assert.Equal(HeatStage.Blazing, HeatStageExtensions.FromHeat(1.0));
    }

    [Fact(DisplayName = "the stages order from idle to blazing")]
    public void TheStagesOrderFromIdleToBlazing()
    {
        Assert.True((int)HeatStage.Idle < (int)HeatStage.Warm);
        Assert.True((int)HeatStage.Warm < (int)HeatStage.Hot);
        Assert.True((int)HeatStage.Hot < (int)HeatStage.Blazing);
    }
}
