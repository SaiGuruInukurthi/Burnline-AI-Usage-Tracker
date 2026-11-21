//
//  QuotaRepositoryTests.cs
//  Burnline (Windows port)
//
//  Copyright (C) 2026 Challapalli Harshavardhan Reddy
//  Licensed under the GNU Affero General Public License v3. See LICENSE and NOTICE.
//

using BurnlineCore.Providers;
using BurnlineCore.Quota;
using BurnlineStore;
using BurnlineStore.Database;
using Microsoft.Extensions.Time.Testing;
using Xunit;

namespace BurnlineStoreTests.Repositories;

public sealed class QuotaRepositoryTests : IDisposable
{
    private readonly TestDirectory scratch = new();
    private readonly FakeTimeProvider clock = new(DateTimeOffset.Parse("2026-11-22T00:00:00Z", null, System.Globalization.DateTimeStyles.RoundtripKind));
    private readonly BurnlineDatabase database;

    public QuotaRepositoryTests() =>
        database = BurnlineDatabase.Open(Path.Combine(scratch.Root, "burnline.sqlite"), clock);

    public void Dispose()
    {
        database.Dispose();
        scratch.Dispose();
    }

    private const long T0 = 1_795_000_000;

    private static QuotaSnapshot Snapshot(long at, string key, double percent,
                                          long? startedAt = null, long? resetAt = null, string? unit = "percent") =>
        new(ProviderKeys.Codex, key, key == "five_hour" ? "5-hour" : key, QuotaScope.Account, at,
            Used: null, Remaining: null, Limit: null, Unit: unit, PercentageUsed: percent,
            WindowStartedAtSeconds: startedAt, ResetAtSeconds: resetAt,
            Status: QuotaColumns.ForPercent(percent), Source: "test");

    [Fact(DisplayName = "An appended snapshot reads back exactly, every column")]
    public void an_appended_snapshot_reads_back_exactly_every_column()
    {
        var snapshot = new QuotaSnapshot(
            ProviderKeys.ClaudeCode, "seven_day", "Weekly", QuotaScope.Surface, T0,
            Used: 12.5, Remaining: 87.5, Limit: 100.0, Unit: "credits", PercentageUsed: 12.5,
            WindowStartedAtSeconds: T0 - 86_400, ResetAtSeconds: T0 + 400_000,
            Status: QuotaStatus.Warning, Source: "claude_usage_endpoint");
        database.Quota.Append(snapshot);

        var read = database.Quota.Latest(ProviderKeys.ClaudeCode, "seven_day");
        Assert.NotNull(read);
        Assert.Equal(snapshot, read);
        Assert.Equal("claude_code:seven_day:" + (T0 - 86_400), read!.CycleToken);
    }

    [Fact(DisplayName = "The latest observation of each quota is read back by key")]
    public void the_latest_observation_of_each_quota_is_read_back_by_key()
    {
        database.Quota.Append(Snapshot(T0, "five_hour", 40));
        database.Quota.Append(Snapshot(T0 + 60, "five_hour", 50));
        database.Quota.Append(Snapshot(T0 + 30, "weekly", 70));

        var latest = database.Quota.Latest(ProviderKeys.Codex);
        Assert.Equal(2, latest.Count);
        var fiveHour = Assert.Single(latest, window => window.Key == "five_hour");
        var weekly = Assert.Single(latest, window => window.Key == "weekly");
        Assert.Equal(50, fiveHour.PercentageUsed);
        Assert.Equal(T0 + 60, fiveHour.ObservedAtSeconds);
        Assert.Equal(70, weekly.PercentageUsed);
    }

    [Fact(DisplayName = "History reads one quota from a point on, oldest first")]
    public void history_reads_one_quota_from_a_point_on_oldest_first()
    {
        database.Quota.Append(Snapshot(T0, "five_hour", 10));
        database.Quota.Append(Snapshot(T0 + 300, "weekly", 99));
        database.Quota.Append(Snapshot(T0 + 600, "five_hour", 20));
        database.Quota.Append(Snapshot(T0 + 900, "five_hour", 30));

        var history = database.Quota.History(ProviderKeys.Codex, "five_hour", T0 + 300);
        Assert.Equal([20, 30], history.Select(point => point.PercentageUsed!.Value).ToList());
        Assert.Equal([T0 + 600, T0 + 900], history.Select(point => point.ObservedAtSeconds).ToList());
    }

    [Fact(DisplayName = "A banked reset upserts on the provider's own id, keeping one row")]
    public void a_banked_reset_upserts_on_the_providers_own_id_keeping_one_row()
    {
        var held = new BankedReset(ProviderKeys.Codex, "credit-1", AppliesToQuotaKey: "codex",
            GrantedAtSeconds: T0 - 500, ExpiresAtSeconds: T0 + 86_400, ConsumedAtSeconds: null,
            BankedResetStatus.Held, "codex_app_server", T0);
        database.Quota.Save(held);
        database.Quota.Save(held with { Status = BankedResetStatus.Consumed, ConsumedAtSeconds = T0 + 60 });

        var resets = database.Quota.BankedResets(ProviderKeys.Codex);
        var only = Assert.Single(resets);
        Assert.Equal(BankedResetStatus.Consumed, only.Status);
        Assert.Equal(T0 + 60, only.ConsumedAtSeconds);
        Assert.Equal(T0 - 500, only.GrantedAtSeconds);
    }

