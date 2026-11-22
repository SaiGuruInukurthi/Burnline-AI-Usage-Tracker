//
//  NotificationServiceTests.cs
//  Burnline (Windows port)
//
//  Copyright (C) 2026 Challapalli Harshavardhan Reddy
//  Licensed under the GNU Affero General Public License v3. See LICENSE and NOTICE.
//

using System.Globalization;
using BurnlineCore.Money;
using BurnlineCore.Models;
using BurnlineCore.Providers;
using BurnlineCore.Quota;
using BurnlineCore.Time;
using BurnlineServices.Comparisons;
using BurnlineServices.Notifications;
using BurnlineServices.Quota;
using BurnlineStore.Database;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Time.Testing;
using Xunit;

namespace BurnlineServicesTests.Notifications;

public sealed class NotificationServiceTests
{
    /// <summary>Sunday 22 November 2026, midnight UTC.</summary>
    private const long Now = 1_795_305_600;

    private static readonly DateTimeOffset ClockStart = new(2026, 11, 22, 0, 0, 0, TimeSpan.Zero);
    private static readonly LocalCalendar Calendar = new(TimeZoneInfo.Utc);
    private static readonly CultureInfo Culture = CultureInfo.GetCultureInfo("en-US");

    /// <summary>Records what would have been shown, and scripts what the
    /// system would answer.</summary>
    private sealed class FakePoster(NotificationPermission permission) : INotificationPoster
    {
        public List<(string Title, string Body, string Identifier)> Posts { get; } = [];
        public int PermissionRequests { get; private set; }
        private NotificationPermission permission = permission;

        public NotificationPermission Permission() => permission;

        public Task<bool> RequestPermissionAsync()
        {
            PermissionRequests++;
            permission = NotificationPermission.Allowed;
            return Task.FromResult(true);
        }

        public Task PostAsync(string title, string body, string identifier)
        {
            Posts.Add((title, body, identifier));
            return Task.CompletedTask;
        }
    }

    private static QuotaSnapshot Window(double percent, long? resetAt = null, long? windowStart = null) => new(
        ProviderKeys.Codex, "codex.weekly", "Weekly", QuotaScope.Surface, Now,
        Used: null, Remaining: null, Limit: null, Unit: "percent",
        PercentageUsed: percent, WindowStartedAtSeconds: windowStart, ResetAtSeconds: resetAt,
        Status: QuotaColumns.ForPercent(percent), Source: "app-server");

    private static ProviderQuotaState State(params QuotaSnapshot[] windows) => new(
        ProviderKeys.Codex, "Pro", windows, [], QuotaHealth.Ok, Now,
        new Dictionary<string, BurnRateOutcome>());

    private static QuotaUpdate Update(params QuotaSnapshot[] windows) =>
        new(new Dictionary<string, QuotaSnapshot>(), State(windows), []);

    private static BurnlineDatabase Open(TestDirectory scratch, FakeTimeProvider clock) =>
        BurnlineDatabase.Open(Path.Combine(scratch.Root, "burnline.sqlite"), clock);

    /// <summary>Inserts an event directly: for the milestone and spend tests
    /// the store itself is the fixture. All direct events share one
    /// source-file row.</summary>
    private static void InsertEvent(BurnlineDatabase database, long timestamp, string eventId,
        long input, long output, long? costNanos)
    {
        database.Write((connection, transaction) =>
        {
            using (var file = new SqliteCommand(
                """
                INSERT OR IGNORE INTO source_files (provider_id, source_type, path)
                VALUES ($provider, 'test', 'direct')
                """,
                connection, transaction))
            {
                file.Parameters.AddWithValue("$provider", database.ProviderId(ProviderKeys.Codex));
                file.ExecuteNonQuery();
            }
            using var last = new SqliteCommand(
                "SELECT id FROM source_files WHERE provider_id = $provider AND source_type = 'test' AND path = 'direct'",
                connection, transaction);
            last.Parameters.AddWithValue("$provider", database.ProviderId(ProviderKeys.Codex));
            var fileId = Convert.ToInt64(last.ExecuteScalar());

            using var insert = new SqliteCommand(
                """
                INSERT INTO usage_events (provider_id, timestamp, input_tokens, cached_input_tokens,
                  cache_write_tokens, output_tokens, cost_nanos, cache_savings_nanos,
                  source_file_id, source_event_id, created_at)
                VALUES ($provider, $timestamp, $input, 0, 0, $output, $cost, $savings, $file, $id, $now)
                """,
                connection, transaction);
            insert.Parameters.AddWithValue("$provider", database.ProviderId(ProviderKeys.Codex));
            insert.Parameters.AddWithValue("$timestamp", timestamp);
            insert.Parameters.AddWithValue("$input", input);
            insert.Parameters.AddWithValue("$output", output);
            insert.Parameters.AddWithValue("$cost", (object?)costNanos ?? DBNull.Value);
            insert.Parameters.AddWithValue("$savings", DBNull.Value);
            insert.Parameters.AddWithValue("$file", fileId);
            insert.Parameters.AddWithValue("$id", eventId);
            insert.Parameters.AddWithValue("$now", Now);
            insert.ExecuteNonQuery();
        });
    }

