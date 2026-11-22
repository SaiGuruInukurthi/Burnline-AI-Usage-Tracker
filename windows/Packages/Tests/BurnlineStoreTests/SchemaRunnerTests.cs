//
//  SchemaRunnerTests.cs
//  Burnline (Windows port)
//
//  Copyright (C) 2026 Challapalli Harshavardhan Reddy
//  Licensed under the GNU Affero General Public License v3. See LICENSE and NOTICE.
//

using BurnlineStore.Database;
using BurnlineStore.Schema;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Time.Testing;
using Xunit;

namespace BurnlineStoreTests;

public sealed class SchemaRunnerTests
{
    private static SqliteConnection Open(string path)
    {
        var connection = new SqliteConnection(
            new SqliteConnectionStringBuilder { DataSource = path, Pooling = false }.ToString());
        connection.Open();
        return connection;
    }

    private static long Scalar(SqliteConnection connection, string sql)
    {
        using var command = new SqliteCommand(sql, connection);
        return Convert.ToInt64(command.ExecuteScalar());
    }

    private static string? Text(SqliteConnection connection, string sql)
    {
        using var command = new SqliteCommand(sql, connection);
        return command.ExecuteScalar()?.ToString();
    }

    private static IReadOnlyList<SchemaFile> Bundle(params (int Version, string Sql)[] files) =>
        files.Select(file => new SchemaFile(file.Version, $"{file.Version:000}_test.sql", file.Sql)).ToList();

    [Fact(DisplayName = "a fresh database is created at the bundled schema version")]
    public void a_fresh_database_is_created_at_the_bundled_schema_version()
    {
        using var scratch = new TestDirectory();
        var database = Path.Combine(scratch.Root, "burnline.sqlite");
        var runner = new SchemaRunner(SchemaBundle.Default(), TimeProvider.System);

        var version = runner.Migrate(database, Path.Combine(scratch.Root, "backups"));

        Assert.Equal(14, version);
        using var connection = Open(database);
        Assert.Equal(14L, Scalar(connection, "PRAGMA user_version"));
        Assert.Equal(2L, Scalar(connection, "PRAGMA auto_vacuum"));
        Assert.Equal("wal", Text(connection, "PRAGMA journal_mode"));

        var tables = new HashSet<string>();
        using (var command = new SqliteCommand("SELECT name FROM sqlite_master WHERE type = 'table'", connection))
        using (var reader = command.ExecuteReader())
            while (reader.Read())
                tables.Add(reader.GetString(0));

        foreach (var expected in new[]
                 {
                     "providers", "models", "model_aliases", "projects", "sessions", "pricing_versions",
                     "usage_events", "usage_rollups", "daily_rollups", "pending_repricing", "compaction",
                     "notification_events", "parser_errors", "source_states", "source_files",
                     "quota_snapshots", "banked_resets", "pending_quota_resets",
                 })
            Assert.Contains(expected, tables);
    }

    [Fact(DisplayName = "the bundled schema is the fourteen shared migrations")]
    public void the_bundled_schema_is_the_fourteen_shared_migrations()
    {
        var bundle = SchemaBundle.Default();
        Assert.Equal(14, bundle.Count);
        Assert.Equal(Enumerable.Range(1, 14), bundle.Select(file => file.Version));
        Assert.Equal("001_initial.sql", bundle[0].Name);
        Assert.Equal("014_achievement_catalogue.sql", bundle[13].Name);
    }

    [Fact(DisplayName = "EC-D6 a database newer than the app is refused, never opened")]
    public void EC_D6_a_database_newer_than_the_app_is_refused_never_opened()
    {
        using var scratch = new TestDirectory();
        var database = Path.Combine(scratch.Root, "burnline.sqlite");
        var runner = new SchemaRunner(SchemaBundle.Default(), TimeProvider.System);
        runner.Migrate(database, Path.Combine(scratch.Root, "backups"));

        using (var connection = Open(database))
            new SqliteCommand("PRAGMA user_version = 15", connection).ExecuteNonQuery();

        var error = Assert.Throws<SchemaTooNewException>(() => runner.Migrate(database, Path.Combine(scratch.Root, "backups")));
        Assert.Equal(15, error.FoundVersion);
        Assert.Equal(14, error.UnderstoodVersion);

        // Refused means untouched, not partially read.
        using var check = Open(database);
        Assert.Equal(15L, Scalar(check, "PRAGMA user_version"));
    }

