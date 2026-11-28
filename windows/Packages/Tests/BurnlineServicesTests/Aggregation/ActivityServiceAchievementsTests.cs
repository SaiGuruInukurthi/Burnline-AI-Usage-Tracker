//
//  ActivityServiceAchievementsTests.cs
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

public sealed class ActivityServiceAchievementsTests : IDisposable
{
    private readonly TestDirectory scratch = new();
    // Sunday 23 November 2026, noon UTC.
    private readonly FakeTimeProvider clock = new(new DateTimeOffset(2026, 11, 23, 12, 0, 0, TimeSpan.Zero));

    private long Now => clock.GetUtcNow().ToUnixTimeSeconds();

    public void Dispose() => scratch.Dispose();

    private (BurnlineDatabase, ActivityService) Open()
    {
        var database = BurnlineDatabase.Open(Path.Combine(scratch.Root, "burnline.sqlite"), clock);
        var calendar = new LocalCalendar(TimeZoneInfo.Utc);
        var aggregation = new AggregationService(database, calendar, clock);
        return (database, new ActivityService(database, aggregation, calendar, clock));
    }

    private static IncomingUsage Record(string id, long at, long input = 1_000) =>
        new(id, "session", null, "gpt-5.1-codex", at,
            new TokenCounts(input: input, output: 100),
            null, "codex_jsonl", "rollout.jsonl", "1", at);

    [Fact(DisplayName = "A store with no history still shows the medals it holds")]
    public void An_empty_store_shows_the_medals_it_holds()
    {
        var (database, activity) = Open();
        database.Achievements.Award(
            [new Achievement(AchievementKind.Streak, "3", null, 3, 100)], createdAt: 100);

        var snapshot = activity.Snapshot();

        Assert.Empty(snapshot.Days);
        Assert.Equal("3", Assert.Single(snapshot.Achievements).Tier);
    }

    [Fact(DisplayName = "Reading the shelf awards whatever the history now meets")]
    public void Reading_the_shelf_awards_what_the_history_meets()
    {
        var (database, activity) = Open();
        database.Ingestion.Ingest([Record("big", Now - 3_600, input: 1_000_000)], [], ProviderKeys.Codex);

        var snapshot = activity.Snapshot();

        var medal = snapshot.Achievements.First(achievement =>
            achievement.Kind == AchievementKind.LifetimeTokens);
        Assert.Equal("1000000", medal.Tier);
        // Dated to the day the history first met it, not to the read.
        Assert.Equal(new LocalCalendar(TimeZoneInfo.Utc).DayContaining(Now - 3_600).StartUtcSeconds,
                     medal.AwardedAt);
        Assert.NotEmpty(snapshot.Catalogue);
    }

    [Fact(DisplayName = "Reading the shelf again changes nothing")]
    public void Reading_the_shelf_again_changes_nothing()
    {
        var (database, activity) = Open();
        database.Ingestion.Ingest([Record("big", Now - 3_600, input: 1_000_000)], [], ProviderKeys.Codex);

        var first = activity.Snapshot();
        var second = activity.Snapshot();

        Assert.Equal(first.Achievements.Count, second.Achievements.Count);
        Assert.Equal(first.Achievements[0], second.Achievements[0]);
    }

    [Fact(DisplayName = "The setup path returns the medals a history already had")]
    public void The_setup_path_returns_the_medals_a_history_had()
    {
        var (database, activity) = Open();
        database.Ingestion.Ingest([Record("big", Now - 3_600, input: 1_000_000)], [], ProviderKeys.Codex);

        var found = activity.Found(sinceCreatedAt: 0);

        Assert.Contains(found, achievement => achievement.Kind == AchievementKind.LifetimeTokens
                                              && achievement.Tier == "1000000");
        Assert.Empty(activity.Found(sinceCreatedAt: clock.GetUtcNow().ToUnixTimeSeconds() + 1));
    }

    [Fact(DisplayName = "The snapshot carries the records the history set")]
    public void The_snapshot_carries_the_records()
    {
        var (database, activity) = Open();
        database.Ingestion.Ingest([Record("big", Now - 3_600, input: 1_000_000)], [], ProviderKeys.Codex);

        var records = activity.Snapshot().Records;

        Assert.NotNull(records);
        Assert.Equal(1_000_100, records!.BiggestDay!.Value);
        Assert.Equal(1, records.MostSessionsInADay!.Value);
    }

    [Fact(DisplayName = "This month's challenge is the one the schedule names")]
    public void This_months_challenge_is_scheduled()
    {
        var (database, activity) = Open();
        database.Ingestion.Ingest([Record("one", Now - 3_600)], [], ProviderKeys.Codex);

        var challenge = activity.Snapshot().Challenge;

        // November 2026 is Showing Up.
        Assert.NotNull(challenge);
        Assert.Equal(MonthlyChallengeKind.ShowingUp, challenge!.Kind);
    }

    [Fact(DisplayName = "A fresh medal is waiting until it is celebrated")]
    public void A_fresh_medal_waits_until_celebrated()
    {
        var (database, activity) = Open();
        database.Ingestion.Ingest([Record("big", Now - 3_600, input: 1_000_000)], [], ProviderKeys.Codex);
        _ = activity.Snapshot();

        var waiting = activity.UncelebratedFresh();
        Assert.Contains(waiting, achievement => achievement.Kind == AchievementKind.LifetimeTokens);

        activity.Celebrate(waiting);
        Assert.Empty(activity.UncelebratedFresh());
    }
}
