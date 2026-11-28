//
//  ActivityService.cs
//  Burnline (Windows port)
//
//  Copyright (C) 2026 Challapalli Harshavardhan Reddy
//  Licensed under the GNU Affero General Public License v3. See LICENSE and NOTICE.
//

using System.Reflection;
using BurnlineCore.Models;
using BurnlineCore.Providers;
using BurnlineCore.Time;
using BurnlineCore.Usage;
using BurnlineStore.Database;

namespace BurnlineServices.Aggregation;

/// <summary>
/// Every tracked day at once, with what it adds up to, and the medals the
/// history has earned: the shelves, the habit ladders' next rungs, the
/// personal records and this month's challenge.
/// </summary>
public sealed record ActivitySnapshot(
    IReadOnlyList<ActivityDay> Days, Streaks Streaks, UsageTotals Lifetime,
    IReadOnlyList<AchievementBadge> Catalogue, IReadOnlyList<Achievement> Achievements,
    IReadOnlyList<AchievementProgress> Progress, PersonalRecords? Records,
    MonthlyChallenge? Challenge, IReadOnlyList<Achievement> Uncelebrated)
{
    public static ActivitySnapshot Empty { get; } =
        new([], new Streaks([]), UsageTotals.Zero, [], [], [], null, null, []);
}

/// <summary>
/// Every tracked day at once, the medals they earn, and the history the
/// achievements engine decides from. A snapshot awards whatever the history
/// now meets, once; reading the shelf again changes nothing.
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
        {
            // With no history there is nothing to earn, but a restored store
            // still has medals: the shelves render from the rows.
            return ActivitySnapshot.Empty with { Achievements = database.Achievements.All() };
        }

        var today = calendar.DayContaining(now);
        var series = aggregation.Aggregate(
            new RangePreset.Custom(new TimeWindow(start.Value, today.EndUtcSeconds)),
            BucketWidth.Day, Grouping.Provider);
        var windows = series.Buckets.Select(bucket => bucket.Window).ToArray();
        var sessions = database.Aggregation.SessionCounts(windows);
        var quarterHours = database.Aggregation.ActiveQuarterHours(windows);
        var projectTokens = database.Aggregation.ProjectTokens(windows);
        var modelCounts = database.Aggregation.ModelCounts(windows);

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

        var history = History(days, projectTokens, modelCounts, now);
        var earned = global::BurnlineCore.Models.Achievements.Earned(history);
        database.Achievements.Award(earned, now);

        var achievements = database.Achievements.All();
        var revealedThrough = days.Count > 0 ? days[0].Day.Date.Year : (int?)null;
        var catalogue = AchievementBadge.Catalogue(ProviderKeys.All, revealedThrough);
        var progress = AchievementProgressExtensions.Next(history, achievements, catalogue);
        var records = new PersonalRecords(history);

        return new ActivitySnapshot(
            days, new Streaks(days), lifetime, catalogue, achievements, progress, records,
            MonthlyChallenge.CurrentOf(history), database.Achievements.Uncelebrated());
    }

    /// <summary>Awards whatever the history now meets, without building the
    /// whole snapshot for a reader: the notification check's entry.</summary>
    public void AwardNow() => _ = Snapshot();

    /// <summary>Awards whatever the history now meets and returns the medals
    /// first recorded since <paramref name="sinceCreatedAt"/>: the setup
    /// path's "what you already had".</summary>
    public IReadOnlyList<Achievement> Found(long sinceCreatedAt)
    {
        _ = Snapshot();
        return database.Achievements.Added(sinceCreatedAt);
    }

    /// <summary>The fresh medals waiting to be shown. A restored medal
    /// older than three days never arrives late; neither does one this
    /// build's catalogue no longer holds.</summary>
    public IReadOnlyList<Achievement> UncelebratedFresh()
    {
        var now = clock.GetUtcNow().ToUnixTimeSeconds();
        var catalogue = AchievementBadge.Catalogue(ProviderKeys.All);
        return database.Achievements.Uncelebrated()
            .Where(achievement => achievement.IsFresh(now)
                                  && catalogue.Any(badge => badge.Matches(achievement)))
            .ToList();
    }

    /// <summary>Marks the medals shown celebrated.</summary>
    public void Celebrate(IReadOnlyList<Achievement> achievements) =>
        database.Achievements.Celebrate(achievements, clock.GetUtcNow().ToUnixTimeSeconds());

    private AchievementHistory History(
        IReadOnlyList<ActivityDay> days,
        IReadOnlyList<IReadOnlyDictionary<long, long>> projectTokens,
        IReadOnlyList<long> modelCounts,
        long now)
    {
        var sessions = database.Sessions.All()
            .Select(session => new AchievementHistory.Session(
                session.StartedAtSeconds, session.EndedAtSeconds, session.Provider))
            .ToList();

        var (models, projects) = database.Aggregation.FirstUses();

        var weekly = new List<AchievementHistory.QuotaCycle>();
        var fiveHour = new List<AchievementHistory.QuotaCycle>();
        foreach (var cycle in database.Quota.Cycles())
        {
            var mapped = new AchievementHistory.QuotaCycle(
                cycle.Provider, cycle.Key, cycle.StartSeconds, cycle.EndSeconds, cycle.Peak,
                cycle.IsConfirmedClosed);
            switch (QuotaWindowKindExtensions.FromQuotaKey(cycle.Key))
            {
                case QuotaWindowKind.FiveHour: fiveHour.Add(mapped); break;
                case QuotaWindowKind.Weekly: weekly.Add(mapped); break;
            }
        }

        return new AchievementHistory(
            days, sessions, models, projects, weekly, fiveHour, projectTokens,
            modelCounts.Select(count => (int)count).ToList(), calendar, now,
            Assembly.GetEntryAssembly()?.GetName().Version?.ToString());
    }
}
