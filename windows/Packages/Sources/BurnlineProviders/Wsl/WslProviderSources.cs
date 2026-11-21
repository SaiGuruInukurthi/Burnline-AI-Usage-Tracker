//
//  WslProviderSources.cs
//  Burnline (Windows port)
//
//  Copyright (C) 2026 Challapalli Harshavardhan Reddy
//  Licensed under the GNU Affero General Public License v3. See LICENSE and NOTICE.
//

using BurnlineProviders.Adapter;
using BurnlineProviders.Claude;
using BurnlineProviders.Codex;
using BurnlineProviders.Identity;

namespace BurnlineProviders.Wsl;

/// <summary>
/// One distribution's one user as a source of history: the adapter that
/// reads their homes through the distro's share.
/// </summary>
public sealed record WslProviderSource(string Distro, string User, IUsageProviderAdapter Adapter);

/// <summary>
/// The outcome of one discovery pass: adapters for every chosen
/// distribution that runs, and the chosen ones that do not — for the
/// message the interface owes their owner: not running; read when it next
/// runs.
/// </summary>
public sealed record WslDiscoveryResult(IReadOnlyList<WslProviderSource> Sources,
                                        IReadOnlyList<string> StoppedChosen);

/// <summary>
/// Turns the chosen distributions into adapters on their shares. A pass is
/// a snapshot for onboarding, settings and a sync's start — not something
/// to run on every sweep, because learning a distribution's environment
/// means asking a shell inside it.
/// </summary>
public static class WslProviderSources
{
    public static WslDiscoveryResult Create(IReadOnlySet<string> chosen, IWslDistroSource distros,
                                            IWslDistroEnvSource env, Func<string, string>? shareRootOf = null)
    {
        shareRootOf ??= WslShare.Root;
        var list = distros.List();
        // One identity resolver per pass, as one sync would see it: a project
        // used from Windows and from WSL is one project only through its git
        // remote, and a shared resolver keeps that walk honest.
        var resolver = new ProjectIdentityResolver();

        var sources = new List<WslProviderSource>();
        var stopped = new List<string>();
        foreach (var distro in list)
        {
            if (!chosen.Contains(distro.Name)) continue;
            if (!distro.IsRunning)
            {
                stopped.Add(distro.Name); // named, never touched: its share would boot it
                continue;
            }
            foreach (var homes in WslHomeResolution.Resolve(shareRootOf(distro.Name), distro, env))
            {
                if (homes.CodexHome is { } codex)
                    sources.Add(new WslProviderSource(distro.Name, homes.User, new CodexAdapter([codex], resolver)));
                if (homes.ClaudeHome is { } claude)
                    sources.Add(new WslProviderSource(distro.Name, homes.User,
                        new ClaudeCodeAdapter([Path.Combine(claude, "projects")], resolver)));
            }
        }

        // A chosen distribution that is no longer installed reads as not
        // running too: nothing will see it again until it returns.
        var installed = list.Select(distro => distro.Name).ToHashSet(StringComparer.Ordinal);
        stopped.AddRange(chosen.Where(name => !installed.Contains(name)));

        stopped.Sort(StringComparer.Ordinal);
        return new WslDiscoveryResult(sources, stopped);
    }
}
