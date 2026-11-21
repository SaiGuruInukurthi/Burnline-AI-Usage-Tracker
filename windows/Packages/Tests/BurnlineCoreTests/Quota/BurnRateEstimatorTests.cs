//
//  BurnRateEstimatorTests.cs
//  Burnline (Windows port)
//
//  Copyright (C) 2026 Challapalli Harshavardhan Reddy
//  Licensed under the GNU Affero General Public License v3. See LICENSE and NOTICE.
//

using BurnlineCore.Providers;
using BurnlineCore.Quota;
using Xunit;

namespace BurnlineCoreTests.Quota;

public sealed class BurnRateEstimatorTests
{
    private const long T0 = 1_795_000_000;

    private static QuotaSnapshot Point(long at, double percent, long? startedAt = null, long? resetAt = null) =>
        new(ProviderKeys.Codex, "five_hour", "5-hour", QuotaScope.Account, at,
            Used: null, Remaining: null, Limit: null, Unit: "percent", PercentageUsed: percent,
            WindowStartedAtSeconds: startedAt, ResetAtSeconds: resetAt,
            Status: QuotaColumns.ForPercent(percent), Source: "test");

    [Fact(DisplayName = "Nothing to estimate from is a gap, not a zero")]
    public void nothing_to_estimate_from_is_a_gap_not_a_zero()
    {
        var outcome = BurnRateEstimator.Estimate([], T0);
        Assert.Equal(BurnRateGap.NotEnoughData, outcome.Gap);
        Assert.Null(outcome.Rate);

        outcome = BurnRateEstimator.Estimate([Point(T0, 40)], T0);
        Assert.Equal(BurnRateGap.NotEnoughData, outcome.Gap);
    }

    [Fact(DisplayName = "The newest figure being stale is a stale gap")]
    public void the_newest_figure_being_stale_is_a_stale_gap()
    {
        var points = new List<QuotaSnapshot>
        {
            Point(T0 - BurnRateEstimator.MinimumSpanSeconds, 10),
            Point(T0, 40),
        };
        var outcome = BurnRateEstimator.Estimate(points, T0 + ProviderQuotaState.StaleAfterSeconds + 1);
        Assert.Equal(BurnRateGap.Stale, outcome.Gap);
    }

    [Fact(DisplayName = "Two points half an hour apart give their exact line: sixty points an hour")]
    public void two_points_half_an_hour_apart_give_their_exact_line()
    {
        var points = new List<QuotaSnapshot>
        {
            Point(T0 - 1_800, 10),
            Point(T0, 40),
        };
        var outcome = BurnRateEstimator.Estimate(points, T0);

        Assert.True(outcome.IsRate, $"expected a rate, got {outcome.Gap}");
        var rate = outcome.Rate!;
        Assert.Equal(60.0, rate.PercentPerHour, 9);
        Assert.Equal(BurnRateBasis.Recent, rate.Basis);
        Assert.Equal(40, rate.PercentUsed);
        // (100 − 40) / 60 per hour is one hour out.
        Assert.Equal(T0 + 3_600, rate.ProjectedExhaustionSeconds);
    }

    [Fact(DisplayName = "EC-Q1 a banked reset's drop is never averaged across")]
    public void a_banked_resets_drop_is_never_averaged_across()
    {
        // 50 before the reset, 10 after it: the fall belongs to the window
        // that ended, so no rate can be drawn from the pair.
        var points = new List<QuotaSnapshot>
        {
            Point(T0 - 1_800, 50),
            Point(T0, 10),
        };
        var outcome = BurnRateEstimator.Estimate(points, T0);
        Assert.Equal(BurnRateGap.NotEnoughData, outcome.Gap);
    }

    [Fact(DisplayName = "Points before a new window start are excluded from the fit; the window's own average is the pace")]
    public void points_before_a_new_window_start_are_excluded_from_the_fit()
    {
        var points = new List<QuotaSnapshot>
        {
            Point(T0 - 1_800, 10, startedAt: T0 - 18_000),
            Point(T0, 15, startedAt: T0 - 1_800),
        };
        var outcome = BurnRateEstimator.Estimate(points, T0);

        // The earlier point belongs to the window that ended, so no fit can
        // be drawn; the current window has run 1,800 seconds at 15 percent,
        // which is thirty points an hour.
        var rate = outcome.Rate!;
        Assert.True(outcome.IsRate);
        Assert.Equal(BurnRateBasis.Window, rate.Basis);
        Assert.Equal(30.0, rate.PercentPerHour, 9);
    }

