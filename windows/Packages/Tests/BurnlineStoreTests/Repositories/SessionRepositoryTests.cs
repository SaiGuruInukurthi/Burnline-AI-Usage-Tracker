//
//  SessionRepositoryTests.cs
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

public sealed class SessionRepositoryTests : IDisposable
{
    private readonly TestDirectory scratch = new();

    private BurnlineDatabase Open() =>
        BurnlineDatabase.Open(Path.Combine(scratch.Root, "burnline.sqlite"),
                              new FakeTimeProvider(new DateTimeOffset(2026, 11, 21, 12, 0, 0, TimeSpan.Zero)));

    private static long SeedProject(BurnlineDatabase database) =>
        database.Projects.FindOrCreate(
            new ProjectCandidate(ProjectIdentity.GitRemote("github.com/someone/app"), "app",
                                 @"C:\work\app", true),
            100);

    [Fact(DisplayName = "A session's span widens and its first project stays")]
    public void ASessionSpanWidensAndItsFirstProjectStays()
    {
        using var database = Open();
        var project = SeedProject(database);
        var first = database.Sessions.FindOrCreate("codex", "sess-1", project, 100);
        var second = database.Sessions.FindOrCreate("codex", "sess-1", null, 200);

        Assert.Equal(first, second);
        var session = Assert.Single(database.Sessions.Sessions([first]));
        Assert.Equal("codex", session.Provider);
        Assert.Equal("sess-1", session.SourceSessionId);
        Assert.Equal(project, session.ProjectId);
        Assert.Equal(100, session.StartedAtSeconds);
        Assert.Equal(200, session.EndedAtSeconds);
    }

    [Fact(DisplayName = "Unknown session ids are left out, and none are asked for an empty list")]
    public void UnknownSessionIdsAreLeftOut()
    {
        using var database = Open();
        var known = database.Sessions.FindOrCreate("claude_code", "sess-9", null, 100);

        var session = Assert.Single(database.Sessions.Sessions([known, 999]));

        Assert.Equal("claude_code", session.Provider);
        Assert.Equal("sess-9", session.SourceSessionId);
        Assert.Null(session.ProjectId);
        Assert.Empty(database.Sessions.Sessions([]));
    }

    public void Dispose() => scratch.Dispose();
}
