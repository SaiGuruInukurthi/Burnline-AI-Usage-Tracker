//
//  MigrationException.cs
//  Burnline (Windows port)
//
//  Copyright (C) 2026 Challapalli Harshavardhan Reddy
//  Licensed under the GNU Affero General Public License v3. See LICENSE and NOTICE.
//

namespace BurnlineStore.Schema;

/// <summary>
/// A migration failed and rolled back. The database is still at
/// <see cref="FromVersion"/>, and <see cref="BackupPath"/> holds a copy taken
/// just before the pass, when one was taken. Carries what the interface needs
/// to explain the failure and offer the way back.
/// </summary>
public sealed class MigrationException : SchemaException
{
    public int FromVersion { get; }
    public string? BackupPath { get; }

    public MigrationException(int fromVersion, string? backupPath, string reason) : base(reason)
    {
        FromVersion = fromVersion;
        BackupPath = backupPath;
    }
}