    private static ComparisonCorpus MilestoneCorpus() => new(4,
        [new ComparisonUnit("lit.book", ComparisonUnitKind.Unit, ComparisonMetric.Tokens,
            "the book", null, 100, null, [])],
        [new ComparisonMilestone(150, "Your first 150 tokens: {compare:lit.book}.")]);

    [Fact]
    public async Task a_crossing_quota_alert_is_posted_once_and_recorded()
    {
        using var scratch = new TestDirectory();
        var clock = new FakeTimeProvider(ClockStart);
        using var database = Open(scratch, clock);
        var poster = new FakePoster(NotificationPermission.Allowed);
        var service = new NotificationService(database, poster, Calendar, clock, culture: Culture);

        var window = Window(76, resetAt: Now + 172_800, windowStart: Now - 3_600);
        await service.HandleAsync(Update(window));

        var post = Assert.Single(poster.Posts);
        Assert.Equal("Codex weekly usage reached 75%", post.Title);
        Assert.Equal("Resets in 2d.", post.Body);
        Assert.Single(database.Notifications.Fired(0));

        // The same reading again decides nothing new, posted or recorded.
        await service.HandleAsync(Update(window));
        Assert.Single(poster.Posts);
        Assert.Single(database.Notifications.Fired(0));
    }

    [Fact]
    public async Task a_restart_loads_the_record_and_still_does_not_repeat()
    {
        using var scratch = new TestDirectory();
        var clock = new FakeTimeProvider(ClockStart);
        using var database = Open(scratch, clock);
        var first = new FakePoster(NotificationPermission.Allowed);
        var window = Window(76, resetAt: Now + 172_800, windowStart: Now - 3_600);
        var service = new NotificationService(database, first, Calendar, clock, culture: Culture);
        await service.HandleAsync(Update(window));

        var second = new FakePoster(NotificationPermission.Allowed);
        var restarted = new NotificationService(database, second, Calendar, clock, culture: Culture);
        await restarted.HandleAsync(Update(window));
        Assert.Empty(second.Posts);
    }

    [Fact]
    public async Task denied_permission_degrades_to_silence_without_a_backlog()
    {
        using var scratch = new TestDirectory();
        var clock = new FakeTimeProvider(ClockStart);
        using var database = Open(scratch, clock);
        var poster = new FakePoster(NotificationPermission.Denied);
        var service = new NotificationService(database, poster, Calendar, clock, culture: Culture);

        var window = Window(76, resetAt: Now + 172_800, windowStart: Now - 3_600);
        await service.HandleAsync(Update(window));

        // Decided and recorded, so it will never repeat once permission is
        // granted; just not shown.
        Assert.Empty(poster.Posts);
        Assert.Equal(0, poster.PermissionRequests);
        Assert.Single(database.Notifications.Fired(0));
    }

    [Fact]
    public async Task an_undetermined_permission_is_asked_for_by_the_first_alert()
    {
        using var scratch = new TestDirectory();
        var clock = new FakeTimeProvider(ClockStart);
        using var database = Open(scratch, clock);
        var poster = new FakePoster(NotificationPermission.NotDetermined);
        var service = new NotificationService(database, poster, Calendar, clock, culture: Culture);

        var window = Window(76, resetAt: Now + 172_800, windowStart: Now - 3_600);
        await service.HandleAsync(Update(window));

        Assert.Equal(1, poster.PermissionRequests);
        Assert.Single(poster.Posts);
    }

