//
//  NotificationAchievementsTests.cs
//  Burnline (Windows port)
//
//  Copyright (C) 2026 Challapalli Harshavardhan Reddy
//  Licensed under the GNU Affero General Public License v3. See LICENSE and NOTICE.
//

using BurnlineCore.Models;
using BurnlineCore.Providers;
using BurnlineCore.Time;
using BurnlineServices.Notifications;
using BurnlineServicesTests.Ingestion;
using BurnlineStore.Database;
using Microsoft.Extensions.Time.Testing;
using Xunit;

namespace BurnlineServicesTests.Notifications;

public sealed class NotificationAchievementsTests : IDisposable
{
    private readonly TestDirectory scratch = new();
    private readonly FakeTimeProvider clock = new(new DateTimeOffset(2026, 11, 23, 12, 0, 0, TimeSpan.Zero));

    private long Now => clock.GetUtcNow().ToUnixTimeSeconds();

    public void Dispose() => scratch.Dispose();

    private (BurnlineDatabase, NotificationService, RecordingPoster) Open()
    {
        var database = BurnlineDatabase.Open(Path.Combine(scratch.Root, "burnline.sqlite"), clock);
        var poster = new RecordingPoster();
        var service = new NotificationService(
            database, poster, new LocalCalendar(TimeZoneInfo.Utc), clock);
        return (database, service, poster);
    }

    private static Achievement Medal(AchievementKind kind, string tier, long at) =>
        new(kind, tier, null, 0, at);

    [Fact(DisplayName = "The first batch ever announces nothing and stays silent")]
    public async Task The_first_batch_announces_nothing()
    {
        var (database, service, poster) = Open();
        database.Achievements.Award([Medal(AchievementKind.Streak, "3", Now - 100)], createdAt: Now - 100);

        await service.NoteUsageAsync();

        Assert.Empty(poster.Posted);
        // It was marked announced: a later medal is the next news.
        database.Achievements.Award([Medal(AchievementKind.Streak, "7", Now - 90)], createdAt: Now - 90);
        clock.Advance(TimeSpan.FromMinutes(10));
        await service.NoteUsageAsync();
        Assert.Single(poster.Posted);
    }

    [Fact(DisplayName = "A new medal posts with its metal and its shelf")]
    public async Task A_new_medal_posts_with_its_metal_and_shelf()
    {
        var (database, service, poster) = Open();
        database.Achievements.Award([Medal(AchievementKind.Streak, "3", Now - 100)], createdAt: Now - 100);
        await service.NoteUsageAsync();
        clock.Advance(TimeSpan.FromMinutes(10));
        database.Achievements.Award([Medal(AchievementKind.Streak, "7", Now - 90)], createdAt: Now - 90);

        await service.NoteUsageAsync();

        var badge = AchievementBadge.Catalogue(ProviderKeys.All)
            .First(candidate => candidate.Kind == AchievementKind.Streak && candidate.Tier == "7");
        var post = Assert.Single(poster.Posted);
        Assert.Equal($"New medal: {badge.Title}", post.Title);
        Assert.Equal($"{badge.MetalName} · Streaks. Click to see it.", post.Body);
        Assert.StartsWith(NotificationService.AchievementPrefix, post.Identifier);
    }

    [Fact(DisplayName = "Several new medals are counted, and named")]
    public async Task Several_new_medals_are_counted_and_named()
    {
        var (database, service, poster) = Open();
        database.Achievements.Award([Medal(AchievementKind.Streak, "3", Now - 100)], createdAt: Now - 100);
        await service.NoteUsageAsync();
        clock.Advance(TimeSpan.FromMinutes(10));
        database.Achievements.Award(
            [Medal(AchievementKind.Streak, "7", Now - 90), Medal(AchievementKind.Sessions, "10", Now - 80)],
            createdAt: Now - 80);

        await service.NoteUsageAsync();

        var post = Assert.Single(poster.Posted);
        Assert.Equal("2 new medals", post.Title);
        Assert.EndsWith(". Click to see them.", post.Body);
        Assert.Contains(" and ", post.Body);
    }

    [Fact(DisplayName = "Announcements can be turned off without stopping the record")]
    public async Task Announcements_can_be_turned_off()
    {
        var (database, service, poster) = Open();
        service.AchievementsEnabled = false;
        database.Achievements.Award([Medal(AchievementKind.Streak, "3", Now - 100)], createdAt: Now - 100);
        await service.NoteUsageAsync();
        clock.Advance(TimeSpan.FromMinutes(10));
        database.Achievements.Award([Medal(AchievementKind.Streak, "7", Now - 90)], createdAt: Now - 90);

        await service.NoteUsageAsync();

        Assert.Empty(poster.Posted);
        // The medal is still recorded and marked, ready for the shelves.
        Assert.Equal(2, database.Achievements.All().Count);
    }

    [Fact(DisplayName = "A check inside the interval waits for the remainder")]
    public async Task A_check_inside_the_interval_waits()
    {
        var (database, service, poster) = Open();
        database.Achievements.Award([Medal(AchievementKind.Streak, "3", Now - 100)], createdAt: Now - 100);
        await service.NoteUsageAsync();
        clock.Advance(TimeSpan.FromMinutes(10));
        database.Achievements.Award([Medal(AchievementKind.Streak, "7", Now - 90)], createdAt: Now - 90);
        await service.NoteUsageAsync();
        Assert.Single(poster.Posted);

        // A second medal within the interval is not posted at once...
        database.Achievements.Award([Medal(AchievementKind.Streak, "14", Now - 80)], createdAt: Now - 80);
        clock.Advance(TimeSpan.FromSeconds(60));
        await service.NoteUsageAsync();
        Assert.Single(poster.Posted);

        // ...but the scheduled check runs once the interval has passed.
        clock.Advance(TimeSpan.FromSeconds(NotificationService.AchievementIntervalSeconds));
        await Within.BecomesTrue(() => poster.Posted.Count == 2,
            TimeSpan.FromSeconds(10), "the scheduled check announces the medal");
    }

    [Fact(DisplayName = "An announcement names only medals the catalogue holds")]
    public void An_announcement_names_only_known_medals()
    {
        var catalogue = AchievementBadge.Catalogue(ProviderKeys.All);

        Assert.Null(NotificationService.Announcement([], catalogue));
        var one = NotificationService.Announcement(
            [new Achievement(AchievementKind.AlphaTester, "0.1", null, 0, 100)], catalogue);
        Assert.NotNull(one);
        Assert.StartsWith("New medal: ", one!.Value.Title);
    }

    /// <summary>Records what would have been shown.</summary>
    private sealed class RecordingPoster : INotificationPoster
    {
        public List<(string Title, string Body, string Identifier)> Posted { get; } = [];

        public NotificationPermission Permission() => NotificationPermission.Allowed;

        public Task<bool> RequestPermissionAsync() => Task.FromResult(true);

        public Task PostAsync(string title, string body, string identifier)
        {
            Posted.Add((title, body, identifier));
            return Task.CompletedTask;
        }
    }
}
