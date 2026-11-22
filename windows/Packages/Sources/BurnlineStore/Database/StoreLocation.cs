//
//  StoreLocation.cs
//  Burnline (Windows port)
//
//  Copyright (C) 2026 Challapalli Harshavardhan Reddy
//  Licensed under the GNU Affero General Public License v3. See LICENSE and NOTICE.
//

namespace BurnlineStore.Database;

/// <summary>
/// Where the database, its lock, and its backups live. Injected, so tests use a
/// temporary directory and the app uses AppData.
/// </summary>
public sealed record StoreLocation(string Directory, string DatabaseName = "burnline.sqlite")
{
    public const string DefaultDatabaseName = "burnline.sqlite";
    internal const string LockName = "burnline.sqlite.lock";
    internal const string BackupsName = "Backups";

    /// <summary><c>%AppData%\Burnline</c>, where the app keeps its data.</summary>
    public static StoreLocation ApplicationData => new(
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Burnline"));

    public string DatabaseFile => Path.Combine(Directory, DatabaseName);
    public string BackupsDirectory => Path.Combine(Directory, BackupsName);
    internal string LockFile => Path.Combine(Directory, LockName);

    /// <summary>
    /// SQLite's companion files in WAL mode. They belong to the database and
    /// move with it.
    /// </summary>
    internal IReadOnlyList<string> CompanionFiles =>
        new[] { "-wal", "-shm" }.Select(suffix => Path.Combine(Directory, DatabaseName + suffix)).ToList();
}
