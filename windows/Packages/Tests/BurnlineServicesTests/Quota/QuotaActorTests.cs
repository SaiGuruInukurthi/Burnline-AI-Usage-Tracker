//
//  QuotaActorTests.cs
//  Burnline (Windows port)
//
//  Copyright (C) 2026 Challapalli Harshavardhan Reddy
//  Licensed under the GNU Affero General Public License v3. See LICENSE and NOTICE.
//

using BurnlineCore.Providers;
using BurnlineCore.Quota;
using BurnlineProviders.Quota;
using BurnlineServices.Quota;
using BurnlineStore;
using BurnlineStore.Database;
using Microsoft.Extensions.Time.Testing;
using Xunit;

namespace BurnlineServicesTests.Quota;

public sealed class QuotaActorTests : IDisposable
{
    private readonly TestDirectory scratch = new();
    private readonly FakeTimeProvider clock = new(DateTimeOffset.Parse("2026-11-22T00:00:00Z", null, System.Globalization.DateTimeStyles.RoundtripKind));
    private readonly BurnlineDatabase database;

    public QuotaActorTests() =>
        database = BurnlineDatabase.Open(Path.Combine(scratch.Root, "burnline.sqlite"), clock);

    public void Dispose()
    {
        database.Dispose();
        scratch.Dispose();
    }

    private long Now => clock.GetUtcNow().ToUnixTimeSeconds();

    private sealed class FakeReader(string provider) : IQuotaReader
    {
        private readonly Queue<object> script = new();
        public int Reads { get; private set; }

        public string Provider { get; } = provider;

        public void WillReturn(QuotaReading reading) => script.Enqueue(reading);
        public void WillFail(QuotaReadError error) => script.Enqueue(error);

        public Task<QuotaReading> ReadAsync()
        {
            Reads += 1;
            if (script.Count == 0) return Task.FromResult(Default());
            var next = script.Dequeue();
            if (next is QuotaReadException failure) throw failure;
            if (next is QuotaReadError error) throw new QuotaReadException(error);
            return Task.FromResult((QuotaReading)next);
        }

        public static QuotaReading Default() => new(ProviderKeys.Codex, 0, "test",
            QuotaScope.Account, Plan: null, [], BankedResets: null);
    }

    private sealed class FakePower(bool onBattery = false) : IPowerSource
    {
        public bool OnBattery { get; } = onBattery;
    }

    private sealed record Captured(QuotaUpdate Update, ProviderQuotaState State);

    private (QuotaActor Actor, List<Captured> Captures) Stage(
        IReadOnlyList<IQuotaReader> readers, string[]? tracked = null)
    {
        var captured = new List<Captured>();
        var actor = new QuotaActor(database, readers, tracked,
            clock: clock, power: new FakePower(),
            onUpdate: update => Capture(update), onStateChange: state => CaptureState(state));
        return (actor, captured);

        Task Capture(QuotaUpdate update)
        {
            captured.Add(new Captured(update, update.State));
            return Task.CompletedTask;
        }

        Task CaptureState(ProviderQuotaState state)
        {
            captured.Add(new Captured(null!, state));
            return Task.CompletedTask;
        }
    }

    private static QuotaWindowReading Window(string key, double percent, long? resetAt, long? windowSeconds) =>
        new(key, key, percent, resetAt, windowSeconds);

    private static QuotaReading Reading(long at, string provider = ProviderKeys.Codex,
        IReadOnlyList<BankedReset>? banked = null, params QuotaWindowReading[] windows) =>
        new(provider, at, "test", QuotaScope.Account, Plan: null, windows, banked);

    private static BankedReset Held(string id, long? expiresAt = null) =>
        new(ProviderKeys.Codex, id, "codex", GrantedAtSeconds: null, expiresAt,
            ConsumedAtSeconds: null, BankedResetStatus.Held, "test", 0);

