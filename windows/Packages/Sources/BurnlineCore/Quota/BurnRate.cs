//
//  BurnRate.cs
//  Burnline (Windows port)
//
//  Copyright (C) 2026 Challapalli Harshavardhan Reddy
//  Licensed under the GNU Affero General Public License v3. See LICENSE and NOTICE.
//

namespace BurnlineCore.Quota;

public enum BurnRateBasis
{
    /// <summary>The last BurnRateEstimator.LookbackSeconds of readings: usage now.</summary>
    Recent,
    /// <summary>The whole window so far, used while recent usage is idle, so
    /// a pause does not hide a window that is on course to run out.</summary>
    Window,
}

/// <summary>
/// How fast one quota window is being used, and when it would run out at
/// that pace. A projection, never a guarantee.
/// </summary>
public sealed record BurnRate(
    double PercentPerHour,
    BurnRateBasis Basis,
    double PercentUsed,
    long ObservedAtSeconds,
    long? ResetAtSeconds,
    long? ProjectedExhaustionSeconds)
{
    /// <summary>
    /// How long before the reset the window runs out at this rate. Null
    /// unless it is projected to run out first.
    /// </summary>
    public long? ExhaustionLead =>
        ProjectedExhaustionSeconds is long exhaustion && ResetAtSeconds is long reset
            ? reset - exhaustion
            : null;
}

/// <summary>Why no rate is shown. The interface says so rather than forcing a number.</summary>
public enum BurnRateGap
{
    /// <summary>The newest figure is too old to describe the present.</summary>
    Stale,
    /// <summary>Too little of the current window has been observed.</summary>
    NotEnoughData,
}

/// <summary>Either a rate or why there is none.</summary>
public sealed record BurnRateOutcome(BurnRate? Rate, BurnRateGap Gap)
{
    public static BurnRateOutcome Success(BurnRate rate) => new(rate, default);
    public static BurnRateOutcome Failure(BurnRateGap gap) => new(null, gap);

    public bool IsRate => Rate is not null;
}

/// <summary>
/// Estimates a window's burn rate from its recent snapshots.
///
/// 1. Keep the current window only: points before a new window start, or
///    before an unexplained drop in usage, belong to a window that ended. A
///    banked reset's 94%-to-0% drop is therefore never averaged across.
/// 2. Keep the last LookbackSeconds of it.
/// 3. Fit a line by least squares, each point weighted by its age with a
///    half-life of HalfLifeSeconds, so one short burst moves the rate
///    without dominating it.
/// 4. While that rate is idle, or there is too little of it to fit, take
///    the window's average instead: what it has used over the time since it
///    started, once WindowMinimumShare of it has passed.
/// 5. Extrapolate to 100% and compare with the reset time.
/// </summary>
public static class BurnRateEstimator
{
    public const long LookbackSeconds = 60 * 60;
    public const double HalfLifeSeconds = 20 * 60;
    /// <summary>The least span of observations a rate is drawn from.</summary>
    public const long MinimumSpanSeconds = 10 * 60;
    /// <summary>A fall smaller than this is provider rounding, not a new window.</summary>
    public const double DropTolerancePercent = 2.0;
    /// <summary>Below this, usage is treated as idle and nothing is projected.</summary>
    public const double IdleRate = 0.1;
    /// <summary>How far ahead a window with no known reset time is projected.</summary>
    public const long HorizonSeconds = 31 * 86_400;
    /// <summary>
    /// The share of a window that must have passed before its average is a
    /// pace: a few minutes in, one burst would read as a runaway.
    /// </summary>
    public const double WindowMinimumShare = 0.1;

