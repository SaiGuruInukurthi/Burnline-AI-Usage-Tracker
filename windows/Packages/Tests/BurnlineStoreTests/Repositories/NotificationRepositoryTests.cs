//
//  NotificationRepositoryTests.cs
//  Burnline (Windows port)
//
//  Copyright (C) 2026 Challapalli Harshavardhan Reddy
//  Licensed under the GNU Affero General Public License v3. See LICENSE and NOTICE.
//

using BurnlineCore.Models;
using BurnlineCore.Providers;
using BurnlineStore.Database;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Time.Testing;
using Xunit;

namespace BurnlineStoreTests.Repositories;

public sealed class NotificationRepositoryTests
{
    private static readonly DateTimeOffset OpenedAt = new(2026, 11, 22, 12, 0, 0, TimeSpan.Zero);
    private const long T0 = 1_795_305_600;

    private static BurnlineDatabase Open(TestDirectory scratch) =>
        BurnlineDatabase.Open(Path.Combine(scratch.Root, "burnline.sqlite"), new FakeTimeProvider(OpenedAt));

    private static void Execute(BurnlineDatabase database, string sql,
        params (string Name, object? Value)[] args)
    {
        database.Write((connection, transaction) =>
        {
            using var command = new SqliteCommand(sql, connection, transaction);
            foreach (var (name, value) in args)
                command.Parameters.AddWithValue(name, value ?? DBNull.Value);
            command.ExecuteNonQuery();
        });
    }

    [Fact]
    public void a_recorded_alert_reads_back_exactly()
    {
        using var scratch = new TestDirectory();
        using var database = Open(scratch);
        var repository = database.Notifications;
        var key = new AlertKey(ProviderKeys.Codex, "codex.weekly", AlertKind.Threshold, 75.0,
            "codex:codex.weekly:1795302000");

        repository.Record(key, T0);
        var fired = repository.Fired(T0 - 1);

        var readBack = Assert.Single(fired);
        Assert.Equal(key, readBack);
    }

    [Fact]
    public void a_spend_alert_with_no_provider_and_no_quota_key_round_trips()
    {
        using var scratch = new TestDirectory();
        using var database = Open(scratch);
        var repository = database.Notifications;
        var key = new AlertKey(null, null, AlertKind.DailySpend, 5_000_000_000.0, "day:2026-11-22");

        repository.Record(key, T0);
        var readBack = Assert.Single(repository.Fired(0));
        Assert.Equal(key, readBack);
    }

    [Fact]
    public void alerts_fired_before_the_memory_window_are_forgotten()
    {
        using var scratch = new TestDirectory();
        using var database = Open(scratch);
        var repository = database.Notifications;
        var key = new AlertKey(ProviderKeys.Codex, "codex.weekly", AlertKind.LimitReached, null,
            "codex:codex.weekly:1795302000");

        repository.Record(key, T0);
        repository.Record(key with { CycleToken = "codex:codex.weekly:1795390000" }, T0 + 100);

        var recent = repository.Fired(T0 + 50);
        var alert = Assert.Single(recent);
        Assert.Equal("codex:codex.weekly:1795390000", alert.CycleToken);
    }

    [Fact]
    public void a_row_this_build_cannot_understand_is_skipped_never_guessed()
    {
        using var scratch = new TestDirectory();
        using var database = Open(scratch);
        var codex = database.ProviderId(ProviderKeys.Codex);

        // A notification kind written by a future build.
        Execute(database,
            "INSERT INTO notification_events (provider_id, quota_key, notification_type, fired_at, cycle_token) " +
            "VALUES ($provider, 'codex.weekly', 'medal_bronze', $firedAt, 'c')",
            ("$provider", codex), ("$firedAt", T0));
        // A cycle token that was never written null-first by this build.
        Execute(database,
            "INSERT INTO notification_events (provider_id, quota_key, notification_type, fired_at, cycle_token) " +
            "VALUES ($provider, 'codex.weekly', 'threshold', $firedAt, NULL)",
            ("$provider", codex), ("$firedAt", T0));

        // A provider that does not exist cannot be written at all: the
        // schema's foreign key refuses it, so the reader's unknown-provider
        // branch stays a defensive one.

        Assert.Empty(database.Notifications.Fired(0));
    }
}