    [Fact]
    public async Task a_read_crossing_every_threshold_records_three_and_shows_one()
    {
        using var scratch = new TestDirectory();
        var clock = new FakeTimeProvider(ClockStart);
        using var database = Open(scratch, clock);
        var poster = new FakePoster(NotificationPermission.Allowed);
        var service = new NotificationService(database, poster, Calendar, clock, culture: Culture);

        var window = Window(100, resetAt: Now + 172_800, windowStart: Now - 3_600);
        await service.HandleAsync(Update(window));

        var post = Assert.Single(poster.Posts);
        Assert.Equal("Codex usage limit reached", post.Title);
        Assert.Equal("Your weekly window is expected to reset on Tue 12:00 AM.", post.Body);
        // 75 and 90 were decided silently so the limit could speak for them.
        Assert.Equal(3, database.Notifications.Fired(0).Count);
    }

    [Fact]
    public async Task milestones_start_from_what_the_store_already_held()
    {
        using var scratch = new TestDirectory();
        var clock = new FakeTimeProvider(ClockStart);
        using var database = Open(scratch, clock);
        var poster = new FakePoster(NotificationPermission.Allowed);
        var service = new NotificationService(database, poster, Calendar, clock, culture: Culture);

        // History imported before milestones were turned on becomes the
        // baseline: no backfill announcement (EC-U1's sibling rule).
        InsertEvent(database, Now - 86_400, "m1", 60, 40, null);
        service.UseMilestones(MilestoneCorpus());
        await service.NoteUsageAsync();
        Assert.Empty(poster.Posts);

        // Crossing the milestone afterwards announces it, once.
        InsertEvent(database, Now - 43_200, "m2", 60, 40, null);
        await service.NoteUsageAsync();
        var post = Assert.Single(poster.Posts);
        Assert.Equal("Milestone", post.Title);
        Assert.Equal("Your first 150 tokens: a little longer than the book.", post.Body);

        await service.NoteUsageAsync();
        Assert.Single(poster.Posts);
    }

    [Fact]
    public async Task a_fresh_store_with_no_history_sets_its_baseline_quietly()
    {
        using var scratch = new TestDirectory();
        var clock = new FakeTimeProvider(ClockStart);
        using var database = Open(scratch, clock);
        var poster = new FakePoster(NotificationPermission.Allowed);
        var service = new NotificationService(database, poster, Calendar, clock, culture: Culture);

        service.UseMilestones(MilestoneCorpus());
        InsertEvent(database, Now - 43_200, "m1", 100, 100, null);
        await service.NoteUsageAsync();
        // The first import only sets the seen figure.
        Assert.Empty(poster.Posts);
    }

    [Fact]
    public async Task milestones_turned_off_say_nothing()
    {
        using var scratch = new TestDirectory();
        var clock = new FakeTimeProvider(ClockStart);
        using var database = Open(scratch, clock);
        var poster = new FakePoster(NotificationPermission.Allowed);
        var settings = new AlertSettings() with { Milestones = false };
        var service = new NotificationService(database, poster, Calendar, clock, settings, Culture);

        InsertEvent(database, Now - 86_400, "m1", 60, 40, null);
        service.UseMilestones(MilestoneCorpus());
        InsertEvent(database, Now - 43_200, "m2", 60, 40, null);
        await service.NoteUsageAsync();
        Assert.Empty(poster.Posts);
    }

