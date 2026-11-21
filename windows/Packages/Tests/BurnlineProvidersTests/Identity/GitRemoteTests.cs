//
//  GitRemoteTests.cs
//  Burnline (Windows port)
//
//  Copyright (C) 2026 Challapalli Harshavardhan Reddy
//  Licensed under the GNU Affero General Public License v3. See LICENSE and NOTICE.
//

using BurnlineProviders.Identity;
using Xunit;

namespace BurnlineProvidersTests.Identity;

public sealed class GitRemoteTests
{
    public static TheoryData<string, string> Remotes => new()
    {
        // Every form of one remote identifies one project.
        { "git@github.com:owner/repo.git", "github.com/owner/repo" },
        { "ssh://git@github.com:22/owner/repo", "github.com/owner/repo" },
        { "ssh://git@github.com/owner/repo/", "github.com/owner/repo" },
        { "https://user:token@github.com/owner/repo.git/", "github.com/owner/repo" },
        { "https://GitHub.com/Owner/Repo.git", "github.com/owner/repo" },
    };

    [Theory(DisplayName = "every form of one remote normalises to the same identity")]
    [MemberData(nameof(Remotes))]
    public void every_form_of_one_remote_normalises_to_the_same_identity(string url, string expected)
    {
        Assert.Equal(expected, GitRemote.Normalise(url));
    }

    [Fact(DisplayName = "the repository's own name keeps the case its remote gave it")]
    public void the_repository_s_own_name_keeps_the_case_its_remote_gave_it()
    {
        Assert.Equal("Burnline-AI-Usage-Tracker", GitRemote.Name("git@github.com:owner/Burnline-AI-Usage-Tracker.git"));
    }

    [Fact(DisplayName = "a local path is no identity: it names a directory on this machine")]
    public void a_local_path_is_no_identity_it_names_a_directory_on_this_machine()
    {
        Assert.Null(GitRemote.Normalise("file:///c:/repos/demo"));
        Assert.Null(GitRemote.Normalise("c:/repos/demo"));   // a one-letter host is a drive, not a remote
        Assert.Null(GitRemote.Normalise("C:\\repos\\demo"));
        Assert.Null(GitRemote.Normalise("/srv/git/demo.git"));
        Assert.Null(GitRemote.Normalise(""));
    }

    [Fact(DisplayName = "a remote of only a host names no repository")]
    public void a_remote_of_only_a_host_names_no_repository()
    {
        Assert.Null(GitRemote.Normalise("git@github.com:"));
        Assert.Null(GitRemote.Normalise("https://github.com/"));
    }
}
