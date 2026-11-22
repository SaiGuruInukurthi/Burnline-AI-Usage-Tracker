//
//  IngestionActorTests.cs
//  Burnline (Windows port)
//
//  Copyright (C) 2026 Challapalli Harshavardhan Reddy
//  Licensed under the GNU Affero General Public License v3. See LICENSE and NOTICE.
//

using BurnlineCore.Providers;
using BurnlineServices.Ingestion;
using BurnlineStore.Database;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Time.Testing;
using Xunit;

namespace BurnlineServicesTests.Ingestion;

public sealed class IngestionActorTests : IDisposable
{
    private static readonly DateTimeOffset Now = new(2026, 11, 21, 12, 0, 0, TimeSpan.Zero);

    private readonly TestDirectory scratch = new();
    private readonly TestDirectory home = new();

    private BurnlineDatabase Open() =>
        BurnlineDatabase.Open(Path.Combine(scratch.Root, "burnline.sqlite"), new FakeTimeProvider(Now));

    private static long Count(BurnlineDatabase database, string sql) =>
        Convert.ToInt64(database.Read(connection => new SqliteCommand(sql, connection).ExecuteScalar()));

    private static BurnlineStore.Repositories.SourceState? StateOf(BurnlineDatabase database, string file) =>
        database.SourceStates.State("codex", file);

    [Fact(DisplayName = "A first pass reads every file and stores where it stopped")]
    public void AFirstPassReadsEveryFileAndStoresWhereItStopped()
    {
        using var database = Open();
        var first = Path.Combine(home.Root, "a.jsonl");
        var second = Path.Combine(home.Root, "b.jsonl");
        FakeHistoryAdapter.WriteFile(first, 3, 1_700_000_010);
        FakeHistoryAdapter.WriteFile(second, 3, 1_700_000_100, prefix: "f");
        var actor = new IngestionActor(database, new FakeTimeProvider(Now));

        var result = actor.Sync(new FakeHistoryAdapter(home.Root));

        Assert.Equal(ProviderKeys.Codex, result.Provider);
        Assert.Equal(2, result.FilesRead);
        Assert.Equal(0, result.FilesUnchanged);
        Assert.Equal(6, result.LinesRead);
        Assert.Equal(6, result.RecordsParsed);
        Assert.Equal(6, result.EventsWritten);
        Assert.Equal(0, result.Issues);
        Assert.Equal(6, Count(database, "SELECT COUNT(*) FROM usage_events"));

        var state = StateOf(database, first);
        Assert.NotNull(state);
        Assert.True(state!.Inode > 0);
        Assert.Equal(new FileInfo(first).Length, state.FileSize);
        Assert.NotNull(state.LastModifiedNanoseconds);
        Assert.Equal(new FileInfo(first).Length, state.LastOffset);
        Assert.Equal("e2", state.LastEventIdentifier);
        Assert.Equal(Now.ToUnixTimeSeconds(), state.LastScanAtSeconds);
    }

    [Fact(DisplayName = "A second pass with no changes reads nothing and writes nothing")]
    public void ASecondPassWithNoChangesReadsNothingAndWritesNothing()
    {
        using var database = Open();
        var file = Path.Combine(home.Root, "a.jsonl");
        FakeHistoryAdapter.WriteFile(file, 3, 1_700_000_010);
        var actor = new IngestionActor(database, new FakeTimeProvider(Now));
        var adapter = new FakeHistoryAdapter(home.Root);
        actor.Sync(adapter);

        var result = actor.Sync(adapter);

        Assert.Equal(1, result.FilesUnchanged);
        Assert.Equal(0, result.FilesRead);
        Assert.Equal(0, result.EventsWritten);
        Assert.Equal(3, Count(database, "SELECT COUNT(*) FROM usage_events"));
    }

    [Fact(DisplayName = "An appended line is read alone, from where the last pass stopped")]
    public void AnAppendedLineIsReadAloneFromWhereTheLastPassStopped()
    {
        using var database = Open();
        var file = Path.Combine(home.Root, "a.jsonl");
        FakeHistoryAdapter.WriteFile(file, 3, 1_700_000_010);
        var actor = new IngestionActor(database, new FakeTimeProvider(Now));
        var adapter = new FakeHistoryAdapter(home.Root);
        actor.Sync(adapter);
        using (var writer = new StreamWriter(file, append: true))
            writer.WriteLine("e9 1700000400");

        var result = actor.Sync(adapter);

        Assert.Equal(1, result.FilesRead);
        Assert.Equal(1, result.LinesRead);
        Assert.Equal(1, result.RecordsParsed);
        Assert.Equal(1, result.EventsWritten);
        Assert.Equal(4, Count(database, "SELECT COUNT(*) FROM usage_events"));
        Assert.Equal(new FileInfo(file).Length, StateOf(database, file)!.LastOffset);
    }

