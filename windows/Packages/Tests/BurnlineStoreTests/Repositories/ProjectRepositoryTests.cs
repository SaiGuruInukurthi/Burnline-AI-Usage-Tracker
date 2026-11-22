//
//  ProjectRepositoryTests.cs
//  Burnline (Windows port)
//
//  Copyright (C) 2026 Challapalli Harshavardhan Reddy
//  Licensed under the GNU Affero General Public License v3. See LICENSE and NOTICE.
//

using BurnlineCore.Models;
using BurnlineStore.Database;
using BurnlineStore.Ingestion;
using Microsoft.Extensions.Time.Testing;
using Xunit;

namespace BurnlineStoreTests.Repositories;

public sealed class ProjectRepositoryTests : IDisposable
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

    [Fact(DisplayName = "All lists every project, most recently seen first, the lower id breaking ties")]
    public void AllListsEveryProjectMostRecentlySeenFirst()
    {
        using var database = Open();
        var a = Seed(database, "a", 200);
        Seed(database, "b", 300);
        Seed(database, "c", 200);

        var all = database.Projects.All();

        Assert.Equal(3, all.Count);
        // b was seen most recently; a and c share a time, so the lower id leads.
        Assert.Equal("b", all[0].DisplayName);
        Assert.Equal("a", all[1].DisplayName);
        Assert.Equal("c", all[2].DisplayName);
        Assert.Equal("github.com/someone/b", all[0].Identity.Key);
        Assert.Equal(@"C:\work\a", all[1].LastKnownPath);
        Assert.Equal(200, all[1].FirstSeenAtSeconds);
        Assert.Equal(200, all[1].LastSeenAtSeconds);
        Assert.Null(all[0].UserAlias);
        Assert.Null(all[0].MergedIntoId);
    }

    [Fact(DisplayName = "A rename trims the alias, and a blank one restores the derived name")]
    public void ARenameTrimsTheAliasAndABlankOneRestoresTheDerivedName()
    {
        using var database = Open();
        var burnline = Seed(database, "burnline", 200);

        database.Projects.Rename(burnline, "  My App  ");
        Assert.Equal("My App", Assert.Single(database.Projects.All()).UserAlias);
        Assert.Equal("My App", Assert.Single(database.Projects.All()).Name);

        database.Projects.Rename(burnline, "   ");
        Assert.Null(Assert.Single(database.Projects.All()).UserAlias);
        // The display name is the lowercase slug "burnline", which reads as Burnline.
        Assert.Equal("Burnline", Assert.Single(database.Projects.All()).Name);

        database.Projects.Rename(burnline, null);
        Assert.Null(Assert.Single(database.Projects.All()).UserAlias);
    }

    [Fact(DisplayName = "A merge redirects the project and an unmerge restores it, usage untouched")]
    public void AMergeRedirectsAndAnUnmergeRestoresIt()
    {
        using var database = Open();
        var a = Seed(database, "a", 200);
        var b = Seed(database, "b", 300);

        // No usage row is rewritten by a merge, so an unmerge restores the
        // original grouping; the aggregation tests prove that side.
        database.Projects.Merge(a, b);
        Assert.Equal(b, database.Projects.Resolve(a));
        Assert.Equal(b, database.Projects.All().Single(project => project.Id == a).MergedIntoId);
        Assert.Equal(b, database.Projects.Resolve(b));

        database.Projects.Unmerge(a);
        Assert.Equal(a, database.Projects.Resolve(a));
        Assert.Null(database.Projects.All().Single(project => project.Id == a).MergedIntoId);
    }

    [Fact(DisplayName = "A project cannot be merged into itself")]
    public void AProjectCannotBeMergedIntoItself()
    {
        using var database = Open();
        var a = Seed(database, "a", 200);

        var failure = Assert.Throws<StoreException>(() => database.Projects.Merge(a, a));
        Assert.Equal("a project cannot be merged into itself", failure.Message);
    }

    [Fact(DisplayName = "A merge that would make a loop is refused and leaves the target alone")]
    public void AMergeThatWouldMakeALoopIsRefused()
    {
        using var database = Open();
        var a = Seed(database, "a", 200);
        var b = Seed(database, "b", 300);
        database.Projects.Merge(a, b);

        // b groups under nothing; pointing b at a would close the loop.
        var failure = Assert.Throws<StoreException>(() => database.Projects.Merge(b, a));
        Assert.Equal($"merging {b} into {a} would make a loop", failure.Message);
        Assert.Null(database.Projects.All().Single(project => project.Id == b).MergedIntoId);
    }

    [Fact(DisplayName = "Resolve follows a chain of merges to its end")]
    public void ResolveFollowsAChainOfMergesToItsEnd()
    {
        using var database = Open();
        var a = Seed(database, "a", 200);
        var b = Seed(database, "b", 300);
        var c = Seed(database, "c", 100);
        database.Projects.Merge(a, b);
        database.Projects.Merge(b, c);

        Assert.Equal(c, database.Projects.Resolve(a));
        Assert.Equal(c, database.Projects.Resolve(b));
        Assert.Equal(c, database.Projects.Resolve(c));
    }

    [Fact(DisplayName = "Resolve of a missing project returns the id itself")]
    public void ResolveOfAMissingProjectReturnsTheIdItself()
    {
        using var database = Open();

        Assert.Equal(999, database.Projects.Resolve(999));
    }

    [Fact(DisplayName = "A redirect chain longer than thirty-two is refused rather than followed forever")]
    public void ARedirectChainLongerThanThirtyTwoIsRefused()
    {
        using var database = Open();
        var ids = Enumerable.Range(0, 34).Select(index => Seed(database, $"p{index}", 200)).ToArray();
        for (var step = 0; step < 33; step++) database.Projects.Merge(ids[step], ids[step + 1]);

        var failure = Assert.Throws<StoreException>(() => database.Projects.Resolve(ids[0]));
        Assert.Equal($"project {ids[0]} has a redirect chain longer than 32", failure.Message);

        // A merge whose target already sits on a chain that long is refused too.
        var fresh = Seed(database, "fresh", 100);
        Assert.Throws<StoreException>(() => database.Projects.Merge(fresh, ids[0]));
        Assert.Null(database.Projects.All().Single(project => project.Id == fresh).MergedIntoId);
    }

    public void Dispose() => scratch.Dispose();
}