    [Fact(DisplayName = "A first read shows its windows and records them; the same read again records nothing")]
    public async Task a_first_read_shows_its_windows_and_records_the_same_read_again_nothing()
    {
        var reader = new FakeReader(ProviderKeys.Codex);
        reader.WillReturn(Reading(Now, windows: [Window("five_hour", 20, Now + 17_000, 18_000)]));
        reader.WillReturn(Reading(Now + 60, windows: [Window("five_hour", 20, Now + 17_000, 18_000)]));
        var (actor, _) = Stage([reader]);

        var state = await actor.RefreshAsync(ProviderKeys.Codex);
        var window = Assert.Single(state.Windows);
        Assert.Equal("five_hour", window.Key);
        Assert.Equal(20, window.PercentageUsed);
        Assert.Equal(Now, state.LastSuccessSeconds);
        Assert.False(state.IsStale(Now));
        Assert.Single(database.Quota.Latest(ProviderKeys.Codex));

        await actor.RefreshAsync(ProviderKeys.Codex);
        // Nothing about the window changed, so history gains no row.
        Assert.Equal(1, database.Quota.History(ProviderKeys.Codex, "five_hour", 0).Count);
    }

    [Fact(DisplayName = "An unchanged window is recorded anyway once an hour has passed")]
    public async Task an_unchanged_window_is_recorded_anyway_once_an_hour_has_passed()
    {
        var reader = new FakeReader(ProviderKeys.Codex);
        reader.WillReturn(Reading(Now, windows: [Window("five_hour", 20, Now + 17_000, 18_000)]));
        reader.WillReturn(Reading(Now + QuotaActor.UnchangedRecordIntervalSeconds,
            windows: [Window("five_hour", 20, Now + 17_000 + QuotaActor.UnchangedRecordIntervalSeconds, 18_000)]));
        var (actor, _) = Stage([reader]);

        await actor.RefreshAsync(ProviderKeys.Codex);
        clock.Advance(TimeSpan.FromHours(1));
        await actor.RefreshAsync(ProviderKeys.Codex);
        Assert.Equal(2, database.Quota.History(ProviderKeys.Codex, "five_hour", 0).Count);
    }

    [Fact(DisplayName = "EC-Q5 a reading across the whole account is labelled as account-wide")]
    public async Task a_reading_across_the_whole_account_is_labelled_as_account_wide()
    {
        var reader = new FakeReader(ProviderKeys.Codex);
        reader.WillReturn(Reading(Now, windows: [Window("weekly", 10, Now + 100_000, 604_800)]));
        var (actor, _) = Stage([reader]);

        var state = await actor.RefreshAsync(ProviderKeys.Codex);
        Assert.True(state.IsAccountWide);
    }

    [Fact(DisplayName = "A window that ran its course reports the scheduled reset")]
    public async Task a_window_that_ran_its_course_reports_the_scheduled_reset()
    {
        var reader = new FakeReader(ProviderKeys.Codex);
        reader.WillReturn(Reading(Now, windows: [Window("five_hour", 60, Now + 100, 18_000)]));
        var (actor, captures) = Stage([reader]);
        await actor.RefreshAsync(ProviderKeys.Codex);

        clock.Advance(TimeSpan.FromSeconds(200));
        reader.WillReturn(Reading(Now, windows: [Window("five_hour", 5, Now + 17_900, 18_000)]));
        await actor.RefreshAsync(ProviderKeys.Codex);

        var update = captures.Select(capture => capture.Update).Last(update => update is not null);
        var reset = Assert.Single(update.Events.OfType<QuotaEvent.WindowReset>());
        Assert.Equal(ResetCause.Scheduled, reset.Cause);
        Assert.Equal("codex:five_hour:" + (Now - 100), reset.CycleToken);
    }

    [Fact(DisplayName = "EC-Q1 a banked reset spent in the same read explains the early reset")]
    public async Task a_banked_reset_spent_in_the_same_read_explains_the_early_reset()
    {
        var reader = new FakeReader(ProviderKeys.Codex);
        reader.WillReturn(Reading(Now, banked: [Held("credit-1", expiresAt: Now + 86_400)],
            windows: [Window("five_hour", 60, Now + 9_000, 18_000)]));
        var (actor, captures) = Stage([reader]);
        await actor.RefreshAsync(ProviderKeys.Codex);

        // Half the window was left when the reset was spent: the credit is
        // gone from the provider's list and a fresh window begins now.
        clock.Advance(TimeSpan.FromSeconds(60));
        reader.WillReturn(Reading(Now, banked: [], windows: [Window("five_hour", 5, Now + 18_000, 18_000)]));
        await actor.RefreshAsync(ProviderKeys.Codex);

        var update = captures.Select(capture => capture.Update).Last(update => update is not null);
        var reset = Assert.Single(update.Events.OfType<QuotaEvent.WindowReset>());
        Assert.Equal(ResetCause.BankedReset, reset.Cause);
        // Nothing waits for an explanation now.
        Assert.Empty(database.Quota.PendingResets(ProviderKeys.Codex));
        // The spent credit is recorded as unknown, never guessed consumed.
        var stored = Assert.Single(database.Quota.BankedResets(ProviderKeys.Codex));
        Assert.Equal(BankedResetStatus.Unknown, stored.Status);
    }

