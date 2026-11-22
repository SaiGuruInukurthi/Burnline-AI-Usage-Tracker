//
//  ProjectModelTests.cs
//  Burnline (Windows port)
//
//  Copyright (C) 2026 Challapalli Harshavardhan Reddy
//  Licensed under the GNU Affero General Public License v3. See LICENSE and NOTICE.
//

using BurnlineCore.Models;
using Xunit;

namespace BurnlineCoreTests.Models;

/// <summary>
/// A project shows the user's own name when they set one, and otherwise
/// the readable form of the name its identity gave it.
/// </summary>
public sealed class ProjectModelTests
{
    private static Project ProjectOf(string displayName, string? alias = null, string? path = null) =>
        new(7, ProjectIdentity.GitRemote("github.com/someone/burnline"), displayName, alias,
            path, null, 0, 0);

    [Fact(DisplayName = "the user's alias is the name; the derived one waits behind it")]
    public void TheUsersAliasIsTheName()
    {
        Assert.Equal("my tracker", ProjectOf("burnline-ai-usage-tracker", "my tracker").Name);
        Assert.Equal("Burnline Ai Usage Tracker",
                     ProjectOf("burnline-ai-usage-tracker").Name);
    }

    [Fact(DisplayName = "a lowercased remote name borrows the folder's case")]
    public void ALowercasedRemoteNameBorrowsTheFoldersCase()
    {
        var project = ProjectOf("burnline", path: @"C:\work\Burnline");

        Assert.Equal("Burnline", project.DerivedName);
    }
}