    [Fact(DisplayName = "EC-D3 a failing migration leaves the database at its old version")]
    public void EC_D3_a_failing_migration_leaves_the_database_at_its_old_version()
    {
        using var scratch = new TestDirectory();
        var database = Path.Combine(scratch.Root, "burnline.sqlite");
        var step = Bundle((1, "CREATE TABLE marker (id INTEGER PRIMARY KEY, note TEXT NOT NULL); "
            + "INSERT INTO marker (note) VALUES ('kept');"));
        new SchemaRunner(step, TimeProvider.System).Migrate(database, Path.Combine(scratch.Root, "backups"));

        var broken = step.Concat(Bundle((2, "CREATE TABLE broken ("))).ToList();
        var error = Assert.Throws<MigrationException>(
            () => new SchemaRunner(broken, TimeProvider.System).Migrate(database, Path.Combine(scratch.Root, "backups")));

        // The refusal names the version it protected and the copy it took
        // first, so the interface can offer the way back.
        Assert.Contains("002_test.sql", error.Message);
        Assert.Equal(1, error.FromVersion);
        Assert.NotNull(error.BackupPath);
        Assert.True(File.Exists(error.BackupPath), "the pre-upgrade copy is kept as the way back");
        using var connection = Open(database);
        Assert.Equal(1L, Scalar(connection, "PRAGMA user_version"));
        Assert.Equal("kept", Text(connection, "SELECT note FROM marker"));
    }

    [Fact(DisplayName = "an upgrade backs up the database first and keeps three")]
    public void an_upgrade_backs_up_the_database_first_and_keeps_three()
    {
        using var scratch = new TestDirectory();
        var database = Path.Combine(scratch.Root, "burnline.sqlite");
        var backups = Path.Combine(scratch.Root, "backups");
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 11, 21, 0, 0, 0, TimeSpan.Zero));

        var step = Bundle((1, "CREATE TABLE marker (id INTEGER PRIMARY KEY, note TEXT NOT NULL); "
            + "INSERT INTO marker (note) VALUES ('kept');"));
        new SchemaRunner(step, clock).Migrate(database, backups);

        // Five upgrade passes: each backs up the database as it stands,
        // before touching it, and only the newest three survive.
        for (var version = 2; version <= 6; version++)
        {
            clock.Advance(TimeSpan.FromMinutes(1));
            var upgrade = step.Concat(Bundle((version, $"CREATE TABLE step_{version} (id INTEGER PRIMARY KEY);"))).ToList();
            new SchemaRunner(upgrade, clock).Migrate(database, backups);
        }

        var files = DatabaseBackups.List(backups);
        Assert.Equal(3, files.Count);
        // Newest first, each named for the version it copied and the moment
        // it did, so a name sort is a time sort: the copies of versions 3,
        // 4 and 5 are what survive.
        Assert.Equal(
            new[]
            {
                "burnline-v5-20261121T000500Z.sqlite",
                "burnline-v4-20261121T000400Z.sqlite",
                "burnline-v3-20261121T000300Z.sqlite",
            },
            files.Select(file => Path.GetFileName(file)).ToArray());

        // The newest backup holds the database as it was before the last
        // upgrade, marker and all: nothing is destroyed as a way to recover.
        var newest = files[0];
        using var saved = Open(newest);
        Assert.Equal("kept", Text(saved, "SELECT note FROM marker"));
        Assert.Equal(4L, Scalar(saved, "SELECT COUNT(*) FROM sqlite_master WHERE name LIKE 'step_%'"));

        using var live = Open(database);
        Assert.Equal(6L, Scalar(live, "PRAGMA user_version"));
        Assert.Equal(5L, Scalar(live, "SELECT COUNT(*) FROM sqlite_master WHERE name LIKE 'step_%'"));
    }

    [Fact(DisplayName = "re-running the migrator changes nothing and makes no backup")]
    public void re_running_the_migrator_changes_nothing_and_makes_no_backup()
    {
        using var scratch = new TestDirectory();
        var database = Path.Combine(scratch.Root, "burnline.sqlite");
        var backups = Path.Combine(scratch.Root, "backups");
        var runner = new SchemaRunner(SchemaBundle.Default(), TimeProvider.System);
        var first = runner.Migrate(database, backups);

        long objectsAfterFirst;
        using (var connection = Open(database))
            objectsAfterFirst = Scalar(connection, "SELECT COUNT(*) FROM sqlite_master");

        var second = runner.Migrate(database, backups);

        Assert.Equal(first, second);
        long objectsAfterSecond;
        using (var connection = Open(database))
            objectsAfterSecond = Scalar(connection, "SELECT COUNT(*) FROM sqlite_master");
        Assert.Equal(objectsAfterFirst, objectsAfterSecond);
        Assert.False(Directory.Exists(backups) && Directory.EnumerateFiles(backups).Any(),
            "a pass with nothing to migrate must not back up");
    }
}