    [Fact(DisplayName = "A file rewritten in place is read from the start and counts nothing twice")]
    public void AFileRewrittenInPlaceIsReadFromTheStartAndCountsNothingTwice()
    {
        using var database = Open();
        var file = Path.Combine(home.Root, "a.jsonl");
        FakeHistoryAdapter.WriteFile(file, 3, 1_700_000_010);
        var actor = new IngestionActor(database, new FakeTimeProvider(Now));
        var adapter = new FakeHistoryAdapter(home.Root);
        actor.Sync(adapter);
        // Same content, same length: rewritten in place, so the next pass
        // starts over and the uniqueness constraint absorbs the re-read.
        FakeHistoryAdapter.WriteFile(file, 3, 1_700_000_010);
        var touched = new FileInfo(file);
        touched.LastWriteTimeUtc = touched.LastWriteTimeUtc.AddTicks(1);

        var result = actor.Sync(adapter);

        Assert.Equal(1, result.FilesRead);
        Assert.Equal(3, result.LinesRead);
        Assert.Equal(0, result.EventsWritten);
        Assert.Equal(3, Count(database, "SELECT COUNT(*) FROM usage_events"));
    }

    [Fact(DisplayName = "EC-I2 a final line without its newline is left for the next pass")]
    public void AFinalLineWithoutItsNewlineIsLeftForTheNextPass()
    {
        using var database = Open();
        var file = Path.Combine(home.Root, "a.jsonl");
        FakeHistoryAdapter.WriteFile(file, 3, 1_700_000_010);
        var actor = new IngestionActor(database, new FakeTimeProvider(Now));
        var adapter = new FakeHistoryAdapter(home.Root);
        actor.Sync(adapter);
        // A reply still being written: its line has no newline yet.
        using (var writer = new StreamWriter(file, append: true))
            writer.Write("e9 1700000400");

        var first = actor.Sync(adapter);
        Assert.Equal(0, first.EventsWritten);
        // The half-written line is not consumed: the offset stops just past
        // the last complete line, 13 bytes short of the file's end.
        Assert.Equal(new FileInfo(file).Length - 13, StateOf(database, file)!.LastOffset);
        Assert.Equal(3, Count(database, "SELECT COUNT(*) FROM usage_events"));

        // Once the newline lands, the line becomes one whole record.
        using (var writer = new StreamWriter(file, append: true))
            writer.Write("\n");

        var second = actor.Sync(adapter);
        Assert.Equal(1, second.EventsWritten);
        Assert.Equal(1, second.LinesRead);
        Assert.Equal(4, Count(database, "SELECT COUNT(*) FROM usage_events"));
    }

    [Fact(DisplayName = "More than a batch of records still saves one state at the final offset")]
    public void MoreThanABatchOfRecordsStillSavesOneStateAtTheFinalOffset()
    {
        using var database = Open();
        var file = Path.Combine(home.Root, "bulk.jsonl");
        FakeHistoryAdapter.WriteFile(file, IngestionActor.BatchSize + 5, 1_700_000_010, step: 1);
        var actor = new IngestionActor(database, new FakeTimeProvider(Now));

        var result = actor.Sync(new FakeHistoryAdapter(home.Root));

        Assert.Equal(IngestionActor.BatchSize + 5, result.EventsWritten);
        Assert.Equal(new FileInfo(file).Length, StateOf(database, file)!.LastOffset);
        // One state row, one source file, every event stored.
        Assert.Equal(1, Count(database, "SELECT COUNT(*) FROM source_states"));
        Assert.Equal(IngestionActor.BatchSize + 5, Count(database, "SELECT COUNT(*) FROM usage_events"));
        // The rollup cross-check: every event landed in the same bucket.
        Assert.Equal(IngestionActor.BatchSize + 5,
            Count(database, "SELECT SUM(events) FROM usage_rollups"));
    }

    [Fact(DisplayName = "Parser issues travel with the first batch only")]
    public void ParserIssuesTravelWithTheFirstBatchOnly()
    {
        using var database = Open();
        var file = Path.Combine(home.Root, "noisy.jsonl");
        FakeHistoryAdapter.WriteFile(file, IngestionActor.BatchSize + 5, 1_700_000_010, step: 1);
        var parse = (string path, long offset, string? state) =>
        {
            var output = new BurnlineProviders.Adapter.ParseOutput();
            var wrapped = new FakeHistoryAdapter(Path.GetDirectoryName(path)!).Parse(path, offset, state);
            output.LinesRead = wrapped.LinesRead;
            output.EndOffset = wrapped.EndOffset;
            output.EndState = wrapped.EndState;
            output.Records.AddRange(wrapped.Records);
            // One bad line's issue, on a file whose records span batches.
            output.Record("a made-up issue to see where it lands", path, 1);
            return output;
        };
        var actor = new IngestionActor(database, new FakeTimeProvider(Now));

        actor.Sync(new FakeHistoryAdapter(home.Root, parse));

        Assert.Equal(1, Count(database, "SELECT COUNT(*) FROM parser_errors"));
    }

