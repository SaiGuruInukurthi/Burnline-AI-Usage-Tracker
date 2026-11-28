//
//  AchievementRepositoryTests.cs
//  Burnline (Windows port)
//
//  Copyright (C) 2026 Challapalli Harshavardhan Reddy
//  Licensed under the GNU Affero General Public License v3. See LICENSE and NOTICE.
//

using BurnlineCore.Models;
using BurnlineCore.Providers;
using BurnlineStore.Database;
using Microsoft.Extensions.Time.Testing;
using Xunit;

namespace BurnlineStoreTests.Repositories;

public sealed class AchievementRepositoryTests : IDisposable
{
    private readonly TestDirectory scratch = new();
    private readonly FakeTimeProvider clock = new(new DateTimeOffset(2026, 11, 23, 12, 0, 0, TimeSpan.Zero));

    private BurnlineDatabase Open() =>
        BurnlineDatabase.Open(Path.Combine(scratch.Root, "burnline.sqlite"), clock);

    private static Achievement Medal(AchievementKind kind, string tier, long awardedAt = 100,
                                     string? provider = null) =>
        new(kind, tier, provider, 0, awardedAt);

    public void Dispose() => scratch.Dispose();

    [Fact(DisplayName = "A medal is recorded once, however often it is awarded")]
    public void A_medal_is_recorded_once()
    {
        var database = Open();
        var medals = new[] { Medal(AchievementKind.Streak, "3"), Medal(AchievementKind.Streak, "7") };

        Assert.Equal(2, database.Achievements.Award(medals, createdAt: 200));
        Assert.Equal(0, database.Achievements.Award(medals, createdAt: 201));
        Assert.Equal(2, database.Achievements.All().Count);
    }

    [Fact(DisplayName = "The first batch ever is marked announced without an announcement")]
    public void The_first_batch_is_marked_announced()
    {
        var database = Open();
        database.Achievements.Award([Medal(AchievementKind.Streak, "3")], createdAt: 200);

        var (found, firstEver) = database.Achievements.TakeUnannounced(now: 300);

        Assert.True(firstEver);
        Assert.Single(found);
        var (again, secondFirst) = database.Achievements.TakeUnannounced(now: 301);
        Assert.Empty(again);
        Assert.False(secondFirst);
    }

    [Fact(DisplayName = "Medals found after the first batch announce normally")]
    public void Later_medals_announce_normally()
    {
        var database = Open();
        database.Achievements.Award([Medal(AchievementKind.Streak, "3")], createdAt: 200);
        _ = database.Achievements.TakeUnannounced(now: 300);
        database.Achievements.Award([Medal(AchievementKind.Streak, "7", awardedAt: 400)], createdAt: 401);

        var (found, firstEver) = database.Achievements.TakeUnannounced(now: 500);

        Assert.False(firstEver);
        Assert.Equal("7", Assert.Single(found).Tier);
    }

    [Fact(DisplayName = "A medal whose kind this build does not know is skipped, never guessed")]
    public void An_unknown_kind_is_skipped()
    {
        var database = Open();
        database.Achievements.Award([Medal(AchievementKind.Streak, "3")], createdAt: 200);
        database.Write((connection, transaction) =>
        {
            using var command = new Microsoft.Data.Sqlite.SqliteCommand(
                "INSERT INTO achievements (key, tier, value, awarded_at, created_at) " +
                "VALUES ('from-the-future', '1', 0, 700, 700)", connection, transaction);
            return command.ExecuteNonQuery();
        });

        var all = database.Achievements.All();
        Assert.Single(all);
        var (found, _) = database.Achievements.TakeUnannounced(now: 800);
        Assert.Single(found);
    }

    [Fact(DisplayName = "A first session keeps the provider it belongs to")]
    public void A_first_session_keeps_its_provider()
    {
        var database = Open();
        database.Achievements.Award(
            [Medal(AchievementKind.FirstSession, "codex", provider: ProviderKeys.Codex)], createdAt: 200);

        Assert.Equal(ProviderKeys.Codex, Assert.Single(database.Achievements.All()).Provider);
    }

    [Fact(DisplayName = "Medals read back oldest first, with their figures and dates")]
    public void Medals_read_back_oldest_first()
    {
        var database = Open();
        database.Achievements.Award(
            [new Achievement(AchievementKind.Sessions, "10", null, 10, 300),
             new Achievement(AchievementKind.Sessions, "50", null, 50, 100)], createdAt: 400);

        var all = database.Achievements.All();

        Assert.Equal(["50", "10"], all.Select(achievement => achievement.Tier));
        Assert.Equal(10, all[1].Value);
        Assert.Equal(300, all[1].AwardedAt);
    }

    [Fact(DisplayName = "Celebrating marks only the medals named, once")]
    public void Celebrating_marks_only_the_medals_named()
    {
        var database = Open();
        database.Achievements.Award(
            [Medal(AchievementKind.Streak, "3"), Medal(AchievementKind.Streak, "7")], createdAt: 200);
        var all = database.Achievements.All();

        Assert.Equal(2, database.Achievements.Uncelebrated().Count);
        database.Achievements.Celebrate([all[0]], now: 300);
        Assert.Equal(["7"], database.Achievements.Uncelebrated().Select(a => a.Tier));
        database.Achievements.Celebrate([all[0]], now: 301);
        Assert.Single(database.Achievements.Uncelebrated());
    }

    [Fact(DisplayName = "Medals added since an instant are the ones recorded then")]
    public void Medals_added_since_an_instant()
    {
        var database = Open();
        database.Achievements.Award([Medal(AchievementKind.Streak, "3")], createdAt: 200);
        database.Achievements.Award([Medal(AchievementKind.Streak, "7")], createdAt: 300);

        Assert.Single(database.Achievements.Added(sinceCreatedAt: 250));
        Assert.Empty(database.Achievements.Added(sinceCreatedAt: 301));
        Assert.Equal(2, database.Achievements.Added(sinceCreatedAt: 200).Count);
    }
}
