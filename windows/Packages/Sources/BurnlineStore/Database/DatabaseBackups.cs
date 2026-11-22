//
//  DatabaseBackups.cs
//  Burnline (Windows port)
//
//  Copyright (C) 2026 Challapalli Harshavardhan Reddy
//  Licensed under the GNU Affero General Public License v3. See LICENSE and NOTICE.
//

using System.Globalization;
using System.Text.RegularExpressions;
using BurnlineCore.Models;
using BurnlineStore.Schema;
using Microsoft.Data.Sqlite;

namespace BurnlineStore.Database;

/// <summary>
/// File-copy backups of the database, taken before migrations and offered as
/// the way back from a corrupt or failed state. Restoring never deletes the
/// file it replaces; it is moved aside.
/// </summary>
public static partial class DatabaseBackups
{
    /// <summary>Backups in <paramref name="backupsDirectory"/>, newest first.</summary>
    public static IReadOnlyList<string> List(string backupsDirectory)
    {
        if (!Directory.Exists(backupsDirectory))
            return [];
        var found = new List<(string Path, string Stamp, int Version, int Suffix)>();
        foreach (var path in Directory.EnumerateFiles(backupsDirectory))
        {
            var name = Path.GetFileName(path);
            var match = BackupName().Match(name);
            if (!match.Success || !int.TryParse(match.Groups[1].Value, out var version))
                continue;
            found.Add((path, match.Groups[2].Value, version,
                match.Groups[3].Success && int.TryParse(match.Groups[3].Value, out var suffix) ? suffix : 1));
        }
        return found
            .OrderByDescending(entry => entry.Stamp, StringComparer.Ordinal)
            .ThenByDescending(entry => entry.Version)
            .ThenByDescending(entry => entry.Suffix)
            .Select(entry => entry.Path)
            .ToList();
    }

    /// <summary>
    /// Replaces the database with <paramref name="backup"/>. The database must
    /// not be open. Returns where the replaced file was moved, so nothing is
    /// lost if the backup turns out to be the wrong one.
    /// </summary>
    public static string? Restore(string backup, StoreLocation location, TimeProvider clock)
    {
        var stamp = FileStamp(clock);
        var staging = Path.Combine(location.Directory, $"burnline.restore-{stamp}.sqlite");
        var suffix = 2;
        while (File.Exists(staging))
            staging = Path.Combine(location.Directory, $"burnline.restore-{stamp}-{suffix++}.sqlite");

        var replacedBase = $"{location.DatabaseName}.replaced-{stamp}";
        var replacedName = replacedBase;
        var replacedSuffix = 2;
        while (new[] { "", "-wal", "-shm" }.Any(companion =>
                   File.Exists(Path.Combine(location.Directory, replacedName + companion))))
            replacedName = $"{replacedBase}-{replacedSuffix++}";

        string? setAside = null;
        var moved = new List<(string Original, string Destination)>();
        try
        {
            // Finish the fallible copy before moving the current database: a
            // missing backup or full disk must leave it ready to reopen.
            File.Copy(backup, staging);
            foreach (var file in new[] { location.DatabaseFile }.Concat(location.CompanionFiles))
            {
                if (!File.Exists(file))
                    continue;
                var companion = file[(location.Directory.Length + 1)..];
                var destination = Path.Combine(location.Directory, $"{replacedName}{companion[location.DatabaseName.Length..]}");
                File.Move(file, destination);
                moved.Add((file, destination));
                if (file == location.DatabaseFile)
                    setAside = destination;
            }
            File.Move(staging, location.DatabaseFile);
        }
        catch (Exception error)
        {
            for (var index = moved.Count - 1; index >= 0; index--)
                TryMoveBack(moved[index].Destination, moved[index].Original);
            throw new StoreException($"restore failed: {error.Message}", new StoreFailure.Other($"restore failed: {error.Message}"));
        }
        finally
        {
            TryDelete(staging);
        }
        return setAside;
    }

    /// <summary>
    /// How many backups are kept. Each is a full copy of the database, so they
    /// are bounded by count; the newest is the one a failed or wrong
    /// migration is undone from.
    /// </summary>
    public const int Kept = 3;

    /// <summary>Removes all but the newest <see cref="Kept"/> backups.</summary>
    public static void Prune(string backupsDirectory)
    {
        foreach (var stale in List(backupsDirectory).Skip(Kept))
            TryDelete(stale);
    }

    /// <summary>A unique path for a new backup of a database at <paramref name="version"/>.</summary>
    public static string NewBackupPath(string backupsDirectory, int version, TimeProvider clock)
    {
        var baseName = $"burnline-v{version}-{FileStamp(clock)}";
        var candidate = Path.Combine(backupsDirectory, $"{baseName}.sqlite");
        var suffix = 2;
        while (File.Exists(candidate))
            candidate = Path.Combine(backupsDirectory, $"{baseName}-{suffix++}.sqlite");
        return candidate;
    }

    /// <summary><c>20261031T183000Z</c>: sortable, and safe in a file name.</summary>
    internal static string FileStamp(TimeProvider clock) =>
        clock.GetUtcNow().ToString("yyyyMMdd'T'HHmmss'Z'", CultureInfo.InvariantCulture);

    /// <summary>A restore waiting for the next launch, beside the database.</summary>
    internal const string StagedName = "burnline.pending-restore.sqlite";

    internal static string StagedFile(StoreLocation location) =>
        Path.Combine(location.Directory, StagedName);

    /// <summary>Whether a restore is waiting for the next launch.</summary>
    public static bool HasStagedRestore(StoreLocation location) =>
        File.Exists(StagedFile(location));

