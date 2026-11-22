//
//  DatabaseBackupsTests.cs
//  Burnline (Windows port)
//
//  Copyright (C) 2026 Challapalli Harshavardhan Reddy
//  Licensed under the GNU Affero General Public License v3. See LICENSE and NOTICE.
//

using BurnlineCore.Models;
using BurnlineCore.Providers;
using BurnlineCore.Usage;
using BurnlineStore.Database;
using BurnlineStore.Ingestion;
using BurnlineStore.Schema;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Time.Testing;
using Xunit;

namespace BurnlineStoreTests.Database;

public class DatabaseBackupsTests : IDisposable
{
    private readonly TestDirectory scratch = new();
    private readonly FakeTimeProvider clock = new(new DateTimeOffset(2026, 11, 23, 7, 30, 0, TimeSpan.Zero));

    public void Dispose() => scratch.Dispose();

    private string StoreDirectory(string name) => Path.Combine(scratch.Root, name);

    /// <summary>A store with the given number of events, opened, filled and
    /// closed again, plus the path of a self-contained backup of it.</summary>
    private (string DatabaseFile, string BackupFile) StoreWithBackup(string name, int events)
    {
        var directory = StoreDirectory(name);
        using var database = BurnlineDatabase.Open(
            new StoreLocation(directory), clock);
        var records = Enumerable.Range(0, events)
            .Select(index => new IncomingUsage(
                $"event-{index}", $"session-{name}", null, "gpt-5.1-codex",
                1_700_000_010L + index,
                new TokenCounts(input: 1_000, output: 100),
                null, "codex_jsonl", $"rollout-{index}.jsonl", "1", 0))
            .ToList();
        database.Ingestion.Ingest(records, [], ProviderKeys.Codex);
        var backup = Path.Combine(scratch.Root, $"backup-of-{name}.sqlite");
        database.BackupTo(backup);
        return (Path.Combine(directory, "burnline.sqlite"), backup);
    }

    [Fact]
    public void BackupsListNewestFirstWithSuffixesBreakingTies()
    {
        var backups = StoreDirectory("backups");
        Directory.CreateDirectory(backups);
        foreach (var name in new[]
        {
            "burnline-v4-20261121T000500Z.sqlite",
            "burnline-v5-20261121T000500Z.sqlite",
            "burnline-v5-20261121T000500Z-2.sqlite",
            "burnline-v6-20261122T010203Z.sqlite",
            // Noise that must never be listed as a backup.
            "burnline-backup-20261124T000000Z.sqlite",
            "burnline-v6-notes.txt",
        })
            File.WriteAllText(Path.Combine(backups, name), "x");

        var listed = DatabaseBackups.List(backups);

        Assert.Equal(
        [
            "burnline-v6-20261122T010203Z.sqlite",
            "burnline-v5-20261121T000500Z-2.sqlite",
            "burnline-v5-20261121T000500Z.sqlite",
            "burnline-v4-20261121T000500Z.sqlite",
        ], listed.Select(Path.GetFileName));
    }

    [Fact]
    public void RestoreReplacesTheDatabaseAndSetsTheOldOneAside()
    {
        var (current, _) = StoreWithBackup("current", 1);
        var (_, backup) = StoreWithBackup("newer", 2);
        var location = new StoreLocation(Path.GetDirectoryName(current)!);
        // Companions of the live store move aside with it, whatever holds them.
        File.WriteAllText(current + "-wal", "wal");
        File.WriteAllText(current + "-shm", "shm");

        var setAside = DatabaseBackups.Restore(backup, location, clock);

        Assert.NotNull(setAside);
        Assert.StartsWith(
            Path.Combine(location.Directory, "burnline.sqlite.replaced-"), setAside);
        Assert.True(File.Exists(setAside), "the replaced database must survive, moved aside");
        Assert.False(File.Exists(current + "-wal"), "the write-ahead log moved aside with it");
        Assert.False(File.Exists(current + "-shm"));
        // The database now answers with the backup's events.
        using (var reopened = BurnlineDatabase.Open(location, clock))
            Assert.Equal(2L, reopened.Read(
                connection => (long)new SqliteCommand(
                    "SELECT COUNT(*) FROM usage_events", connection).ExecuteScalar()!));
    }

    [Fact]
    public void AMissingBackupLeavesTheStoreReadyToReopen()
    {
        var (current, _) = StoreWithBackup("current", 1);
        var before = File.ReadAllBytes(current);
        var location = new StoreLocation(Path.GetDirectoryName(current)!);

        var error = Assert.Throws<StoreException>(
            () => DatabaseBackups.Restore(Path.Combine(scratch.Root, "no-such-backup.sqlite"), location, clock));

        Assert.StartsWith("restore failed:", error.Message);
        Assert.IsType<StoreFailure.Other>(error.Failure);
        Assert.Equal(before, File.ReadAllBytes(current));
        Assert.DoesNotContain(Directory.EnumerateFiles(location.Directory),
            file => Path.GetFileName(file).StartsWith("burnline.restore-"));
    }

    [Fact]
    public void NewBackupPathsAvoidCollisionsWithinASecond()
    {
        var backups = StoreDirectory("backups");
        Directory.CreateDirectory(backups);

        var first = DatabaseBackups.NewBackupPath(backups, 14, clock);
        Assert.EndsWith("burnline-v14-20261123T073000Z.sqlite", first);
        File.WriteAllText(first, "x");

        var second = DatabaseBackups.NewBackupPath(backups, 14, clock);
        Assert.EndsWith("burnline-v14-20261123T073000Z-2.sqlite", second);
    }