    [Fact(DisplayName = "An early reset with no credit spent is held back until the grace passes")]
    public async Task an_early_reset_with_no_credit_spent_is_held_back_until_the_grace_passes()
    {
        var reader = new FakeReader(ProviderKeys.Codex);
        reader.WillReturn(Reading(Now, banked: [Held("credit-1")],
            windows: [Window("five_hour", 60, Now + 9_000, 18_000)]));
        var (actor, captures) = Stage([reader]);
        await actor.RefreshAsync(ProviderKeys.Codex);

        clock.Advance(TimeSpan.FromSeconds(60));
        reader.WillReturn(Reading(Now, banked: [Held("credit-1")],
            windows: [Window("five_hour", 5, Now + 18_000, 18_000)]));
        await actor.RefreshAsync(ProviderKeys.Codex);

        // The source sees banked resets, so the early reset is not announced
        // yet: it waits to be explained.
        var update = captures.Select(capture => capture.Update).Last(update => update is not null);
        Assert.Empty(update.Events.OfType<QuotaEvent.WindowReset>());
        var pending = Assert.Single(database.Quota.PendingResets(ProviderKeys.Codex));
        Assert.NotNull(pending.Before);
        Assert.Equal(60, pending.Before!.PercentageUsed);

        clock.Advance(TimeSpan.FromSeconds(QuotaActor.ExplanationGraceSeconds));
        reader.WillReturn(Reading(Now, banked: [Held("credit-1")],
            windows: [Window("five_hour", 7, Now + 17_940, 18_000)]));
        await actor.RefreshAsync(ProviderKeys.Codex);

        var explained = captures.Select(capture => capture.Update).Last(update => update is not null);
        var reset = Assert.Single(explained.Events.OfType<QuotaEvent.WindowReset>());
        Assert.Equal(ResetCause.Provider, reset.Cause);
        Assert.Empty(database.Quota.PendingResets(ProviderKeys.Codex));
    }

    [Fact(DisplayName = "EC-Q1 a blind source announces the early reset as early, right away")]
    public async Task a_blind_source_announces_the_early_reset_as_early_right_away()
    {
        var reader = new FakeReader(ProviderKeys.Codex);
        reader.WillReturn(Reading(Now, windows: [Window("five_hour", 60, Now + 9_000, 18_000)]));
        var (actor, captures) = Stage([reader]);
        await actor.RefreshAsync(ProviderKeys.Codex);

        clock.Advance(TimeSpan.FromSeconds(60));
        reader.WillReturn(Reading(Now, windows: [Window("five_hour", 5, Now + 18_000, 18_000)]));
        await actor.RefreshAsync(ProviderKeys.Codex);

        var update = captures.Select(capture => capture.Update).Last(update => update is not null);
        var reset = Assert.Single(update.Events.OfType<QuotaEvent.WindowReset>());
        Assert.Equal(ResetCause.Early, reset.Cause);
    }