    [Fact(DisplayName = "Banked resets read back soonest expiry first, unknown expiry last")]
    public void banked_resets_read_back_soonest_expiry_first_unknown_expiry_last()
    {
        database.Quota.Save(new BankedReset(ProviderKeys.Codex, "credit-late", null, null, T0 + 2_000, null,
            BankedResetStatus.Held, "test", T0));
        database.Quota.Save(new BankedReset(ProviderKeys.Codex, "credit-never", null, null, null, null,
            BankedResetStatus.Unknown, "test", T0));
        database.Quota.Save(new BankedReset(ProviderKeys.Codex, "credit-soon", null, null, T0 + 1_000, null,
            BankedResetStatus.Held, "test", T0));

        var resets = database.Quota.BankedResets(ProviderKeys.Codex);
        Assert.Equal(["credit-soon", "credit-late", "credit-never"],
            resets.Select(reset => reset.SourceResetId).ToList());
    }

    [Fact(DisplayName = "A pending reset stores the snapshot it follows, and clears on demand")]
    public void a_pending_reset_stores_the_snapshot_it_follows_and_clears_on_demand()
    {
        var before = Snapshot(T0, "five_hour", 94, startedAt: T0 - 900, resetAt: T0 + 17_100);
        database.Quota.Append(before);
        var pending = new PendingQuotaReset(ProviderKeys.Codex, "five_hour",
            "codex:five_hour:" + (T0 + 900), before, T0 + 60);
        database.Quota.SavePending(pending);

        var stored = Assert.Single(database.Quota.PendingResets(ProviderKeys.Codex));
        Assert.Equal("five_hour", stored.Key);
        Assert.Equal(T0 + 60, stored.SeenAtSeconds);
        Assert.NotNull(stored.Before);
        Assert.Equal(before, stored.Before!);

        database.Quota.RemovePending(ProviderKeys.Codex, "five_hour");
        Assert.Empty(database.Quota.PendingResets(ProviderKeys.Codex));
    }

    [Fact(DisplayName = "A pending reset without a before snapshot still stands")]
    public void a_pending_reset_without_a_before_snapshot_still_stands()
    {
        var pending = new PendingQuotaReset(ProviderKeys.Codex, "five_hour",
            "codex:five_hour:" + (T0 + 900), Before: null, T0 + 60);
        database.Quota.SavePending(pending);

        var stored = Assert.Single(database.Quota.PendingResets(ProviderKeys.Codex));
        Assert.Null(stored.Before);
    }

    [Fact(DisplayName = "Cycles read one window per start, ending at its latest reset, and confirm it closed")]
    public void cycles_read_one_window_per_start_ending_at_its_latest_reset_and_confirm_it_closed()
    {
        // One window: begun at T0 - 900, seen to 94 percent, its reset moved
        // once, so the cycle ends at the later reset.
        long start = T0 - 900;
        database.Quota.Append(Snapshot(T0 - 900, "five_hour", 10, startedAt: start, resetAt: T0 + 17_100));
        database.Quota.Append(Snapshot(T0 - 300, "five_hour", 50, startedAt: start, resetAt: T0 + 17_100));
        database.Quota.Append(Snapshot(T0, "five_hour", 94, startedAt: start, resetAt: T0 + 17_700));
        // A later window, begun at the moved reset.
        long later = T0 + 17_700;
        database.Quota.Append(Snapshot(later + 60, "five_hour", 1, startedAt: later, resetAt: later + 18_000));

        var cycles = database.Quota.Cycles()
            .Where(cycle => cycle.Provider == ProviderKeys.Codex && cycle.Key == "five_hour")
            .ToList();
        Assert.Equal(2, cycles.Count);

        var first = cycles[0];
        Assert.Equal(start, first.StartSeconds);
        Assert.Equal(T0 + 17_700, first.EndSeconds);
        Assert.Equal(94, first.Peak);
        Assert.True(first.IsConfirmedClosed); // a later window was seen
        var second = cycles[1];
        Assert.Equal(later, second.StartSeconds);
        Assert.False(second.IsConfirmedClosed);
    }

    [Fact(DisplayName = "A source that reports no window start is told apart by its reset")]
    public void a_source_that_reports_no_window_start_is_told_apart_by_its_reset()
    {
        database.Quota.Append(Snapshot(T0, "five_hour", 10, startedAt: null, resetAt: T0 + 1_000));
        database.Quota.Append(Snapshot(T0 + 300, "five_hour", 20, startedAt: null, resetAt: T0 + 1_000));
        database.Quota.Append(Snapshot(T0 + 600, "five_hour", 5, startedAt: null, resetAt: T0 + 19_000));

        // Two resets are two windows, never one: grouping all of them
        // together would make every week one window.
        var cycles = database.Quota.Cycles();
        Assert.Equal(2, cycles.Count);
        Assert.Equal(T0, cycles[0].StartSeconds);
        Assert.Equal(T0 + 1_000, cycles[0].EndSeconds);
        Assert.Equal(20, cycles[0].Peak);
        Assert.Equal(T0 + 600, cycles[1].StartSeconds);
        Assert.Equal(T0 + 19_000, cycles[1].EndSeconds);
        Assert.Equal(5, cycles[1].Peak);
    }
}
