//
//  ResetDetectionTests.cs
//  Burnline (Windows port)
//
//  Copyright (C) 2026 Challapalli Harshavardhan Reddy
//  Licensed under the GNU Affero General Public License v3. See LICENSE and NOTICE.
//

using BurnlineCore.Providers;
using BurnlineCore.Quota;
using Xunit;

namespace BurnlineCoreTests.Quota;

public sealed class ResetDetectionTests
{
    private const long T0 = 1_795_000_000;

    private static QuotaReading Reading(long at, params QuotaWindowReading[] windows) =>
        new(ProviderKeys.Codex, at, "test", QuotaScope.Account, Plan: null, windows, BankedResets: null);

    private static QuotaWindowReading Window(double percent, long? resetAt, long? windowSeconds = null) =>
        new("five_hour", "5-hour", percent, resetAt, windowSeconds);

    private static QuotaSnapshot Previous(double percent, long resetAt, long? startedAt = null) =>
        new(ProviderKeys.Codex, "five_hour", "5-hour", QuotaScope.Account, T0,
            Used: null, Remaining: null, Limit: null, Unit: "percent", PercentageUsed: percent,
            WindowStartedAtSeconds: startedAt, ResetAtSeconds: resetAt,
            Status: QuotaColumns.ForPercent(percent), Source: "test");

    [Fact(DisplayName = "A first read continues no window and reports no event")]
    public void a_first_read_continues_no_window_and_reports_no_event()
    {
        var reading = Reading(T0, Window(20, T0 + 18_000, 18_000));
        var (snapshot, quotaEvent) = ResetDetector.Snapshot(reading.Windows[0], reading, previous: null);

        Assert.Null(quotaEvent);
        Assert.Equal(T0, snapshot.ObservedAtSeconds);
        Assert.Equal(20, snapshot.PercentageUsed);
        Assert.Equal(T0, snapshot.WindowStartedAtSeconds); // reset minus the window's length
        Assert.Equal("codex:five_hour:" + T0, snapshot.CycleToken);
    }

    [Fact(DisplayName = "EC-Q1 a banked reset fires mid-window: usage fell, the reset time advanced, and the event is early")]
    public void a_banked_reset_fires_mid_window_and_the_event_is_early()
    {
        // Half the window is left, usage falls to near nothing, and the
        // provider hands out a fresh window ending a full length from now.
        long oldReset = T0 + 9_000;
        var reading = Reading(T0, Window(5, T0 + 18_000, 18_000));
        var (snapshot, quotaEvent) = ResetDetector.Snapshot(reading.Windows[0], reading, Previous(60, oldReset));

        var reset = Assert.IsType<QuotaEvent.WindowReset>(quotaEvent);
        Assert.Equal(ResetCause.Early, reset.Cause);
        // The fall was not seen first and the old window was not yet due, so
        // the new window began when the read happened.
        Assert.Equal(T0, snapshot.WindowStartedAtSeconds);
    }

    [Fact(DisplayName = "A window that ran its course reports the scheduled reset")]
    public void a_window_that_ran_its_course_reports_the_scheduled_reset()
    {
        long oldReset = T0 - 100;
        var reading = Reading(T0, Window(5, T0 + 17_900, 18_000));
        var (snapshot, quotaEvent) = ResetDetector.Snapshot(reading.Windows[0], reading, Previous(60, oldReset));

        var reset = Assert.IsType<QuotaEvent.WindowReset>(quotaEvent);
        Assert.Equal(ResetCause.Scheduled, reset.Cause);
        // A scheduled window began when the old one ended.
        Assert.Equal(oldReset, snapshot.WindowStartedAtSeconds);
        Assert.Equal("codex:five_hour:" + oldReset, reset.CycleToken);
    }

    [Fact(DisplayName = "EC-Q2 the reset time moves within one window: nothing reset, only the move is reported")]
    public void the_reset_time_moves_within_one_window_and_only_the_move_is_reported()
    {
        long oldReset = T0 + 18_000;
        var reading = Reading(T0, Window(65, T0 + 19_800, 18_000));
        var (_, quotaEvent) = ResetDetector.Snapshot(reading.Windows[0], reading, Previous(60, oldReset));

        var moved = Assert.IsType<QuotaEvent.ResetTimeMoved>(quotaEvent);
        Assert.Equal(oldReset, moved.FromSeconds);
        Assert.Equal(T0 + 19_800, moved.ToSeconds);
    }