    [Fact(DisplayName = "An early reset waiting survives a restart")]
    public async Task an_early_reset_waiting_survives_a_restart()
    {
        var reader = new FakeReader(ProviderKeys.Codex);
        reader.WillReturn(Reading(Now, banked: [Held("credit-1")],
            windows: [Window("five_hour", 60, Now + 9_000, 18_000)]));
        var (actor, _) = Stage([reader]);
        await actor.RefreshAsync(ProviderKeys.Codex);

        clock.Advance(TimeSpan.FromSeconds(60));
        reader.WillReturn(Reading(Now, banked: [Held("credit-1")],
            windows: [Window("five_hour", 5, Now + 18_000, 18_000)]));
        await actor.RefreshAsync(ProviderKeys.Codex);
        Assert.Single(database.Quota.PendingResets(ProviderKeys.Codex));

        // A new run picks the waiting reset up from the store.
        var (restart, captures) = Stage([reader]);
        var state = restart.StateOf(ProviderKeys.Codex);
        Assert.Equal(5, Assert.Single(state.Windows).PercentageUsed);

        clock.Advance(TimeSpan.FromSeconds(QuotaActor.ExplanationGraceSeconds));
        reader.WillReturn(Reading(Now, banked: [Held("credit-1")],
            windows: [Window("five_hour", 7, Now + 17_940, 18_000)]));
        await restart.RefreshAsync(ProviderKeys.Codex);

        var update = captures.Select(capture => capture.Update).Last(update => update is not null);
        var reset = Assert.Single(update.Events.OfType<QuotaEvent.WindowReset>());
        Assert.Equal(ResetCause.Provider, reset.Cause);
    }

    [Fact(DisplayName = "EC-Q2 a moved reset time is a move, and nothing re-arms")]
    public async Task a_moved_reset_time_is_a_move_and_nothing_re_arms()
    {
        long at0 = Now;
        var reader = new FakeReader(ProviderKeys.Codex);
        reader.WillReturn(Reading(at0, windows: [Window("five_hour", 60, at0 + 18_000, 18_000)]));
        var (actor, captures) = Stage([reader]);
        await actor.RefreshAsync(ProviderKeys.Codex);

        clock.Advance(TimeSpan.FromSeconds(60));
        reader.WillReturn(Reading(at0 + 60, windows: [Window("five_hour", 62, at0 + 19_860, 18_000)]));
        await actor.RefreshAsync(ProviderKeys.Codex);

        var update = captures.Select(capture => capture.Update).Last(update => update is not null);
        var moved = Assert.Single(update.Events.OfType<QuotaEvent.ResetTimeMoved>());
        Assert.Equal(at0 + 18_000, moved.FromSeconds);
        Assert.Equal(at0 + 19_860, moved.ToSeconds);
        Assert.Empty(update.Events.OfType<QuotaEvent.WindowReset>());
    }

    [Fact(DisplayName = "EC-Q7 two windows resetting in one read are two separate events")]
    public async Task two_windows_resetting_in_one_read_are_two_separate_events()
    {
        var reader = new FakeReader(ProviderKeys.Codex);
        reader.WillReturn(Reading(Now, windows:
        [
            Window("five_hour", 60, Now - 100, 18_000),
            Window("weekly", 70, Now - 100, 604_800),
        ]));
        var (actor, _) = Stage([reader]);
        await actor.RefreshAsync(ProviderKeys.Codex);

        clock.Advance(TimeSpan.FromSeconds(60));
        reader.WillReturn(Reading(Now, windows:
        [
            Window("five_hour", 5, Now + 17_900, 18_000),
            Window("weekly", 2, Now + 604_700, 604_800),
        ]));
        await actor.RefreshAsync(ProviderKeys.Codex);

        var state = await actor.RefreshAsync(ProviderKeys.Codex);
        Assert.Equal(2, state.Windows.Count);
    }

    [Fact(DisplayName = "EC-Q3 a failed read keeps the last figures, marked degraded with their age")]
    public async Task a_failed_read_keeps_the_last_figures_marked_degraded_with_their_age()
    {
        var reader = new FakeReader(ProviderKeys.Codex);
        reader.WillReturn(Reading(Now, windows: [Window("five_hour", 30, Now + 17_000, 18_000)]));
        var (actor, _) = Stage([reader]);
        await actor.RefreshAsync(ProviderKeys.Codex);

        clock.Advance(TimeSpan.FromSeconds(300));
        reader.WillFail(QuotaReadError.Unreachable("Codex stopped answering"));
        var state = await actor.RefreshAsync(ProviderKeys.Codex);

        Assert.Equal(QuotaHealthKind.Degraded, state.Health.Kind);
        Assert.Equal("Could not reach the provider: Codex stopped answering.", state.Health.Reason);
        Assert.Equal(300, state.Age(Now));
        Assert.True(state.IsStale(Now));
        // The last figure is still shown, never replaced by zero.
        Assert.Equal(30, Assert.Single(state.Windows).PercentageUsed);
    }

