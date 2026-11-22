//
//  SyncPerformanceTests.cs
//  Burnline (Windows port)
//
//  Copyright (C) 2026 Challapalli Harshavardhan Reddy
//  Licensed under the GNU Affero General Public License v3. See LICENSE and NOTICE.
//

using System.Diagnostics;
using BurnlineServices.Ingestion;
using BurnlineServicesTests.Ingestion;
using BurnlineStore.Compaction;
using BurnlineStore.Database;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Time.Testing;
using Xunit;

namespace BurnlineServicesTests.Performance;

/// <summary>
/// The phase-2 performance gate: an idle sync inside its budget, an insert
/// rate worth reporting, and storage at or under the per-event budget.
/// Opt-in, because timings belong to the machine they are measured on: set
/// <c>BURNLINE_PERF</c> and run a release build, exactly as the Mac's suite
/// does. The measured figures go in the progress ledger, never in a
/// claim.
/// </summary>
public sealed class SyncPerformanceTests : IDisposable
{
    private static readonly DateTimeOffset Now = new(2026, 11, 21, 12, 0, 0, TimeSpan.Zero);

    private readonly TestDirectory scratch = new();
    private readonly TestDirectory home = new();

    private static bool Enabled => Environment.GetEnvironmentVariable("BURNLINE_PERF") is not null;

    [Fact(DisplayName = "An idle sync, every file unchanged, stays inside 100 ms")]
    public void AnIdleSyncStaysInsideItsBudget()
    {
        if (!Enabled)
            return;
        using var database = BurnlineDatabase.Open(Path.Combine(scratch.Root, "burnline.sqlite"),
                                                   new FakeTimeProvider(Now));
        for (var index = 0; index < 50; index++)
            FakeHistoryAdapter.WriteFile(Path.Combine(home.Root, $"f{index:D2}.jsonl"), 20,
                                          1_700_000_010 + index * 100);
        var actor = new IngestionActor(database, new FakeTimeProvider(Now));
        var adapter = new FakeHistoryAdapter(home.Root);
        actor.Sync(adapter);

        var clock = Stopwatch.StartNew();
        var result = actor.Sync(adapter);
        clock.Stop();

        Assert.Equal(50, result.FilesUnchanged);
        Assert.Equal(0, result.EventsWritten);
        Assert.True(clock.ElapsedMilliseconds < 100,
            $"an idle sync of 50 unchanged files took {clock.ElapsedMilliseconds} ms");
    }

    [Fact(DisplayName = "A first import of 100,000 events keeps a worthwhile insert rate")]
    public void AFirstImportKeepsAWorthwhileInsertRate()
    {
        if (!Enabled)
            return;
        using var database = BurnlineDatabase.Open(Path.Combine(scratch.Root, "burnline.sqlite"),
                                                   new FakeTimeProvider(Now));
        var file = Path.Combine(home.Root, "history.jsonl");
        FakeHistoryAdapter.WriteFile(file, 100_000, 1_700_000_010, step: 1);
        var actor = new IngestionActor(database, new FakeTimeProvider(Now));
        var adapter = new FakeHistoryAdapter(home.Root);

        var clock = Stopwatch.StartNew();
        var result = actor.Sync(adapter);
        clock.Stop();

        Assert.Equal(100_000, result.EventsWritten);
        var perSecond = result.EventsWritten / Math.Max(clock.Elapsed.TotalSeconds, 0.001);
        Assert.True(perSecond >= 10_000,
            $"the import rate fell to {perSecond:N0} events/s over {clock.Elapsed.TotalSeconds:N1} s");
    }

    [Fact(DisplayName = "Storage stays at or under 300 bytes per stored event")]
    public void StorageStaysAtOrUnderThePerEventBudget()
    {
        if (!Enabled)
            return;
        using var database = BurnlineDatabase.Open(Path.Combine(scratch.Root, "burnline.sqlite"),
                                                   new FakeTimeProvider(Now));
        var file = Path.Combine(home.Root, "history.jsonl");
        FakeHistoryAdapter.WriteFile(file, 100_000, 1_700_000_010, step: 1);
        var actor = new IngestionActor(database, new FakeTimeProvider(Now));
        var result = actor.Sync(new FakeHistoryAdapter(home.Root));
        Assert.Equal(100_000, result.EventsWritten);

        // The WAL holds the day's writes until a checkpoint; measure the file
        // only once they have landed in it, and return the reclaimed space.
        using (var checkpoint = new SqliteCommand("PRAGMA wal_checkpoint(TRUNCATE)", database.Connection))
            checkpoint.ExecuteNonQuery();
        new Compactor(database).ReclaimSpace();
        using (var checkpoint = new SqliteCommand("PRAGMA wal_checkpoint(TRUNCATE)", database.Connection))
            checkpoint.ExecuteNonQuery();

        var path = Path.Combine(scratch.Root, "burnline.sqlite");
        var bytes = new FileInfo(path).Length;
        var perEvent = bytes / 100_000;
        Assert.True(perEvent <= 300, $"storage reached {perEvent} bytes per event ({bytes:N0} bytes total)");
    }

    public void Dispose()
    {
        scratch.Dispose();
        home.Dispose();
    }
}
