//
//  ProjectIdentityResolverTests.cs
//  Burnline (Windows port)
//
//  Copyright (C) 2026 Challapalli Harshavardhan Reddy
//  Licensed under the GNU Affero General Public License v3. See LICENSE and NOTICE.
//

using BurnlineCore.Models;
using BurnlineProviders.Identity;
using Xunit;

namespace BurnlineProvidersTests.Identity;

public sealed class ProjectIdentityResolverTests
{
    private static string Directory(TestDirectory scratch, params string[] segments)
    {
        var path = Path.Combine(scratch.Root, Path.Combine(segments));
        System.IO.Directory.CreateDirectory(path);
        return path;
    }

    private static void WriteConfig(string repository, string contents)
    {
        System.IO.Directory.CreateDirectory(Path.Combine(repository, ".git"));
        File.WriteAllText(Path.Combine(repository, ".git", "config"), contents);
    }

    [Fact(DisplayName = "a directory outside any repository is its own project, hashed from its path")]
    public void a_directory_outside_any_repository_is_its_own_project_hashed_from_its_path()
    {
        using var scratch = new TestDirectory();
        var working = Directory(scratch, "plain");
        var candidate = ProjectIdentityResolver.Resolve(working);

        Assert.Equal(ProjectIdentityKind.Path, candidate.Identity.Kind);
        Assert.Equal(ProjectIdentityResolver.Hash(working), candidate.Identity.Key);
        Assert.Equal("plain", candidate.DisplayName);
        Assert.True(candidate.DirectoryExists);
    }

    [Fact(DisplayName = "EC-P1 a repository with a remote is identified by that remote")]
    public void a_repository_with_a_remote_is_identified_by_that_remote()
    {
        using var scratch = new TestDirectory();
        var working = Directory(scratch, "repo", "package");
        WriteConfig(Path.Combine(scratch.Root, "repo"),
            "[remote \"origin\"]\n\turl = git@github.com:owner/demo.git\n[branch]\nname = main\n");

        var candidate = ProjectIdentityResolver.Resolve(working);

        Assert.Equal("github.com/owner/demo", candidate.Identity.Key);
        Assert.Equal(ProjectIdentityKind.GitRemote, candidate.Identity.Kind);
        Assert.Equal("demo", candidate.DisplayName);
        Assert.Equal(Path.Combine(scratch.Root, "repo"), candidate.Path);
    }

    [Fact(DisplayName = "the origin remote wins over an earlier one")]
    public void the_origin_remote_wins_over_an_earlier_one()
    {
        using var scratch = new TestDirectory();
        var working = Directory(scratch, "repo");
        WriteConfig(working, "[remote \"upstream\"]\nurl = https://github.com/other/clone\n[remote \"origin\"]\nurl = https://github.com/owner/demo.git\n");

        Assert.Equal("github.com/owner/demo", ProjectIdentityResolver.Resolve(working).Identity.Key);
    }

    [Fact(DisplayName = "a repository without a remote is identified by its root")]
    public void a_repository_without_a_remote_is_identified_by_its_root()
    {
        using var scratch = new TestDirectory();
        var working = Directory(scratch, "repo", "sub");
        WriteConfig(Path.Combine(scratch.Root, "repo"), "[core]\nrepositoryformatversion = 0\n");

        var candidate = ProjectIdentityResolver.Resolve(working);

        Assert.Equal(ProjectIdentityKind.GitRoot, candidate.Identity.Kind);
        Assert.Equal(ProjectIdentityResolver.Hash(Path.Combine(scratch.Root, "repo")), candidate.Identity.Key);
        Assert.Equal("repo", candidate.DisplayName);
    }

    [Fact(DisplayName = "a linked worktree resolves to the main repository, so every worktree is one project")]
    public void a_linked_worktree_resolves_to_the_main_repository_so_every_worktree_is_one_project()
    {
        using var scratch = new TestDirectory();
        var main = Directory(scratch, "main");
        WriteConfig(main, "[remote \"origin\"]\nurl = https://github.com/owner/demo.git\n");
        var worktreeGit = Path.Combine(scratch.Root, "main", ".git", "worktrees", "wt");
        System.IO.Directory.CreateDirectory(worktreeGit);
        File.WriteAllText(Path.Combine(worktreeGit, "commondir"), "../..");
        var working = Directory(scratch, "linked");
        File.WriteAllText(Path.Combine(working, ".git"), $"gitdir: {worktreeGit}");

        var candidate = ProjectIdentityResolver.Resolve(working);

        Assert.Equal("github.com/owner/demo", candidate.Identity.Key);
        Assert.Equal(main, candidate.Path);
    }

    [Fact(DisplayName = "a vanished directory still resolves to its repository, marked gone")]
    public void a_vanished_directory_still_resolves_to_its_repository_marked_gone()
    {
        using var scratch = new TestDirectory();
        var repository = Directory(scratch, "repo");
        WriteConfig(repository, "[remote \"origin\"]\nurl = git@github.com:owner/demo.git\n");
        var vanished = Path.Combine(repository, "deleted", "sub");

        var candidate = ProjectIdentityResolver.Resolve(vanished);

        Assert.Equal("github.com/owner/demo", candidate.Identity.Key);
        Assert.False(candidate.DirectoryExists);
    }

    [Fact(DisplayName = "results are cached within a sync, and a new sync clears the cache")]
    public void results_are_cached_within_a_sync_and_a_new_sync_clears_the_cache()
    {
        using var scratch = new TestDirectory();
        var working = Directory(scratch, "repo");
        var resolver = new ProjectIdentityResolver();

        var before = resolver.Candidate(working);
        Assert.Equal(ProjectIdentityKind.Path, before.Identity.Kind);

        WriteConfig(working, "[remote \"origin\"]\nurl = git@github.com:owner/demo.git\n");
        var cached = resolver.Candidate(working);
        Assert.Equal(ProjectIdentityKind.Path, cached.Identity.Kind);

        resolver.ClearCache();
        var fresh = resolver.Candidate(working);
        Assert.Equal("github.com/owner/demo", fresh.Identity.Key);
    }
}