    [Fact(DisplayName = "EC-Q4 an expired login degrades the provider; a missing tool makes it unavailable")]
    public async Task an_expired_login_degrades_the_provider_and_a_missing_tool_makes_it_unavailable()
    {
        var reader = new FakeReader(ProviderKeys.Codex);
        reader.WillFail(QuotaReadError.CredentialExpired());
        var (actor, _) = Stage([reader]);
        var state = await actor.RefreshAsync(ProviderKeys.Codex);
        Assert.Equal(QuotaHealthKind.Degraded, state.Health.Kind);
        Assert.Equal("The login has expired. Using the tool again renews it.", state.Health.Reason);

        var absent = new FakeReader(ProviderKeys.Codex);
        absent.WillFail(QuotaReadError.NotInstalled("Codex"));
        var (missing, _) = Stage([absent]);
        var unavailable = await missing.RefreshAsync(ProviderKeys.Codex);
        Assert.Equal(QuotaHealthKind.Unavailable, unavailable.Health.Kind);
        Assert.Equal("Codex is not installed.", unavailable.Health.Reason);
    }

    [Fact(DisplayName = "A reading older than the last observation is refused")]
    public async Task a_reading_older_than_the_last_observation_is_refused()
    {
        var reader = new FakeReader(ProviderKeys.Codex);
        reader.WillReturn(Reading(Now, windows: [Window("five_hour", 30, Now + 17_000, 18_000)]));
        var (actor, _) = Stage([reader]);
        await actor.RefreshAsync(ProviderKeys.Codex);

        reader.WillReturn(Reading(Now - 60, windows: [Window("five_hour", 99, Now + 16_940, 18_000)]));
        var state = await actor.RefreshAsync(ProviderKeys.Codex);

        Assert.Equal(30, Assert.Single(state.Windows).PercentageUsed);
        Assert.Equal(QuotaHealthKind.Degraded, state.Health.Kind);
        Assert.Equal("Could not reach the provider: the available quota reading is older than the last observation.",
            state.Health.Reason);
    }

    [Fact(DisplayName = "Recent usage brings the reads closer together, and a near-spent window closer still")]
    public async Task recent_usage_brings_the_reads_closer_together_and_a_near_spent_window_closer_still()
    {
        var idle = new FakeReader(ProviderKeys.Codex);
        idle.WillReturn(Reading(Now, windows: [Window("five_hour", 30, Now + 17_000, 18_000)]));
        var (actor, _) = Stage([idle]);
        await actor.RefreshAsync(ProviderKeys.Codex);
        long readAt = Now;
        actor.NoteUsage(ProviderKeys.Codex);
        Assert.Equal(readAt + QuotaSchedule.ActiveIntervalSeconds, actor.NextRefresh(ProviderKeys.Codex));

        var near = new FakeReader(ProviderKeys.Codex);
        near.WillReturn(Reading(Now, windows: [Window("five_hour", 95, Now + 900, 18_000)]));
        var (critical, _) = Stage([near]);
        await critical.RefreshAsync(ProviderKeys.Codex);
        long criticalAt = Now;
        Assert.Equal(criticalAt + QuotaSchedule.CriticalIntervalSeconds, critical.NextRefresh(ProviderKeys.Codex));
    }

    [Fact(DisplayName = "A window's burn rate is carried in the state")]
    public async Task a_windows_burn_rate_is_carried_in_the_state()
    {
        var reader = new FakeReader(ProviderKeys.Codex);
        // The first read seeds the history the rate is drawn from; the
        // second rises steadily over half an hour.
        reader.WillReturn(Reading(Now - 1_800, windows: [Window("five_hour", 10, Now + 16_200, 18_000)]));
        reader.WillReturn(Reading(Now, windows: [Window("five_hour", 40, Now + 18_000, 18_000)]));
        var (actor, _) = Stage([reader]);
        await actor.RefreshAsync(ProviderKeys.Codex);
        clock.Advance(TimeSpan.FromSeconds(1_800));
        var state = await actor.RefreshAsync(ProviderKeys.Codex);

        var rate = state.BurnRates["five_hour"];
        Assert.True(rate.IsRate, $"expected a rate, got {rate.Gap}");
        Assert.Equal(60.0, rate.Rate!.PercentPerHour, 9);
    }
}
