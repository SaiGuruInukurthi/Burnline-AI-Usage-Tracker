//
//  FacadeTests.cs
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

public class FacadeTests : IDisposable
{
    private readonly TestDirectory scratch = new();
    private readonly FakeTimeProvider clock = new(new DateTimeOffset(2026, 11, 23, 10, 0, 0, TimeSpan.Zero));

    public void Dispose() => scratch.Dispose();

    [Fact]
    public void ThePathOverloadCarriesTheLocation()
    {
        var path = Path.Combine(scratch.Root, "nested", "burnline.sqlite");
        using (var database = BurnlineDatabase.Open(path, clock))
        {
            Assert.Equal(path, database.Location.DatabaseFile);
            Assert.Equal("burnline.sqlite", database.Location.DatabaseName);
            Assert.Equal(Path.Combine(Path.GetDirectoryName(path)!, "Backups"),
                database.Location.BackupsDirectory);
        }
        Assert.True(File.Exists(path));
    }

    [Fact]
    public void AStoreOpenedFromTheShippedSchemaSitsAtTheLatestVersion()
    {
        using var database = BurnlineDatabase.Open(
            Path.Combine(scratch.Root, "burnline.sqlite"), clock);

        Assert.Equal(SchemaBundle.LatestVersion, database.SchemaVersion());
        // Both providers are seeded, in id order.
        Assert.Equal(2L, database.Read(connection => (long)new SqliteCommand(
            "SELECT COUNT(*) FROM providers", connection).ExecuteScalar()!));
        Assert.Equal(
        [
            ProviderKeys.ClaudeCode,
            ProviderKeys.Codex,
        ], database.Read(ReadKeys));
    }

    private static string[] ReadKeys(SqliteConnection connection)
    {
        using var reader = new SqliteCommand(
            "SELECT key FROM providers ORDER BY id", connection).ExecuteReader();
        var keys = new List<string>();
        while (reader.Read())
            keys.Add(reader.GetString(0));
        return [.. keys];
    }

    [Fact]
    public void ABackupCopyAnswersWithTheSameRows()
    {
        var path = Path.Combine(scratch.Root, "burnline.sqlite");
        using (var database = BurnlineDatabase.Open(path, clock))
        {
            database.Ingestion.Ingest(
            [
                new IncomingUsage("e1", "s1", null, "gpt-5.1-codex", 1_700_000_010,
                    new TokenCounts(input: 1_000, output: 100),
                    null, "codex_jsonl", "rollout.jsonl", "1", 0),
            ], [], ProviderKeys.Codex);
        }
        using (var database = BurnlineDatabase.Open(path, clock))
        {
            var backup = Path.Combine(scratch.Root, "copy.sqlite");
            database.BackupTo(backup);

            using var reopened = BurnlineDatabase.Open(backup, clock);
            Assert.Equal(1L, reopened.Read(connection => (long)new SqliteCommand(
                "SELECT COUNT(*) FROM usage_events", connection).ExecuteScalar()!));
        }
    }

    [Fact]
    public void OpeningADatabaseFromBeforePerEventCacheSavingsPricesThemOnce()
    {
        // The conformance corpus is authored at schema 6, before per-event
        // cache savings existed (9) and before pending repricing (11): opening
        // it must migrate, then price every recorded event's savings at its
        // own rates, and leave nothing pending.
        var source = Path.Combine(RepoPaths.ConformanceDirectory, "corpus.sqlite");
        var copy = Path.Combine(scratch.Root, "corpus.sqlite");
        File.Copy(source, copy);

        using var database = BurnlineDatabase.Open(copy, clock);

        Assert.Equal(SchemaBundle.LatestVersion, database.SchemaVersion());
        // Claude Sonnet 4.5 reads cache at 0.30 against input at 3.00: the
        // corpus's first event read 20,000 cached tokens, so it saved
        // (3,000,000 - 300,000) x 20,000 / 1,000,000 = 54,000 nanodollars.
        Assert.Equal(54_000L, database.Read(connection => (long)new SqliteCommand(
            "SELECT cache_savings_nanos FROM usage_events WHERE id = 1", connection).ExecuteScalar()!));
        // The Codex version carries no cached rate, but its events read no
        // cached tokens either: nothing was cached, so nothing was saved, a
        // priced zero rather than an unknown.
        Assert.Equal(6L, database.Read(connection => (long)new SqliteCommand(
            "SELECT COUNT(*) FROM usage_events WHERE provider_id = 2", connection).ExecuteScalar()!));
        Assert.Equal(6L, database.Read(connection => (long)new SqliteCommand(
            "SELECT COUNT(*) FROM usage_events WHERE provider_id = 2 AND cache_savings_nanos = 0",
            connection).ExecuteScalar()!));
        // Costs were already exact, so repricing changed nothing.
        Assert.Equal(7_692_402L, database.Read(connection => (long)new SqliteCommand(
            "SELECT sum(cost_nanos) FROM usage_events", connection).ExecuteScalar()!));
        Assert.Equal(0L, database.Read(connection => (long)new SqliteCommand(
            "SELECT COUNT(*) FROM pending_repricing", connection).ExecuteScalar()!));
    }
}
