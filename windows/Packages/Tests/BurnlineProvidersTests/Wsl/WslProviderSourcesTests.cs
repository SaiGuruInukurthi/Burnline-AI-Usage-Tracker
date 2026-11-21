//
//  WslProviderSourcesTests.cs
//  Burnline (Windows port)
//
//  Copyright (C) 2026 Challapalli Harshavardhan Reddy
//  Licensed under the GNU Affero General Public License v3. See LICENSE and NOTICE.
//

using BurnlineProviders.Claude;
using BurnlineProviders.Codex;
using BurnlineProviders.Wsl;
using Xunit;

namespace BurnlineProvidersTests.Wsl;

public sealed class WslProviderSourcesTests : IDisposable
{
    private readonly TestDirectory scratch = new();
    private readonly FakeDistros distros = new();
    private readonly FakeEnv env = new();

    public void Dispose() => scratch.Dispose();

    private string RootOf(string distro) => Path.Combine(scratch.Root, "shares", distro);

    private string InDistro(params string[] parts) =>
        Path.Combine([scratch.Root, "shares", .. parts]);

    /// <summary>One user with one Codex rollout and one Claude transcript on their share.</summary>
    private void AliceTree(string distro)
    {
        var sessions = InDistro(distro, "home", "alice", ".codex", "sessions");
        Directory.CreateDirectory(sessions);
        File.WriteAllText(Path.Combine(sessions, "rollout-a.jsonl"), "{}");
        var projects = InDistro(distro, "home", "alice", ".claude", "projects", "proj");
        Directory.CreateDirectory(projects);
        File.WriteAllText(Path.Combine(projects, "session-b.jsonl"), "{}");
    }

    [Fact(DisplayName = "A chosen running distribution becomes adapters on its share")]
    public void a_chosen_running_distribution_becomes_adapters_on_its_share()
    {
        distros.Distros.Add(new WslDistro("Ubuntu", IsRunning: true, IsDefault: true));
        AliceTree("Ubuntu");
        var chosen = new HashSet<string> { "Ubuntu" };

        var result = WslProviderSources.Create(chosen, distros, env, RootOf);

        Assert.Empty(result.StoppedChosen);
        Assert.Equal("codex", result.Sources[0].Adapter.Provider);
        Assert.Equal("claude_code", result.Sources[1].Adapter.Provider);
        Assert.Equal("alice", result.Sources[0].User);

        var codex = Assert.IsType<CodexAdapter>(result.Sources[0].Adapter);
        Assert.Equal([InDistro("Ubuntu", "home", "alice", ".codex", "sessions", "rollout-a.jsonl")],
                     codex.SourceFiles());

        var claude = Assert.IsType<ClaudeCodeAdapter>(result.Sources[1].Adapter);
        Assert.Equal([InDistro("Ubuntu", "home", "alice", ".claude", "projects", "proj", "session-b.jsonl")],
                     claude.SourceFiles());
    }

    [Fact(DisplayName = "A chosen stopped distribution yields no source and reads as not running")]
    public void a_chosen_stopped_distribution_yields_no_source_and_reads_as_not_running()
    {
        distros.Distros.Add(new WslDistro("Ubuntu", IsRunning: false, IsDefault: true));
        // The folders exist on purpose: an empty answer proves the share was
        // never touched, because a read would have found alice's files.
        AliceTree("Ubuntu");
        var chosen = new HashSet<string> { "Ubuntu" };

        var result = WslProviderSources.Create(chosen, distros, env, RootOf);

        Assert.Empty(result.Sources);
        Assert.Equal(["Ubuntu"], result.StoppedChosen);
        Assert.Equal(0, env.Calls);
    }

    [Fact(DisplayName = "A distribution nobody chose is left alone")]
    public void a_distribution_nobody_chose_is_left_alone()
    {
        distros.Distros.Add(new WslDistro("Ubuntu", IsRunning: true, IsDefault: true));
        AliceTree("Ubuntu");

        var result = WslProviderSources.Create(new HashSet<string>(), distros, env, RootOf);

        Assert.Empty(result.Sources);
        Assert.Empty(result.StoppedChosen);
    }

    [Fact(DisplayName = "A chosen distribution that is no longer installed reads as not running")]
    public void a_chosen_distribution_that_is_no_longer_installed_reads_as_not_running()
    {
        distros.Distros.Add(new WslDistro("Ubuntu", IsRunning: true, IsDefault: true));
        var chosen = new HashSet<string> { "Ghost" };

        var result = WslProviderSources.Create(chosen, distros, env, RootOf);

        Assert.Empty(result.Sources);
        Assert.Equal(["Ghost"], result.StoppedChosen);
    }

    [Fact(DisplayName = "Two users in one distribution each become sources")]
    public void two_users_in_one_distribution_each_become_sources()
    {
        distros.Distros.Add(new WslDistro("Ubuntu", IsRunning: true, IsDefault: true));
        Directory.CreateDirectory(InDistro("Ubuntu", "home", "alice", ".codex"));
        Directory.CreateDirectory(InDistro("Ubuntu", "home", "bob", ".codex"));

        var result = WslProviderSources.Create(new HashSet<string> { "Ubuntu" }, distros, env, RootOf);

        Assert.Equal(["alice", "bob"], result.Sources.Select(source => source.User).ToList());
        Assert.All(result.Sources, source => Assert.Equal("codex", source.Adapter.Provider));
    }

    private sealed class FakeDistros : IWslDistroSource
    {
        public List<WslDistro> Distros { get; } = new();

        public IReadOnlyList<WslDistro> List() => Distros;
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