    [Fact]
    public async Task the_days_cost_passing_its_limit_is_announced_once()
    {
        using var scratch = new TestDirectory();
        var clock = new FakeTimeProvider(ClockStart);
        using var database = Open(scratch, clock);
        var poster = new FakePoster(NotificationPermission.Allowed);
        var settings = new AlertSettings() with
        {
            DailySpend = new Nanodollars(5 * Nanodollars.PerDollar),
            WeeklySpend = null,
        };
        var service = new NotificationService(database, poster, Calendar, clock, settings, Culture);

        InsertEvent(database, Now + 100, "s1", 1_000, 200, 6 * Nanodollars.PerDollar);
        await service.NoteUsageAsync();

        var post = Assert.Single(poster.Posts);
        Assert.Equal("Today's equivalent cost passed $5", post.Title);
        Assert.Equal("$6 so far at API prices.", post.Body);

        // More syncs in the same day do not repeat it. Both events fall
        // inside today, which begins at midnight.
        InsertEvent(database, Now + 50, "s2", 1_000, 200, Nanodollars.PerDollar);
        await service.NoteUsageAsync();
        Assert.Single(poster.Posts);
    }

    [Fact]
    public async Task the_weeks_cost_has_its_own_limit()
    {
        using var scratch = new TestDirectory();
        var clock = new FakeTimeProvider(ClockStart);
        using var database = Open(scratch, clock);
        var poster = new FakePoster(NotificationPermission.Allowed);
        var settings = new AlertSettings() with
        {
            DailySpend = null,
            WeeklySpend = new Nanodollars(25 * Nanodollars.PerDollar),
        };
        var service = new NotificationService(database, poster, Calendar, clock, settings, Culture);

        InsertEvent(database, Now + 100, "s1", 1_000, 200, 30 * Nanodollars.PerDollar);
        await service.NoteUsageAsync();

        var post = Assert.Single(poster.Posts);
        Assert.Equal("This week's equivalent cost passed $25", post.Title);
        Assert.Equal("$30 so far at API prices.", post.Body);
    }

    [Fact]
    public async Task spend_alerts_without_limits_say_nothing()
    {
        using var scratch = new TestDirectory();
        var clock = new FakeTimeProvider(ClockStart);
        using var database = Open(scratch, clock);
        var poster = new FakePoster(NotificationPermission.Allowed);
        var service = new NotificationService(database, poster, Calendar, clock, culture: Culture);

        InsertEvent(database, Now + 100, "s1", 1_000, 200, 500 * Nanodollars.PerDollar);
        await service.NoteUsageAsync();
        Assert.Empty(poster.Posts);
    }

    [Fact]
    public async Task the_test_button_posts_when_allowed_and_says_so()
    {
        using var scratch = new TestDirectory();
        var clock = new FakeTimeProvider(ClockStart);
        using var database = Open(scratch, clock);
        var poster = new FakePoster(NotificationPermission.Allowed);
        var service = new NotificationService(database, poster, Calendar, clock, culture: Culture);

        Assert.Equal(NotificationPermission.Allowed, await service.SendTestAsync());
        var post = Assert.Single(poster.Posts);
        Assert.Equal("Burnline notifications are on", post.Title);
        Assert.Equal("Limits, resets and banked resets will appear like this.", post.Body);
        Assert.Equal("burnline.test", post.Identifier);
    }

    [Fact]
    public async Task the_test_button_never_posts_when_denied()
    {
        using var scratch = new TestDirectory();
        var clock = new FakeTimeProvider(ClockStart);
        using var database = Open(scratch, clock);
        var poster = new FakePoster(NotificationPermission.Denied);
        var service = new NotificationService(database, poster, Calendar, clock, culture: Culture);

        Assert.Equal(NotificationPermission.Denied, await service.SendTestAsync());
        Assert.Empty(poster.Posts);
    }

    [Fact]
    public void identifiers_are_stable_and_replace_rather_than_stack()
    {
        var key = new AlertKey(ProviderKeys.Codex, "codex.weekly", AlertKind.Threshold, 75.0,
            "codex:codex.weekly:1795302000");
        Assert.Equal("burnline.codex.codex.weekly.threshold.75.codex:codex.weekly:1795302000",
            NotificationService.Identifier(key));

        var spend = new AlertKey(null, null, AlertKind.DailySpend, 5_000_000_000.0, "day:2026-11-22");
        Assert.Equal("burnline.all.-.daily_spend.5000000000.day:2026-11-22",
            NotificationService.Identifier(spend));

        var plain = new AlertKey(null, null, AlertKind.Milestone, 150.0, "lifetime");
        Assert.Equal("burnline.all.-.milestone.150.lifetime", NotificationService.Identifier(plain));
    }
}