    [Fact]
    public void PruneKeepsTheNewestThreeBackups()
    {
        var backups = StoreDirectory("backups");
        Directory.CreateDirectory(backups);
        for (var index = 1; index <= 5; index++)
            File.WriteAllText(
                Path.Combine(backups, $"burnline-v14-2026112{index}T000000Z.sqlite"), "x");

        DatabaseBackups.Prune(backups);

        Assert.Equal(
        [
            "burnline-v14-20261125T000000Z.sqlite",
            "burnline-v14-20261124T000000Z.sqlite",
            "burnline-v14-20261123T000000Z.sqlite",
        ], DatabaseBackups.List(backups).Select(Path.GetFileName));
    }

    [Fact]
    public void StagingARestoreInspectsTheBackupBeforeCommittingIt()
    {
        var (current, backup) = StoreWithBackup("current", 1);
        var location = new StoreLocation(Path.GetDirectoryName(current)!);

        var inspection = DatabaseBackups.StageRestore(backup, location, SchemaBundle.LatestVersion);

        // One event at 1,700,000,010: its quarter hour runs
        // [1,699,999,200, 1,700,000,100), and the span reads the bucket edges.
        Assert.Equal(new BackupInspection(
            SchemaBundle.LatestVersion, 1, 1_699_999_200, 1_700_000_099), inspection);
        Assert.True(DatabaseBackups.HasStagedRestore(location));
    }

    [Fact]
    public void StagingRefusesAFileThatIsNotABurnlineBackup()
    {
        var (current, _) = StoreWithBackup("current", 1);
        var location = new StoreLocation(Path.GetDirectoryName(current)!);
        var stranger = Path.Combine(scratch.Root, "stranger.sqlite");
        using (var connection = new SqliteConnection(
            new SqliteConnectionStringBuilder { DataSource = stranger, Pooling = false }.ToString()))
            connection.Open();

        var error = Assert.Throws<StoreException>(
            () => DatabaseBackups.StageRestore(stranger, location, SchemaBundle.LatestVersion));

        Assert.Equal("this is not a Burnline backup", error.Message);
        Assert.IsType<StoreFailure.Corrupt>(error.Failure);
        Assert.False(DatabaseBackups.HasStagedRestore(location));
    }

    [Fact]
    public void StagingRefusesABackupFromANewerBurnline()
    {
        var (current, backup) = StoreWithBackup("current", 1);
        var location = new StoreLocation(Path.GetDirectoryName(current)!);
        using (var connection = new SqliteConnection(
            new SqliteConnectionStringBuilder { DataSource = backup, Pooling = false }.ToString()))
        {
            connection.Open();
            using var bump = new SqliteCommand("PRAGMA user_version = 99", connection);
            bump.ExecuteNonQuery();
        }

        Assert.Throws<SchemaTooNewException>(
            () => DatabaseBackups.StageRestore(backup, location, SchemaBundle.LatestVersion));

        Assert.False(DatabaseBackups.HasStagedRestore(location));
    }

    [Fact]
    public void StagingRefusesGarbageAsAnUnreadableDatabase()
    {
        var (current, _) = StoreWithBackup("current", 1);
        var location = new StoreLocation(Path.GetDirectoryName(current)!);
        var garbage = Path.Combine(scratch.Root, "garbage.sqlite");
        File.WriteAllText(garbage, "this is not a database at all");

        var error = Assert.Throws<StoreException>(
            () => DatabaseBackups.StageRestore(garbage, location, SchemaBundle.LatestVersion));

        Assert.Contains("is not a readable database", error.Message);
        Assert.IsType<StoreFailure.Corrupt>(error.Failure);
        Assert.False(DatabaseBackups.HasStagedRestore(location));
    }

    [Fact]
    public void AStagedRestoreIsAppliedAtTheNextOpenAndTheOldFileMovesAside()
    {
        var (current, _) = StoreWithBackup("current", 1);
        var (_, backup) = StoreWithBackup("replacement", 2);
        var location = new StoreLocation(Path.GetDirectoryName(current)!);
        DatabaseBackups.StageRestore(backup, location, SchemaBundle.LatestVersion);

        // The next open swaps the database in before any connection is made.
        using (var database = BurnlineDatabase.Open(location, clock))
            Assert.Equal(2L, database.Read(
                connection => (long)new SqliteCommand(
                    "SELECT COUNT(*) FROM usage_events", connection).ExecuteScalar()!));

        Assert.False(DatabaseBackups.HasStagedRestore(location));
        var setAside = Assert.Single(Directory.EnumerateFiles(location.Directory),
            file => Path.GetFileName(file).Contains(".replaced-"));
        Assert.True(File.Exists(setAside),
            "the database that was replaced is still on disk, aside");
    }

    [Fact]
    public void CancellingWithdrawsAStagedRestore()
    {
        var (current, backup) = StoreWithBackup("current", 1);
        var location = new StoreLocation(Path.GetDirectoryName(current)!);
        DatabaseBackups.StageRestore(backup, location, SchemaBundle.LatestVersion);

        DatabaseBackups.CancelStagedRestore(location);

        Assert.False(DatabaseBackups.HasStagedRestore(location));
        using var database = BurnlineDatabase.Open(location, clock);
        Assert.Equal(1L, database.Read(
            connection => (long)new SqliteCommand(
                "SELECT COUNT(*) FROM usage_events", connection).ExecuteScalar()!));
    }
}