    [Fact(DisplayName = "While recent usage is idle, the whole window is the pace")]
    public void while_recent_usage_is_idle_the_whole_window_is_the_pace()
    {
        long start = T0 - 7_200;
        // Twelve points of a window that began two hours ago: six points
        // an hour, and the window resets long before it would run out.
        var points = new List<QuotaSnapshot>
        {
            Point(T0 - 7_200, 0, startedAt: start, resetAt: T0 + 28_800),
            Point(T0, 12, startedAt: start, resetAt: T0 + 28_800),
        };
        var outcome = BurnRateEstimator.Estimate(points, T0);

        var rate = outcome.Rate!;
        Assert.True(outcome.IsRate);
        Assert.Equal(BurnRateBasis.Window, rate.Basis);
        Assert.Equal(6.0, rate.PercentPerHour, 9); // 12 percent over 7,200 seconds
        // It would take 88 more points at this pace: the reset comes first.
        Assert.Null(rate.ProjectedExhaustionSeconds);
    }

    [Fact(DisplayName = "Too little of the window has passed for its average to be a pace")]
    public void too_little_of_the_window_has_passed_for_its_average_to_be_a_pace()
    {
        // Two sightings a hundred seconds apart are too short a span to fit,
        // and the window is only a hundredth into its ten hours.
        long start = T0 - 100;
        var points = new List<QuotaSnapshot>
        {
            Point(T0 - 100, 0, startedAt: start, resetAt: T0 + 35_400),
            Point(T0, 10, startedAt: start, resetAt: T0 + 35_400),
        };
        var outcome = BurnRateEstimator.Estimate(points, T0);
        Assert.Equal(BurnRateGap.NotEnoughData, outcome.Gap);
    }

    [Fact(DisplayName = "A rate below idle is still a rate, and nothing is projected from it")]
    public void a_rate_below_idle_is_still_a_rate_and_nothing_is_projected_from_it()
    {
        var points = new List<QuotaSnapshot>
        {
            Point(T0 - 1_800, 20.0),
            Point(T0, 20.01),
        };
        var outcome = BurnRateEstimator.Estimate(points, T0);

        var rate = outcome.Rate!;
        Assert.True(outcome.IsRate);
        Assert.Equal(BurnRateBasis.Recent, rate.Basis);
        Assert.True(rate.PercentPerHour < BurnRateEstimator.IdleRate);
        Assert.Null(rate.ProjectedExhaustionSeconds);
    }

    [Fact(DisplayName = "A window that would outlast its reset is not projected to run out")]
    public void a_window_that_would_outlast_its_reset_is_not_projected_to_run_out()
    {
        var points = new List<QuotaSnapshot>
        {
            Point(T0 - 1_800, 90),
            Point(T0, 93, resetAt: T0 + 900),
        };
        var outcome = BurnRateEstimator.Estimate(points, T0);

        var rate = outcome.Rate!;
        Assert.True(outcome.IsRate);
        Assert.Equal(6.0, rate.PercentPerHour, 9);
        // Seven points remain, but the window resets in fifteen minutes.
        Assert.Null(rate.ProjectedExhaustionSeconds);
    }

    [Fact(DisplayName = "A window with no reset time still projects, without a lead")]
    public void a_window_with_no_reset_time_still_projects_without_a_lead()
    {
        var points = new List<QuotaSnapshot>
        {
            Point(T0 - 1_800, 10),
            Point(T0, 40),
        };
        var outcome = BurnRateEstimator.Estimate(points, T0);

        var rate = outcome.Rate!;
        Assert.True(outcome.IsRate);
        Assert.Equal(60.0, rate.PercentPerHour, 9);
        // Sixty points remain at sixty an hour: one hour out.
        Assert.Equal(T0 + 3_600, rate.ProjectedExhaustionSeconds);
        Assert.Null(rate.ExhaustionLead); // no reset time to lead
    }
}