    [Fact(DisplayName = "A reset time that moves backwards is a move, never a reset")]
    public void a_reset_time_that_moves_backwards_is_a_move_never_a_reset()
    {
        long oldReset = T0 + 18_000;
        var reading = Reading(T0, Window(60, T0 + 12_000, 18_000));
        var (_, quotaEvent) = ResetDetector.Snapshot(reading.Windows[0], reading, Previous(60, oldReset));

        var moved = Assert.IsType<QuotaEvent.ResetTimeMoved>(quotaEvent);
        Assert.Equal(T0 + 12_000, moved.ToSeconds);
    }

    [Fact(DisplayName = "A fall of twenty points with the reset time unchanged is a reset")]
    public void a_fall_of_twenty_points_with_the_reset_time_unchanged_is_a_reset()
    {
        long reset = T0 + 18_000;
        var reading = Reading(T0, Window(5, reset, 18_000));
        var (snapshot, quotaEvent) = ResetDetector.Snapshot(reading.Windows[0], reading, Previous(60, reset));

        var windowReset = Assert.IsType<QuotaEvent.WindowReset>(quotaEvent);
        Assert.Equal(ResetCause.Early, windowReset.Cause);
        Assert.Equal(T0, snapshot.WindowStartedAtSeconds);
        Assert.Equal("codex:five_hour:" + T0, windowReset.CycleToken);
    }

    [Fact(DisplayName = "The same fall past the old reset time is the scheduled reset")]
    public void the_same_fall_past_the_old_reset_time_is_the_scheduled_reset()
    {
        long oldReset = T0 - 60;
        var reading = Reading(T0, Window(5, oldReset, 18_000));
        var (_, quotaEvent) = ResetDetector.Snapshot(reading.Windows[0], reading, Previous(60, oldReset));

        var windowReset = Assert.IsType<QuotaEvent.WindowReset>(quotaEvent);
        Assert.Equal(ResetCause.Scheduled, windowReset.Cause);
    }

    [Fact(DisplayName = "A fall inside the tolerance is provider rounding, not a reset")]
    public void a_fall_inside_the_tolerance_is_provider_rounding_not_a_reset()
    {
        long reset = T0 + 18_000;
        var reading = Reading(T0, Window(59, reset, 18_000));
        var (_, quotaEvent) = ResetDetector.Snapshot(reading.Windows[0], reading, Previous(60, reset));

        Assert.Null(quotaEvent);
    }

    [Fact(DisplayName = "A reset time that advances inside the tolerance confirms nothing")]
    public void a_reset_time_that_advances_inside_the_tolerance_confirms_nothing()
    {
        long oldReset = T0 + 18_000;
        var reading = Reading(T0, Window(60, oldReset + ResetDetector.AdvanceToleranceSeconds, 18_000));
        var (_, quotaEvent) = ResetDetector.Snapshot(reading.Windows[0], reading, Previous(60, oldReset));

        Assert.Null(quotaEvent);
    }

    [Fact(DisplayName = "A fall seen first makes the later reset time only a confirmation")]
    public void a_fall_seen_first_makes_the_later_reset_time_only_a_confirmation()
    {
        // The window already restarted at the old reset time: the moved
        // reset time only confirms what the fall began.
        long oldReset = T0 - 100;
        var reading = Reading(T0, Window(5, T0 + 17_900, 18_000));
        var previous = Previous(60, oldReset, startedAt: oldReset);
        var (_, quotaEvent) = ResetDetector.Snapshot(reading.Windows[0], reading, previous);

        Assert.Null(quotaEvent);
    }

    [Fact(DisplayName = "EC-Q6 a vanished banked reset is never guessed consumed")]
    public void a_vanished_banked_reset_is_never_guessed_consumed()
    {
        var stored = new List<BankedReset>
        {
            new(ProviderKeys.Codex, "credit-1", AppliesToQuotaKey: "codex",
                GrantedAtSeconds: null, ExpiresAtSeconds: T0 + 86_400, ConsumedAtSeconds: null,
                BankedResetStatus.Held, "test", T0),
        };
        // The source still sees banked resets, but this one is gone.
        var changes = BankedResetLedger.Reconcile(stored, observed: [], now: T0);

        var only = Assert.Single(changes);
        Assert.Equal(BankedResetStatus.Unknown, only.Status);
        Assert.Equal(T0, only.ObservedAtSeconds);
    }

    [Fact(DisplayName = "A vanished banked reset past its expiry is expired, not consumed")]
    public void a_vanished_banked_reset_past_its_expiry_is_expired_not_consumed()
    {
        var stored = new List<BankedReset>
        {
            new(ProviderKeys.Codex, "credit-1", AppliesToQuotaKey: "codex",
                GrantedAtSeconds: null, ExpiresAtSeconds: T0 - 1, ConsumedAtSeconds: null,
                BankedResetStatus.Held, "test", T0),
        };
        var changes = BankedResetLedger.Reconcile(stored, observed: [], now: T0);

        var only = Assert.Single(changes);
        Assert.Equal(BankedResetStatus.Expired, only.Status);
    }

