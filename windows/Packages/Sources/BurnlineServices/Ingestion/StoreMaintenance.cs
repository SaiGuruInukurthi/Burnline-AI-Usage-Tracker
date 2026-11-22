//
//  StoreMaintenance.cs
//  Burnline (Windows port)
//
//  Copyright (C) 2026 Challapalli Harshavardhan Reddy
//  Licensed under the GNU Affero General Public License v3. See LICENSE and NOTICE.
//

using BurnlineCore.Models;
using BurnlineStore.Compaction;
using BurnlineStore.Database;
using BurnlineStore.Usage;
using Microsoft.Data.Sqlite;

namespace BurnlineServices.Ingestion;

/// <summary>
/// Keeps the database small and its query plans current: a maintenance pass a
/// day, deleting history outside the history span, compacting history older
/// than the detail window, and the store's own upkeep. Each step is a short
/// transaction, so it never holds up a sync for long.
/// </summary>
public sealed class StoreMaintenance
{
    public static readonly TimeSpan Interval = TimeSpan.FromSeconds(86_400);

    private readonly BurnlineDatabase database;
    private readonly TimeProvider clock;
    private readonly object settingLock = new();
    private DetailRetention retention;
    private HistoryRetention history;

    public StoreMaintenance(BurnlineDatabase database, DetailRetention retention, HistoryRetention history,
                            TimeProvider clock)
    {
        this.database = database;
        this.retention = retention;
        this.history = history;
        this.clock = clock;
    }

    /// <summary>The detail window now. Settings can change it while the app
    /// runs.</summary>
    public DetailRetention Retention
    {
        get
        {
            lock (settingLock)
                return retention;
        }
    }

    public HistoryRetention History
    {
        get
        {
            lock (settingLock)
                return history;
        }
    }

    /// <summary>Takes a new detail window, compacting at once if it shrank,
    /// rather than at the next daily pass.</summary>
    public void ChangeTo(DetailRetention value)
    {
        long? previous;
        lock (settingLock)
        {
            previous = retention.WindowSeconds();
            retention = value;
        }
        var window = value.WindowSeconds();
        if (window is null)
            return;
        if (previous is null || window < previous)
            Pass();
    }

    /// <summary>Takes a new history span, deleting at once what falls outside
    /// it if it shrank.</summary>
    public void ChangeHistory(HistoryRetention value)
    {
        long? previous;
        lock (settingLock)
        {
            previous = history.WindowSeconds();
            history = value;
        }
        var window = value.WindowSeconds();
        if (window is null)
            return;
        if (previous is null || window < previous)
            Pass();
    }

    /// <summary>Runs now and then every <see cref="Interval"/> until the
    /// sleeper's task is cancelled. A failed pass, such as on a full disk, is
    /// retried at the next.</summary>
    public async Task RunAsync(CancellationToken cancellation, Func<TimeSpan, CancellationToken, Task>? sleeper = null)
    {
        sleeper ??= (delay, token) => Task.Delay(delay, token);
        try
        {
            while (true)
            {
                Pass();
                await sleeper(Interval, cancellation);
            }
        }
        catch (OperationCanceledException)
        {
        }
    }

    /// <summary>One maintenance pass. Every step is best-effort: a failure,
    /// such as a full disk, is retried at the next pass rather than taken
    /// down the app.</summary>
    public void Pass()
    {
        long? historyWindow;
        long? retentionWindow;
        lock (settingLock)
        {
            historyWindow = history.WindowSeconds();
            retentionWindow = retention.WindowSeconds();
        }
        var now = clock.GetUtcNow().ToUnixTimeSeconds();

        if (historyWindow is long span)
            Try(() => database.DeleteEventsBefore(now - span));
        if (retentionWindow is long window)
            Try(() => new Compactor(database).Compact(now - window));
        Try(() => database.Maintenance.Run());
    }

    /// <summary>For the app's quit: fast, and skipped on failure.</summary>
    public void AtQuit() => database.Maintenance.AtQuit();

    private static void Try(Action step)
    {
        try
        {
            step();
        }
        catch (Exception error) when (error is SqliteException or StoreException or IOException or OverflowException)
        {
            // A failed pass, such as on a full disk, is retried at the next
            // one rather than taken down the app.
        }
    }
}