    /// <summary>
    /// Copies <paramref name="backup"/> beside the database and checks the
    /// copy, so the user's file is only ever read. A backup that is not a
    /// sound Burnline database, or one from a newer Burnline, is refused and
    /// nothing is staged. The running database is replaced at the next open,
    /// when no connection holds it.
    /// </summary>
    public static BackupInspection StageRestore(string backup, StoreLocation location, int supportedVersion)
    {
        var staged = StagedFile(location);
        TryDelete(staged);
        try
        {
            File.Copy(backup, staged);
        }
        catch (Exception error)
        {
            throw new StoreException($"cannot copy the backup: {error.Message}");
        }
        try
        {
            var inspection = Inspect(staged, supportedVersion);
            RemoveCompanions(staged);
            return inspection;
        }
        catch
        {
            RemoveCompanions(staged);
            TryDelete(staged);
            throw;
        }
    }

    /// <summary>Withdraws a staged restore.</summary>
    public static void CancelStagedRestore(StoreLocation location) =>
        TryDelete(StagedFile(location));

    /// <summary>
    /// Replaces the database with the staged backup, if one waits. Called at
    /// open, before any connection exists. The replaced database is moved
    /// aside, never deleted.
    /// </summary>
    public static void ApplyStagedRestore(StoreLocation location, TimeProvider clock)
    {
        var staged = StagedFile(location);
        if (!File.Exists(staged))
            return;
        Restore(staged, location, clock);
        TryDelete(staged);
    }

    /// <summary>
    /// Reads a database file's version and contents, after SQLite's own
    /// integrity check. Opened as a plain connection, as the version probe is,
    /// since a WAL file cannot be opened read-only without its
    /// <c>-shm</c>.
    /// </summary>
    public static BackupInspection Inspect(string file, int supportedVersion)
    {
        try
        {
            using var connection = new SqliteConnection(
                new SqliteConnectionStringBuilder { DataSource = file, Pooling = false }.ToString());
            connection.Open();

            // Forces SQLite to read the schema, which is what fails on a file
            // that is not a database.
            using (new SqliteCommand("SELECT COUNT(*) FROM sqlite_master", connection).ExecuteReader()) { }

            var version = Convert.ToInt32(new SqliteCommand("PRAGMA user_version", connection).ExecuteScalar());
            if (version <= 0 || !TableExists(connection, "usage_events"))
                throw new StoreException("this is not a Burnline backup",
                    new StoreFailure.Corrupt());
            if (version > supportedVersion)
                throw new SchemaTooNewException(version, supportedVersion);

            var integrity = ReadAll(connection, "PRAGMA integrity_check");
            if (integrity is not ["ok"])
                throw new StoreException(
                    "the backup is damaged: " + string.Join("; ", integrity.Take(5)),
                    new StoreFailure.Corrupt());

            var events = Convert.ToInt64(new SqliteCommand("SELECT COUNT(*) FROM usage_events", connection).ExecuteScalar());
            // Rollups arrived in version 8; before them, events are all there is.
            var spanSql = TableExists(connection, "usage_rollups")
                ? "SELECT min(bucket) * 900, (max(bucket) + 1) * 900 - 1 FROM usage_rollups"
                : "SELECT min(timestamp), max(timestamp) FROM usage_events";
            long? earliest = null, latest = null;
            using (var span = new SqliteCommand(spanSql, connection))
            using (var reader = span.ExecuteReader())
            {
                if (reader.Read() && !reader.IsDBNull(0))
                {
                    earliest = reader.GetInt64(0);
                    latest = reader.GetInt64(1);
                }
            }
            return new BackupInspection(version, events, earliest, latest);
        }
        catch (SchemaTooNewException)
        {
            throw;
        }
        catch (StoreException)
        {
            throw;
        }
        catch (SqliteException error)
        {
            // SQLITE_NOTADB and SQLITE_CORRUPT both mean the file cannot be
            // read as this store's database; anything else keeps its message.
            if ((int)error.SqliteErrorCode is 11 or 26)
                throw new StoreException($"the file at '{file}' is not a readable database: {error.Message}",
                    new StoreFailure.Corrupt());
            throw new StoreException(error.Message);
        }
    }

    private static bool TableExists(SqliteConnection connection, string table)
    {
        using var command = new SqliteCommand(
            "SELECT EXISTS (SELECT 1 FROM sqlite_master WHERE type = 'table' AND name = $table)", connection);
        command.Parameters.AddWithValue("$table", table);
        return Convert.ToInt64(command.ExecuteScalar()) == 1;
    }

    private static List<string> ReadAll(SqliteConnection connection, string sql)
    {
        using var reader = new SqliteCommand(sql, connection).ExecuteReader();
        var lines = new List<string>();
        while (reader.Read())
            lines.Add(reader.IsDBNull(0) ? "" : reader.GetString(0));
        return lines;
    }

    private static void RemoveCompanions(string file)
    {
        foreach (var suffix in new[] { "-wal", "-shm", "-journal" })
            TryDelete(file + suffix);
    }

    private static void TryDelete(string path)
    {
        try { File.Delete(path); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    private static void TryMoveBack(string destination, string original)
    {
        try
        {
            if (File.Exists(destination))
                File.Move(destination, original);
        }
        catch (IOException) { }
    }

    /// <summary>
    /// <c>burnline-v12-20261031T183000Z-2.sqlite</c>: the version, the moment,
    /// and a suffix only when the same second filled the name already.
    /// </summary>
    [GeneratedRegex(@"^burnline-v([0-9]+)-([0-9]{8}T[0-9]{6}Z)(?:-([0-9]+))?\.sqlite$")]
    private static partial Regex BackupName();
}