    [Fact(DisplayName = "A source blind to banked resets changes nothing")]
    public void a_source_blind_to_banked_resets_changes_nothing()
    {
        var stored = new List<BankedReset>
        {
            new(ProviderKeys.Codex, "credit-1", AppliesToQuotaKey: null,
                GrantedAtSeconds: null, ExpiresAtSeconds: T0 + 86_400, ConsumedAtSeconds: null,
                BankedResetStatus.Held, "test", T0),
        };
        Assert.Empty(BankedResetLedger.Reconcile(stored, observed: null, now: T0));
    }

    [Fact(DisplayName = "The provider's word decides: a reset it still lists is held, one it spent is consumed with its own time")]
    public void the_providers_word_decides_held_and_consumed()
    {
        long granted = T0 - 500;
        var stored = new List<BankedReset>
        {
            new(ProviderKeys.Codex, "credit-1", AppliesToQuotaKey: "codex",
                granted, ExpiresAtSeconds: T0 + 86_400, ConsumedAtSeconds: null,
                BankedResetStatus.Held, "test", T0),
        };
        var observed = new List<BankedReset>
        {
            new(ProviderKeys.Codex, "credit-1", AppliesToQuotaKey: "codex",
                GrantedAtSeconds: null, ExpiresAtSeconds: T0 + 86_400, ConsumedAtSeconds: null,
                BankedResetStatus.Consumed, "test", T0 + 10),
        };
        var changes = BankedResetLedger.Reconcile(stored, observed, now: T0 + 10);

        var only = Assert.Single(changes);
        Assert.Equal(BankedResetStatus.Consumed, only.Status);
        Assert.Equal(T0 + 10, only.ConsumedAtSeconds); // first sight of the spend
        Assert.Equal(granted, only.GrantedAtSeconds); // kept from what was known
    }

    [Fact(DisplayName = "A reset the provider reports unchanged is not written again")]
    public void a_reset_the_provider_reports_unchanged_is_not_written_again()
    {
        var stored = new List<BankedReset>
        {
            new(ProviderKeys.Codex, "credit-1", AppliesToQuotaKey: "codex",
                GrantedAtSeconds: T0 - 500, ExpiresAtSeconds: T0 + 86_400, ConsumedAtSeconds: null,
                BankedResetStatus.Held, "test", T0),
        };
        var observed = new List<BankedReset>
        {
            new(ProviderKeys.Codex, "credit-1", AppliesToQuotaKey: "codex",
                GrantedAtSeconds: T0 - 500, ExpiresAtSeconds: T0 + 86_400, ConsumedAtSeconds: null,
                BankedResetStatus.Held, "test", T0 + 10),
        };
        Assert.Empty(BankedResetLedger.Reconcile(stored, observed, now: T0 + 10));
    }

    [Fact(DisplayName = "A newly seen banked reset is a change, and a spent reset keeps its recorded time")]
    public void a_newly_seen_banked_reset_is_a_change()
    {
        var observed = new List<BankedReset>
        {
            new(ProviderKeys.Codex, "credit-new", AppliesToQuotaKey: "codex",
                GrantedAtSeconds: T0 - 100, ExpiresAtSeconds: T0 + 86_400, ConsumedAtSeconds: null,
                BankedResetStatus.Held, "test", T0),
        };
        var only = Assert.Single(BankedResetLedger.Reconcile([], observed, now: T0));
        Assert.Equal("credit-new", only.SourceResetId);
        Assert.Equal(BankedResetStatus.Held, only.Status);
    }

    [Fact(DisplayName = "A banked reset counts down to its expiry only while it is held")]
    public void a_banked_reset_counts_down_to_its_expiry_only_while_it_is_held()
    {
        var held = new BankedReset(ProviderKeys.Codex, "credit-1", AppliesToQuotaKey: null,
            GrantedAtSeconds: null, ExpiresAtSeconds: T0 + 600, ConsumedAtSeconds: null,
            BankedResetStatus.Held, "test", T0);
        var spent = held with { Status = BankedResetStatus.Consumed };

        Assert.Equal(600, held.SecondsUntilExpiry(T0));
        Assert.Equal(0, held.SecondsUntilExpiry(T0 + 60_000)); // past it, but never assumed
        Assert.Null(spent.SecondsUntilExpiry(T0));
    }
}
