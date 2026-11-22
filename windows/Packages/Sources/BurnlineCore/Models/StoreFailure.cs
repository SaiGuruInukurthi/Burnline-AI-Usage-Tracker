//
//  StoreFailure.cs
//  Burnline (Windows port)
//
//  Copyright (C) 2026 Challapalli Harshavardhan Reddy
//  Licensed under the GNU Affero General Public License v3. See LICENSE and NOTICE.
//

namespace BurnlineCore.Models;

/// <summary>
/// Why Burnline's own database could not be opened or written, in the words
/// the interface uses. Every case leaves the database as it was: none is
/// recovered from by starting over empty.
/// </summary>
public abstract record StoreFailure
{
    private StoreFailure() { }

    /// <summary>The disk is full. The write rolled back, and nothing partial was kept.</summary>
    public sealed record DiskFull : StoreFailure;

    /// <summary>The file is not a readable database. It is left exactly as found.</summary>
    public sealed record Corrupt : StoreFailure;

    /// <summary>An update's migration failed and rolled back; the backup was taken just before.</summary>
    public sealed record MigrationFailed(string? BackupPath) : StoreFailure;

    /// <summary>Another copy of Burnline is writing to the database.</summary>
    public sealed record AnotherInstance : StoreFailure;

    /// <summary>A newer Burnline wrote the database, so this one does not read it.</summary>
    public sealed record NewerVersion(int Found, int Supported) : StoreFailure;

    /// <summary>Anything else, with SQLite's own words.</summary>
    public sealed record Other(string Reason) : StoreFailure;

    /// <summary>The failure's headline, as the interface shows it.</summary>
    public string Title => this switch
    {
        DiskFull => "The disk is full",
        Corrupt => "Burnline’s database cannot be read",
        MigrationFailed => "Burnline could not update its database",
        AnotherInstance => "Burnline is already running",
        NewerVersion => "This database is from a newer Burnline",
        _ => "Burnline’s database could not be opened",
    };

    /// <summary>The failure as part of a sentence: "New usage is not being saved: the disk is full."</summary>
    public string Cause => this switch
    {
        DiskFull => "the disk is full",
        Corrupt => "Burnline’s database is damaged",
        MigrationFailed => "an update to Burnline’s database failed",
        AnotherInstance => "another copy of Burnline is writing",
        NewerVersion => "the database is from a newer Burnline",
        _ => ((Other)this).Reason,
    };

    /// <summary>What happened to the user's history, and what they can do.</summary>
    public string Explanation => this switch
    {
        DiskFull =>
            "New usage is not being saved. Nothing already saved was lost, and your provider files are untouched, "
            + "so free some space and try again: everything since will be read.",
        Corrupt =>
            "The file was left exactly as it was found. Restore a backup to carry on; usage still in your "
            + "provider files is read again afterwards.",
        MigrationFailed backupPath =>
            "The update rolled back, so your history is as it was before. "
            + (backupPath.BackupPath is null ? "" : "A copy was taken just before it, and can be restored. ")
            + "Try again, or restore that copy.",
        AnotherInstance =>
            "Only one copy can keep the history at a time. Quit this one; the other carries on.",
        NewerVersion version =>
            $"It was saved by a version that uses database version {version.Found}, and this one reads up to {version.Supported}. "
            + "Opening it here could lose what the newer version recorded, so it was not opened. "
            + "Install the newer Burnline to keep using it.",
        _ => $"SQLite reported: {((Other)this).Reason}. Nothing was changed.",
    };

    /// <summary>Whether restoring a backup is a way out.</summary>
    public bool OffersRestore => this is Corrupt or MigrationFailed;

    /// <summary>Whether trying again, once the cause is dealt with, can work.</summary>
    public bool CanRetry => this is DiskFull or MigrationFailed or Other;
}
