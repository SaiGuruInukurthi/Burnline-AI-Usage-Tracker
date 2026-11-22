//
//  ActivityService.cs
//  Burnline (Windows port)
//
//  Copyright (C) 2026 Challapalli Harshavardhan Reddy
//  Licensed under the GNU Affero General Public License v3. See LICENSE and NOTICE.
//

using BurnlineCore.Models;
using BurnlineCore.Time;
using BurnlineCore.Usage;
using BurnlineStore.Database;
using BurnlineStore.Repositories;

namespace BurnlineServices.Aggregation;

/// <summary>
/// The activity page's figures, read from the rollups so compacted history
/// counts. On the Mac this snapshot also judges and awards the achievements
/// the history has earned; the medal system is phase 5 on Windows, so this
/// build carries the days, streaks and lifetime the activity page and the
/// tray need, and the achievements surface joins when the medals do.
/// </summary>
public sealed record ActivitySnapshot(
    IReadOnlyList<ActivityDay> Days, Streaks Streaks, UsageTotals Lifetime)
{
    public static ActivitySnapshot Empty { get; } = new([], new Streaks([]), UsageTotals.Zero);
}

/// <summary>
/// Every tracked day at once, with what it adds up to: streaks and lifetime
/// totals.
/// </summary>
public sealed class ActivityService(
    BurnlineDatabase database, AggregationService aggregation, LocalCalendar calendar,
    TimeProvider? timeProvider = null)
{
    private readonly TimeProvider clock = timeProvider ?? TimeProvider.System;

    public ActivitySnapshot Snapshot()
    {
        var now = clock.GetUtcNow().ToUnixTimeSeconds();
        var start = aggregation.TrackingStart();
        if (start is null)
            return ActivitySnapshot.Empty;

        var today = calendar.DayContaining(now);
        var series = aggregation.Aggregate(
            new RangePreset.Custom(new TimeWindow(start.Value, today.EndUtcSeconds)),
            BucketWidth.Day, Grouping.Provider);
        var windows = series.Buckets.Select(bucket => bucket.Window).ToArray();
        var sessions = database.Aggregation.SessionCounts(windows);
        var quarterHours = database.Aggregation.ActiveQuarterHours(windows);

        var lifetime = UsageTotals.Zero;
        var days = new List<ActivityDay>(series.Buckets.Count);
        for (var index = 0; index < series.Buckets.Count; index++)
        {
            var bucket = series.Buckets[index];
            var providers = new Dictionary<string, UsageTotals>();
            foreach (var (key, totals) in bucket.Groups)
                if (key is GroupKey.OfProvider(var providerKey))
                    providers[providerKey] = totals;
            days.Add(new ActivityDay(
                calendar.DayContaining(bucket.Window.StartUtcSeconds), bucket.Window, bucket.Total,
                (int)sessions[index], providers, (int)quarterHours[index]));
            try
            {
                lifetime = lifetime.Add(bucket.Total);
            }
            catch (Exception error) when (error is OverflowException or TokenCountException)
            {
                throw new StoreException($"a total overflowed: {error.Message}");
            }
        }
        return new ActivitySnapshot(days, new Streaks(days), lifetime);
    }
}
