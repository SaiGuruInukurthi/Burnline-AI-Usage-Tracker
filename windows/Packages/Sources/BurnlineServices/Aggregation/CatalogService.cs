//
//  CatalogService.cs
//  Burnline (Windows port)
//
//  Copyright (C) 2026 Challapalli Harshavardhan Reddy
//  Licensed under the GNU Affero General Public License v3. See LICENSE and NOTICE.
//

using BurnlineCore.Models;
using BurnlineStore.Database;

namespace BurnlineServices.Aggregation;

/// <summary>
/// The projects and sessions usage is grouped by, for the detail views: what
/// they are called, where they were seen, and the user's corrections to them.
///
/// Renaming and merging change only the project rows. Usage is never
/// rewritten, so a merge is undone by <see cref="Unmerge"/> exactly.
/// </summary>
public sealed class CatalogService(BurnlineDatabase database)
{
    /// <summary>Every project, merged ones included, most recently seen first.</summary>
    public IReadOnlyList<Project> Projects() => database.Projects.All();

    /// <summary>Names the project as the user calls it; null or blank restores the derived name.</summary>
    public void Rename(long project, string? alias) => database.Projects.Rename(project, alias);

    /// <summary>Redirects the project into the target; usage rows are never rewritten.</summary>
    public void Merge(long project, long target) => database.Projects.Merge(project, target);

    /// <summary>Drops the redirect, so the project groups by itself again.</summary>
    public void Unmerge(long project) => database.Projects.Unmerge(project);

    /// <summary>The sessions with these ids, in no particular order; unknown ids are left out.</summary>
    public IReadOnlyList<Session> Sessions(IReadOnlyCollection<long> ids) =>
        database.Sessions.Sessions(ids);
}
