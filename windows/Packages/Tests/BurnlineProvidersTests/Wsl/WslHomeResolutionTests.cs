//
//  WslHomeResolutionTests.cs
//  Burnline (Windows port)
//
//  Copyright (C) 2026 Challapalli Harshavardhan Reddy
//  Licensed under the GNU Affero General Public License v3. See LICENSE and NOTICE.
//

using BurnlineProviders.Wsl;
using Xunit;

namespace BurnlineProvidersTests.Wsl;

public sealed class WslHomeResolutionTests : IDisposable
{
    private readonly TestDirectory scratch = new();
    private readonly FakeEnv env = new();

    public void Dispose() => scratch.Dispose();

    private static WslDistro Running(string name = "Ubuntu") => new(name, IsRunning: true, IsDefault: false);

    private void Folder(params string[] parts) =>
        Directory.CreateDirectory(Path.Combine([scratch.Root, .. parts]));

    [Fact(DisplayName = "Every user's provider folders become their homes")]
    public void every_users_provider_folders_become_their_homes()
    {
        Folder("home", "alice", ".codex");
        Folder("home", "alice", ".claude");
        Folder("home", "bob", ".codex");
        Folder("home", "carol");

        var homes = WslHomeResolution.Resolve(scratch.Root, Running(), env);

        Assert.Equal(["alice", "bob"], homes.Select(home => home.User).ToList());
        Assert.Equal("/home/alice", homes[0].HomeLinuxPath);
        Assert.EndsWith(@"\home\alice\.codex", homes[0].CodexHome);
        Assert.EndsWith(@"\home\alice\.claude", homes[0].ClaudeHome);
        Assert.EndsWith(@"\home\bob\.codex", homes[1].CodexHome);
        Assert.Null(homes[1].ClaudeHome);
        // The environment is asked once per variable, not once per user.
        Assert.Equal(3, env.Calls);
    }

    [Fact(DisplayName = "The default user's CODEX_HOME replaces their usual folder")]
    public void the_default_users_codex_home_replaces_their_usual_folder()
    {
        env.Values["Ubuntu|CODEX_HOME"] = "/opt/codexdata";
        env.Values["Ubuntu|HOME"] = "/home/alice";
        Folder("home", "alice", ".codex");
        Folder("opt", "codexdata");
        Folder("home", "bob", ".codex");

        var homes = WslHomeResolution.Resolve(scratch.Root, Running(), env);

        var alice = homes.Single(home => home.User == "alice");
        Assert.EndsWith(@"\opt\codexdata", alice.CodexHome);
        Assert.Null(alice.ClaudeHome); // no .claude folder exists: a fact, not an error
        var bob = homes.Single(home => home.User == "bob");
        Assert.EndsWith(@"\home\bob\.codex", bob.CodexHome);
    }

    [Fact(DisplayName = "A home that does not exist is no home, not an error")]
    public void a_home_that_does_not_exist_is_no_home_not_an_error()
    {
        env.Values["Ubuntu|CODEX_HOME"] = "/gone";
        env.Values["Ubuntu|HOME"] = "/home/alice";
        Folder("home", "alice", ".claude");

        var homes = WslHomeResolution.Resolve(scratch.Root, Running(), env);

        var alice = Assert.Single(homes);
        Assert.Null(alice.CodexHome);
        Assert.EndsWith(@"\home\alice\.claude", alice.ClaudeHome);
    }

    [Fact(DisplayName = "A tilde CODEX_HOME expands against the default user's home")]
    public void a_tilde_codex_home_expands_against_the_default_users_home()
    {
        env.Values["Ubuntu|CODEX_HOME"] = "~/.codex-custom";
        env.Values["Ubuntu|HOME"] = "/home/alice";
        Folder("home", "alice", ".codex-custom");

        var homes = WslHomeResolution.Resolve(scratch.Root, Running(), env);

        var alice = Assert.Single(homes);
        Assert.EndsWith(@"\home\alice\.codex-custom", alice.CodexHome);
    }

    [Fact(DisplayName = "A default user outside /home still gets their homes")]
    public void a_default_user_outside_home_still_gets_their_homes()
    {
        env.Values["Ubuntu|HOME"] = "/root";
        Folder("root", ".codex");
        Folder("root", ".claude");

        var homes = WslHomeResolution.Resolve(scratch.Root, Running(), env);

        var root = Assert.Single(homes);
        Assert.Equal("root", root.User);
        Assert.Equal("/root", root.HomeLinuxPath);
        Assert.EndsWith(@"\root\.codex", root.CodexHome);
        Assert.EndsWith(@"\root\.claude", root.ClaudeHome);
    }

    [Fact(DisplayName = "A stopped distribution is never read, even though its folders exist")]
    public void a_stopped_distribution_is_never_read_even_though_its_folders_exist()
    {
        // The folders exist on purpose: an empty answer proves the share was
        // never touched, because a read would have found alice.
        Folder("home", "alice", ".codex");
        Folder("home", "alice", ".claude");
        var stopped = new WslDistro("Ubuntu", IsRunning: false, IsDefault: false);

        var homes = WslHomeResolution.Resolve(scratch.Root, stopped, env);

        Assert.Empty(homes);
        // Nothing was asked and nothing was read: a process inside the
        // distribution would have booted it.
        Assert.Equal(0, env.Calls);
    }

    // MARK: The share's spelling

    [Theory(DisplayName = "Linux paths gain their Windows spelling under the share")]
    [InlineData("/home/u/.codex", @"\\wsl.localhost\Ubuntu\home\u\.codex")]
    [InlineData("foo", @"\\wsl.localhost\Ubuntu\foo")]
    [InlineData("", null)]
    public void linux_paths_gain_their_windows_spelling_under_the_share(string linux, string? expected)
    {
        Assert.Equal(expected, WslShare.FromLinuxPath("Ubuntu", linux));
    }

    [Fact(DisplayName = "A tilde value has no spelling until the caller expands it")]
    public void a_tilde_value_has_no_spelling_until_the_caller_expands_it()
    {
        Assert.Null(WslShare.FromLinuxPath("Ubuntu", "~/.codex"));
        Assert.Null(WslShare.FromLinuxPath("Ubuntu", null));
    }

    private sealed class FakeEnv : IWslDistroEnvSource
    {
        public Dictionary<string, string?> Values { get; } = new(StringComparer.Ordinal);
        public int Calls { get; private set; }

        public bool TryGetValue(string distro, string name, out string? value)
        {
            Calls++;
            return Values.TryGetValue($"{distro}|{name}", out value) && value is not null;
        }
    }
}
