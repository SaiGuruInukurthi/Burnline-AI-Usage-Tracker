//
//  Maintenance.cs
//  Burnline (Windows port)
//
//  Copyright (C) 2026 Challapalli Harshavardhan Reddy
//  Licensed under the GNU Affero General Public License v3. See LICENSE and NOTICE.
//

using BurnlineStore.Database;
using Microsoft.Data.Sqlite;

namespace BurnlineStore.Compaction;

/// <summary>What one maintenance pass did, for diagnostics.</summary>
public sealed record MaintenanceReport(int ParserErrorsRemoved, int PagesReclaimed);

/// <summary>
/// Keeping a lifetime database small and quick without dropping a fact. Every
/// step works in short transactions, so ingestion keeps writing while it
/// runs; none rewrites the whole file.
/// </summary>
public sealed class Maintenance
{
    /// <summary>Parser errors are diagnostics, kept for this long.</summary>
    public const long ParserErrorRetentionSeconds = 90 * 86_400L;

    private readonly BurnlineDatabase database;

    public Maintenance(BurnlineDatabase database) => this.database = database;

    /// <summary>For the app's quit: fast, and skipped on failure.</summary>
    public void AtQuit()
    {
        try
        {
            using var optimize = new SqliteCommand("PRAGMA optimize", database.Connection);
            optimize.ExecuteNonQuery();
        }
        catch (SqliteException)
        {
            // Quit must never hang on a store that has just failed; the next
            // launch's maintenance pass does this again properly.
        }
    }

    /// <summary>Prunes old parser errors, returns free pages to the disk, and
    /// lets SQLite refresh its planner statistics. Run daily and at
    /// quit.</summary>
    public MaintenanceReport Run()
    {
        var cutoff = database.NowEpochSeconds - ParserErrorRetentionSeconds;
        var removed = database.Write((connection, transaction) =>
        {
            using var prune = new SqliteCommand(
                "DELETE FROM parser_errors WHERE occurred_at < $cutoff", connection, transaction);
            prune.Parameters.AddWithValue("$cutoff", cutoff);
            return prune.ExecuteNonQuery();
        });

        var pages = new Compactor(database).ReclaimSpace();

        // The planner-statistics statement refuses to run inside a
        // transaction; it holds none of its own and takes milliseconds.
        using (var optimize = new SqliteCommand("PRAGMA optimize", database.Connection))
            optimize.ExecuteNonQuery();

        return new MaintenanceReport(removed, pages);
    }
}
