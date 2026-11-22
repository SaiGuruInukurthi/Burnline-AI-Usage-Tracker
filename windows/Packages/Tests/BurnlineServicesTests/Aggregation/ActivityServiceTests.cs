//
//  ActivityServiceTests.cs
//  Burnline (Windows port)
//
//  Copyright (C) 2026 Challapalli Harshavardhan Reddy
//  Licensed under the GNU Affero General Public License v3. See LICENSE and NOTICE.
//

using BurnlineCore.Models;
using BurnlineCore.Providers;
using BurnlineCore.Time;
using BurnlineCore.Usage;
using BurnlineServices.Aggregation;
using BurnlineStore.Database;
using BurnlineStore.Ingestion;
using Microsoft.Extensions.Time.Testing;
using Xunit;

namespace BurnlineServicesTests.Aggregation;

public class ActivityServiceTests : IDisposable
{
    private readonly TestDirectory scratch = new();
    // Sunday 23 November 2026, noon UTC.
    private readonly FakeTimeProvider clock =
        new(new DateTimeOffset(2026, 11, 23, 12, 0, 0, TimeSpan.Zero));

    public void Dispose() => scratch.Dispose();

    private static long Midnight(int year, int month, int day) =>
        new DateTimeOffset(year, month, day, 0, 0, 0, TimeSpan.Zero).ToUnixTimeSeconds();

    private static IncomingUsage Record(
        string id, string session, long at,
        string provider = ProviderKeys.Codex) =>
        new(id, session, null, "gpt-5.1-codex", at,
            new TokenCounts(input: 1_000, output: 100),
            null, "codex_jsonl", "rollout.jsonl", "1", at);

    private (BurnlineDatabase, ActivityService) Open()
    {
        var database = BurnlineDatabase.Open(Path.Combine(scratch.Root, "burnline.sqlite"), clock);
        var calendar = new LocalCalendar(TimeZoneInfo.Utc);
        var aggregation = new AggregationService(database, calendar, clock);
        return (database, new ActivityService(database, aggregation, calendar, clock));
    }

    /// <summary>The four-day fixture: three of the days on one session each,
    /// the first on two, and today waiting on a single event.</summary>
    private List<IncomingUsage> FourDaysAndWaitingToday()
    {
        var day = new DateTime(2026, 11, 19);
        var days = new List<IncomingUsage>();
        for (var offset = 0; offset < 4; offset++)
            days.AddRange(offset == 0
                ? CountedDay(day, "s-a", "s-b")
                : CountedDay(day.AddDays(offset), $"s-{offset}"));
        days.Add(Record("today", "today", clock.GetUtcNow().ToUnixTimeSeconds() - 60));
        return days;
    }

    /// <summary>Four events in four different quarter hours of the day, the
    /// first two on one session and the rest on a second when given.</summary>
    private static IEnumerable<IncomingUsage> CountedDay(DateTime day, string first, string? second = null) =>
        Enumerable.Range(0, 4).Select(index => Record(
            $"{day:yyyyMMdd}-{index}", index < 2 || second is null ? first : second,
            new DateTimeOffset(day, TimeSpan.Zero).ToUnixTimeSeconds() + index * 900));

    [Fact]
    public void EveryTrackedDayAppearsOldestFirstEndingToday()
    {
        var (database, activity) = Open();
        database.Ingestion.Ingest([.. FourDaysAndWaitingToday()], [], ProviderKeys.Codex);

        var snapshot = activity.Snapshot();

        // Four full days and today, oldest first, no gaps.
        Assert.Equal(5, snapshot.Days.Count);
        Assert.Equal(new DateOnly(2026, 11, 19), snapshot.Days[0].Day.Date);
        Assert.Equal(new DateOnly(2026, 11, 22), snapshot.Days[^2].Day.Date);
        Assert.Equal(new DateOnly(2026, 11, 23), snapshot.Days[^1].Day.Date);
        // The first day used two sessions; every other day one.
        Assert.Equal(2, snapshot.Days[0].Sessions);
        Assert.Equal(1, snapshot.Days[1].Sessions);
        // Each counted day holds four quarter hours; today has one so far.
        Assert.Equal(4, snapshot.Days[0].ActiveQuarterHours);
        Assert.Equal(1, snapshot.Days[^1].ActiveQuarterHours);
        // The days carry their providers' totals.
        Assert.Equal(4L, snapshot.Days[0].Totals.Events);
        Assert.Equal(4L, snapshot.Days[0].Providers[ProviderKeys.Codex].Events);
    }

    [Fact]
    public void TheStreakStandsOnYesterdayWhileTodayWaits()
    {
        var (database, activity) = Open();
        database.Ingestion.Ingest([.. FourDaysAndWaitingToday()], [], ProviderKeys.Codex);

        var snapshot = activity.Snapshot();

        Assert.Equal(4, snapshot.Streaks.Current);
        Assert.False(snapshot.Streaks.TodayCounts);
        Assert.Equal(1, snapshot.Streaks.TodayQuarterHours);
        Assert.Equal(4, snapshot.Streaks.TodayRequired);
        Assert.Equal(4, snapshot.Streaks.Longest);
        Assert.NotNull(snapshot.Streaks.Best);
        Assert.Equal(new DateOnly(2026, 11, 22), snapshot.Streaks.Best!.End.Date);
    }

    [Fact]
    public void TheLifetimeSumsEveryDayExactly()
    {
        var (database, activity) = Open();
        database.Ingestion.Ingest([.. FourDaysAndWaitingToday()], [], ProviderKeys.Codex);

        var snapshot = activity.Snapshot();

        // Four counted days of four events and today's one: 17 events.
        Assert.Equal(17L, snapshot.Lifetime.Events);
        Assert.Equal(17_000L, snapshot.Lifetime.Tokens.Input);
        Assert.Equal(1_700L, snapshot.Lifetime.Tokens.Output);
    }

    [Fact]
    public void ADayWithTwoProvidersCarriesBoth()
    {
        var (database, activity) = Open();
        var at = Midnight(2026, 11, 22) + 60;
        database.Ingestion.Ingest(
            [Record("c1", "sc", at)], [], ProviderKeys.Codex);
        database.Ingestion.Ingest(
            [Record("a1", "sa", at + 1)], [], ProviderKeys.ClaudeCode);

        var snapshot = activity.Snapshot();

        // The tracked span ends with today's close, so an empty today rides
        // along: the day with the events is the one to read.
        var day = Assert.Single(snapshot.Days, each => each.Totals.Events == 2);
        Assert.Equal(1L, day.Providers[ProviderKeys.Codex].Events);
        Assert.Equal(1L, day.Providers[ProviderKeys.ClaudeCode].Events);
        Assert.Equal(2L, snapshot.Lifetime.Events);
    }

    [Fact]
    public void AStoreWithNothingYetAnswersEmpty()
    {
        var (_, activity) = Open();

        var snapshot = activity.Snapshot();

        Assert.Empty(snapshot.Days);
        Assert.Equal(0L, snapshot.Lifetime.Events);
        Assert.Equal(0, snapshot.Streaks.Current);
    }
}