    /// <summary>
    /// The rate for one window's snapshots in any order; the newest is
    /// taken as the present figure.
    /// </summary>
    public static BurnRateOutcome Estimate(IReadOnlyList<QuotaSnapshot> points, long now)
    {
        var sorted = points
            .Where(point => point.PercentageUsed is not null)
            .OrderBy(point => point.ObservedAtSeconds)
            .ToList();
        if (sorted.Count == 0 || sorted[^1].PercentageUsed is not double latestPercent)
            return BurnRateOutcome.Failure(BurnRateGap.NotEnoughData);
        var latest = sorted[^1];
        if (now - latest.ObservedAtSeconds > ProviderQuotaState.StaleAfterSeconds)
            return BurnRateOutcome.Failure(BurnRateGap.Stale);

        double? recent = RecentRate(sorted, latestPercent);
        if (recent is double recentValue && recentValue >= IdleRate)
            return BurnRateOutcome.Success(Project(recentValue, BurnRateBasis.Recent, latest, latestPercent));
        if (WindowAverage(latest, latestPercent) is double average && average >= IdleRate)
            return BurnRateOutcome.Success(Project(average, BurnRateBasis.Window, latest, latestPercent));
        if (recent is null)
            return BurnRateOutcome.Failure(BurnRateGap.NotEnoughData);
        return BurnRateOutcome.Success(Project(recent.Value, BurnRateBasis.Recent, latest, latestPercent));
    }

    /// <summary>
    /// Percentage points an hour over the last LookbackSeconds of the
    /// current window, or null when too little of it was observed.
    /// </summary>
    private static double? RecentRate(List<QuotaSnapshot> sorted, double latestPercent)
    {
        var latest = sorted[^1];
        var window = new List<QuotaSnapshot> { latest };
        for (int index = sorted.Count - 2; index >= 0; index--)
        {
            var point = sorted[index];
            if (latest.ObservedAtSeconds - point.ObservedAtSeconds > LookbackSeconds) break;
            var later = window[^1];
            if (point.WindowStartedAtSeconds is long start && later.WindowStartedAtSeconds is long current
                && start != current)
                break;
            if (point.PercentageUsed!.Value > later.PercentageUsed!.Value + DropTolerancePercent) break;
            window.Add(point);
        }
        if (window.Count < 2
            || latest.ObservedAtSeconds - window[^1].ObservedAtSeconds < MinimumSpanSeconds)
            return null;

        // Seconds before the newest point, and their weights.
        double weight = 0, meanT = 0, meanP = 0;
        var samples = new List<(double T, double P, double W)>(window.Count);
        foreach (var point in window)
        {
            double age = latest.ObservedAtSeconds - point.ObservedAtSeconds;
            double w = Math.Pow(2, -age / HalfLifeSeconds);
            samples.Add((-age, point.PercentageUsed!.Value, w));
            weight += w;
            meanT += w * -age;
            meanP += w * point.PercentageUsed!.Value;
        }
        meanT /= weight;
        meanP /= weight;

        double spread = 0, covariance = 0;
        foreach (var (t, p, w) in samples)
        {
            spread += w * (t - meanT) * (t - meanT);
            covariance += w * (t - meanT) * (p - meanP);
        }
        if (spread <= 0) return null;
        return Math.Max(0, covariance / spread * 3_600);
    }

    /// <summary>
    /// Percentage points an hour since the window started, or null when its
    /// start is unknown or too little of it has passed.
    /// </summary>
    private static double? WindowAverage(QuotaSnapshot latest, double latestPercent)
    {
        if (latest.WindowStartedAtSeconds is not long start) return null;
        long elapsed = latest.ObservedAtSeconds - start;
        long least = latest.ResetAtSeconds is long reset
            ? (long)((reset - start) * WindowMinimumShare)
            : MinimumSpanSeconds;
        if (elapsed <= 0 || elapsed < Math.Max(least, MinimumSpanSeconds)) return null;
        return latestPercent / elapsed * 3_600;
    }

    private static BurnRate Project(double rate, BurnRateBasis basis, QuotaSnapshot latest, double percent)
    {
        long? exhaustion = null;
        if (rate >= IdleRate && percent < QuotaThresholds.Exhausted)
        {
            double seconds = (QuotaThresholds.Exhausted - percent) / rate * 3_600;
            long limit = latest.ResetAtSeconds is long reset
                ? reset - latest.ObservedAtSeconds
                : HorizonSeconds;
            if (seconds < limit)
                exhaustion = latest.ObservedAtSeconds + (long)Math.Round(seconds);
        }
        return new BurnRate(rate, basis, percent, latest.ObservedAtSeconds, latest.ResetAtSeconds, exhaustion);
    }
}
