//
//  SchemaRunner.cs
//  Burnline (Windows port)
//
//  Copyright (C) 2026 Challapalli Harshavardhan Reddy
//  Licensed under the GNU Affero General Public License v3. See LICENSE and NOTICE.
//

using Microsoft.Data.Sqlite;

namespace BurnlineStore.Schema;

/// <summary>
/// Opens and migrates the one SQLite file. The schema version is
/// PRAGMA user_version: a database newer than the bundled migrations is
/// refused (EC-D6); a migration and its version move in one transaction, so
/// a failure leaves the database where it was (EC-D3); a pass that will
/// migrate an existing database backs it up first, keeping three (EC-D9);
/// and a fresh file is created with incremental auto-vacuum before
/// migration 001, as the contracts require.
/// </summary>
public sealed class SchemaRunner(IReadOnlyList<SchemaFile> files, TimeProvider clock)
{
    private const int BackupsKept = 3;

    /// <summary>The highest version the bundled migrations reach.</summary>
    public int LatestVersion => files.Max(file => file.Version);

    /// <summary>
    /// Opens the database, creating it if absent, and migrates it to the
    /// bundled version. Returns the version now current.
    /// </summary>
    public int Migrate(string databasePath, string backupDirectory)
    {
        if (files.Count == 0)
            throw new SchemaException("no schema files were given; refusing to touch the database");

        // A file being created takes incremental auto-vacuum before anything
        // else touches its header, as the contracts require; a file created
        // earlier is switched below, with one VACUUM.
        var fresh = !File.Exists(databasePath) || new FileInfo(databasePath).Length == 0;
        using var connection = Open(databasePath, fresh);
        var current = ReadVersion(connection);
        if (current > LatestVersion)
            throw new SchemaTooNewException(current, LatestVersion);

        EnsureIncrementalVacuum(connection);

        var pending = files.Where(file => file.Version > current).ToArray();
        if (pending.Length > 0 && current > 0)
            Backup(connection, backupDirectory, current);

        foreach (var file in pending)
        {
            Apply(connection, file);
            current = file.Version;
        }
        return current;
    }

    /// <summary>
    /// This implementation's own connection settings: write-ahead logging,
    /// checked foreign keys, a busy timeout rather than an error when the
    /// Mac app holds the file, and synchronous NORMAL — WAL's usual safe
    /// choice. On a file being created, incremental auto-vacuum is set
    /// first: journal mode initializes the header, and the flag only takes
    /// before that.
    /// </summary>
    private static SqliteConnection Open(string databasePath, bool creating)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(databasePath)!);
        var connection = new SqliteConnection(
            new SqliteConnectionStringBuilder { DataSource = databasePath, Pooling = false }.ToString());
        connection.Open();
        if (creating)
            Execute(connection, "PRAGMA auto_vacuum = INCREMENTAL");
        Execute(connection, "PRAGMA journal_mode = WAL");
        Execute(connection, "PRAGMA foreign_keys = ON");
        Execute(connection, "PRAGMA busy_timeout = 5000");
        Execute(connection, "PRAGMA synchronous = NORMAL");
        return connection;
    }

    /// <summary>
    /// A file created earlier, before this rule, is switched to incremental
    /// auto-vacuum with one VACUUM before first use. A file we just created
    /// already reads INCREMENTAL and passes straight through.
    /// </summary>
    private static void EnsureIncrementalVacuum(SqliteConnection connection)
    {
        if (Convert.ToInt64(Scalar(connection, "PRAGMA auto_vacuum")) == 2)
            return;
        Execute(connection, "PRAGMA auto_vacuum = INCREMENTAL");
        if (Convert.ToInt64(Scalar(connection, "SELECT COUNT(*) FROM sqlite_master")) > 0)
            Execute(connection, "VACUUM");
    }

    private void Backup(SqliteConnection connection, string backupDirectory, int fromVersion)
    {
        Directory.CreateDirectory(backupDirectory);
        var stamp = clock.GetUtcNow();
        // The timestamp leads the name so a name sort is a time sort.
        var path = Path.Combine(backupDirectory,
            $"burnline-backup-{stamp:yyyyMMdd'T'HHmmssffffff'Z'}-v{fromVersion:D3}.sqlite");
        using var destination = new SqliteConnection(
            new SqliteConnectionStringBuilder { DataSource = path, Mode = SqliteOpenMode.ReadWriteCreate, Pooling = false }
                .ToString());
        destination.Open();
        connection.BackupDatabase(destination);

        var backups = Directory.EnumerateFiles(backupDirectory, "burnline-backup-*.sqlite").OrderDescending().ToArray();
        foreach (var old in backups.Skip(BackupsKept))
            File.Delete(old);
    }

    private static void Apply(SqliteConnection connection, SchemaFile file)
    {
        // Migrations run with foreign keys off, as the sqlite3 that authored
        // them does: several rewrite tables in place, and the pragma cannot
        // change inside a transaction.
        Execute(connection, "PRAGMA foreign_keys = OFF");
        try
        {
            using var transaction = connection.BeginTransaction();
            try
            {
                Execute(connection, file.Sql, transaction);
                Execute(connection, $"PRAGMA user_version = {file.Version}", transaction);
                transaction.Commit();
            }
            catch (SqliteException error)
            {
                transaction.Rollback();
                throw new SchemaException($"migration {file.Name} failed: {error.Message}");
            }
        }
        finally
        {
            Execute(connection, "PRAGMA foreign_keys = ON");
        }
    }

    private static int ReadVersion(SqliteConnection connection) =>
        Convert.ToInt32(Scalar(connection, "PRAGMA user_version"));

    private static object? Scalar(SqliteConnection connection, string sql) =>
        new SqliteCommand(sql, connection).ExecuteScalar();

    private static void Execute(SqliteConnection connection, string sql, SqliteTransaction? transaction = null) =>
        new SqliteCommand(sql, connection, transaction).ExecuteNonQuery();
}
