//
//  CatalogServiceTests.cs
//  Burnline (Windows port)
//
//  Copyright (C) 2026 Challapalli Harshavardhan Reddy
//  Licensed under the GNU Affero General Public License v3. See LICENSE and NOTICE.
//

using BurnlineCore.Models;
using BurnlineStore.Database;
using BurnlineStore.Ingestion;
using BurnlineServices.Aggregation;
using Microsoft.Extensions.Time.Testing;
using Xunit;

namespace BurnlineServicesTests.Aggregation;

public sealed class CatalogServiceTests : IDisposable
{
    private readonly TestDirectory scratch = new();

    private BurnlineDatabase Open() =>
        BurnlineDatabase.Open(Path.Combine(scratch.Root, "burnline.sqlite"),
                              new FakeTimeProvider(new DateTimeOffset(2026, 11, 21, 12, 0, 0, TimeSpan.Zero)));

    private static long Seed(BurnlineDatabase database, string name, long seenAt) =>
        database.Projects.FindOrCreate(
            new ProjectCandidate(ProjectIdentity.GitRemote($"github.com/someone/{name}"), name,
                                 $@"C:\work\{name}", true),
            seenAt);

    [Fact(DisplayName = "Projects lists most recently seen first, named as a person reads them")]
    public void ProjectsListMostRecentlySeenFirstNamedAsAPersonReadsThem()
    {
        using var database = Open();
        Seed(database, "burnline", 300);
        Seed(database, "other-app", 200);

        var projects = new CatalogService(database).Projects();

        Assert.Equal(2, projects.Count);
        Assert.Equal("Burnline", projects[0].Name);
        Assert.Equal("Other App", projects[1].Name);
    }

    [Fact(DisplayName = "Renaming through the service sets the alias, and a blank restores the derived name")]
    public void RenamingThroughTheServiceSetsTheAliasAndABlankRestoresIt()
    {
        using var database = Open();
        var burnline = Seed(database, "burnline", 200);
        var catalog = new CatalogService(database);

        catalog.Rename(burnline, "  My App  ");
        Assert.Equal("My App", catalog.Projects().Single(project => project.Id == burnline).Name);

        catalog.Rename(burnline, " ");
        Assert.Equal("Burnline", catalog.Projects().Single(project => project.Id == burnline).Name);
    }

    [Fact(DisplayName = "Merging through the service redirects, and unmerging restores")]
    public void MergingThroughTheServiceRedirectsAndUnmergingRestores()
    {
        using var database = Open();
        var a = Seed(database, "a", 200);
        var b = Seed(database, "b", 300);
        var catalog = new CatalogService(database);

        catalog.Merge(a, b);
        Assert.Equal(b, database.Projects.Resolve(a));

        catalog.Unmerge(a);
        Assert.Equal(a, database.Projects.Resolve(a));
    }

    [Fact(DisplayName = "A merge that would make a loop is refused through the service")]
    public void AMergeThatWouldMakeALoopIsRefusedThroughTheService()
    {
        using var database = Open();
        var a = Seed(database, "a", 200);
        var b = Seed(database, "b", 300);
        var catalog = new CatalogService(database);
        catalog.Merge(a, b);

        Assert.Throws<StoreException>(() => catalog.Merge(b, a));
    }

    [Fact(DisplayName = "Sessions come back with their provider and their span")]
    public void SessionsComeBackWithTheirProviderAndTheirSpan()
    {
        using var database = Open();
        var project = Seed(database, "app", 100);
        var id = database.Sessions.FindOrCreate("codex", "sess-1", project, 100);
        database.Sessions.FindOrCreate("codex", "sess-1", null, 200);

        var session = Assert.Single(new CatalogService(database).Sessions([id]));

        Assert.Equal("codex", session.Provider);
        Assert.Equal("sess-1", session.SourceSessionId);
        Assert.Equal(project, session.ProjectId);
        Assert.Equal(100, session.StartedAtSeconds);
        Assert.Equal(200, session.EndedAtSeconds);
    }

    public void Dispose() => scratch.Dispose();
}