    [Fact(DisplayName = "A file that cannot be read is counted and skipped, not thrown")]
    public void AFileThatCannotBeReadIsCountedAndSkippedNotThrown()
    {
        using var database = Open();
        var good = Path.Combine(home.Root, "a.jsonl");
        FakeHistoryAdapter.WriteFile(good, 3, 1_700_000_010);
        var locked = Path.Combine(home.Root, "b.jsonl");
        FakeHistoryAdapter.WriteFile(locked, 2, 1_700_000_100, prefix: "f");
        var actor = new IngestionActor(database, new FakeTimeProvider(Now));
        var adapter = new FakeHistoryAdapter(home.Root);
        actor.Sync(adapter);

        // A file another process holds exclusively: it is listed, so it is
        // counted as unreadable, and its saved state stays for the next pass.
        using (var hold = new FileStream(locked, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            var result = actor.Sync(adapter);

            Assert.Equal(1, result.UnreadableFiles);
            Assert.Equal(1, result.FilesUnchanged);
            Assert.Equal(0, result.FilesRead);
            Assert.Equal(5, Count(database, "SELECT COUNT(*) FROM usage_events"));
            Assert.NotNull(StateOf(database, locked));
        }

        // Once the lock is gone the file is readable again. It was already
        // fully consumed before the lock, so the next pass simply finds it
        // unchanged — the lock cost a read, never the events.
        var resumed = actor.Sync(adapter);
        Assert.Equal(0, resumed.UnreadableFiles);
        Assert.Equal(0, resumed.FilesRead);
        Assert.Equal(2, resumed.FilesUnchanged);
        Assert.Equal(0, resumed.EventsWritten);
        Assert.Equal(5, Count(database, "SELECT COUNT(*) FROM usage_events"));
    }

    [Fact(DisplayName = "A provider that is not installed is reported without opening anything")]
    public void AProviderThatIsNotInstalledIsReportedWithoutOpeningAnything()
    {
        using var database = Open();
        var actor = new IngestionActor(database, new FakeTimeProvider(Now));

        var result = actor.Sync(new FakeHistoryAdapter(home.Root,
            detection: BurnlineCore.Models.ProviderDetection.NotInstalled()));

        Assert.Equal(BurnlineCore.Models.ProviderDetectionKind.NotInstalled, result.Detection.Kind);
        Assert.Equal(0, result.FilesRead);
        Assert.Equal(0, Count(database, "SELECT COUNT(*) FROM source_states"));
    }

    [Fact(DisplayName = "Forgetting sources makes the next pass re-read everything, counting nothing twice")]
    public void ForgettingSourcesMakesTheNextPassReReadEverythingCountingNothingTwice()
    {
        using var database = Open();
        var file = Path.Combine(home.Root, "a.jsonl");
        FakeHistoryAdapter.WriteFile(file, 3, 1_700_000_010);
        var actor = new IngestionActor(database, new FakeTimeProvider(Now));
        var adapter = new FakeHistoryAdapter(home.Root);
        actor.Sync(adapter);

        actor.ForgetSources();
        Assert.Equal(0, Count(database, "SELECT COUNT(*) FROM source_states"));

        var result = actor.Sync(adapter);
        Assert.Equal(3, result.RecordsParsed);
        Assert.Equal(0, result.EventsWritten);
        Assert.Equal(3, Count(database, "SELECT COUNT(*) FROM usage_events"));
    }

    [Fact(DisplayName = "A file the provider no longer lists loses its state")]
    public void AFileTheProviderNoLongerListsLosesItsState()
    {
        using var database = Open();
        var kept = Path.Combine(home.Root, "a.jsonl");
        var dropped = Path.Combine(home.Root, "b.jsonl");
        FakeHistoryAdapter.WriteFile(kept, 3, 1_700_000_010);
        FakeHistoryAdapter.WriteFile(dropped, 2, 1_700_000_100, prefix: "f");
        var actor = new IngestionActor(database, new FakeTimeProvider(Now));
        var adapter = new FakeHistoryAdapter(home.Root);
        actor.Sync(adapter);
        File.Delete(dropped);

        actor.Sync(adapter);

        Assert.Null(StateOf(database, dropped));
        Assert.NotNull(StateOf(database, kept));
    }

    public void Dispose()
    {
        scratch.Dispose();
        home.Dispose();
    }
}
