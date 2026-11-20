//
//  BurnlineConnection.cs
//  Burnline (Windows port)
//
//  Copyright (C) 2026 Challapalli Harshavardhan Reddy
//  Licensed under the GNU Affero General Public License v3. See LICENSE and NOTICE.
//

using Microsoft.Data.Sqlite;

namespace BurnlineStore.Database;

/// <summary>
/// The one way this implementation opens the SQLite file, so a reader and
/// the migrator never disagree about the settings: write-ahead logging,
/// checked foreign keys, a busy timeout rather than an error when another
/// process holds the file, and synchronous NORMAL — WAL's usual safe
/// choice. On a file being created, incremental auto-vacuum is set first:
/// journal mode initialises the header the flag lives in, and the flag
/// only takes before that.
/// </summary>
internal static class BurnlineConnection
{
    public static SqliteConnection Open(string databasePath, bool creating)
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

    private static void Execute(SqliteConnection connection, string sql) =>
        new SqliteCommand(sql, connection).ExecuteNonQuery();
}
