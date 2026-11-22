//
//  Project.cs
//  Burnline (Windows port)
//
//  Copyright (C) 2026 Challapalli Harshavardhan Reddy
//  Licensed under the GNU Affero General Public License v3. See LICENSE and NOTICE.
//

namespace BurnlineCore.Models;

/// <summary>
/// A project usage is grouped by: what its identity called it, where it was
/// last seen, the user's own name for it, and the project it was merged into
/// if any. Rows are never rewritten by a merge, so unmerge restores exactly.
/// </summary>
public sealed record Project(
    long Id,
    ProjectIdentity Identity,
    string DisplayName,
    string? UserAlias,
    string? LastKnownPath,
    long? MergedIntoId,
    long FirstSeenAtSeconds,
    long LastSeenAtSeconds)
{
    /// <summary>What the interface shows: the user's alias when they set one.</summary>
    public string Name => UserAlias ?? DerivedName;

    /// <summary>The name its identity gave it, made readable.</summary>
    public string DerivedName => ProjectName.Readable(DisplayName, LastKnownPath);
}

/// <summary>
/// A session, identified by the provider's own id. Later sightings widen
/// its time span rather than replacing it.
/// </summary>
public sealed record Session(
    long Id,
    string Provider,
    string SourceSessionId,
    long? ProjectId,
    long StartedAtSeconds,
    long? EndedAtSeconds);
