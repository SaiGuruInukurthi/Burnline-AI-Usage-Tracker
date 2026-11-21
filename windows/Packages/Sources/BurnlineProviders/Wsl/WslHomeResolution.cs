//
//  WslHomeResolution.cs
//  Burnline (Windows port)
//
//  Copyright (C) 2026 Challapalli Harshavardhan Reddy
//  Licensed under the GNU Affero General Public License v3. See LICENSE and NOTICE.
//

namespace BurnlineProviders.Wsl;

/// <summary>
/// One user's provider homes inside a distribution, in Windows spelling:
/// the share paths Burnline reads. A null home means that user has none
/// there, which is a fact about the machine, not an error.
/// </summary>
public sealed record WslUserHomes(string Distro, string User, string HomeLinuxPath,
                                   string? CodexHome, string? ClaudeHome);

/// <summary>
/// Finds the homes inside a running distribution. The default user's
/// <c>CODEX_HOME</c> and <c>CLAUDE_CONFIG_DIR</c>, when the distribution
/// sets them, replace the usual folders; every other user keeps theirs.
/// Only folders that exist are reported, and the share of a stopped
/// distribution is never touched, because touching it boots the
/// distribution.
/// </summary>
public static class WslHomeResolution
{
    public static IReadOnlyList<WslUserHomes> Resolve(string shareRoot, WslDistro distro,
                                                      IWslDistroEnvSource env)
    {
        if (!distro.IsRunning) return [];

        var codexEnv = Value(env, distro.Name, "CODEX_HOME");
        var claudeEnv = Value(env, distro.Name, "CLAUDE_CONFIG_DIR");
        var homeEnv = Value(env, distro.Name, "HOME");

        var homes = new List<WslUserHomes>();
        foreach (var directory in HomeDirectories(shareRoot))
        {
            var user = Path.GetFileName(directory.TrimEnd(Path.DirectorySeparatorChar));
            var homeLinux = "/home/" + user;
            var isDefaultUser = homeEnv is not null && SamePath(homeLinux, homeEnv);
            homes.Add(new WslUserHomes(
                distro.Name,
                user,
                homeLinux,
                Home(shareRoot, directory, ".codex", isDefaultUser ? codexEnv : null, homeEnv),
                Home(shareRoot, directory, ".claude", isDefaultUser ? claudeEnv : null, homeEnv)));
        }

        // The default user may live outside /home — root, most commonly —
        // and enumerating /home would never meet them.
        if (homeEnv is { } home && !home.TrimEnd('/').StartsWith("/home/", StringComparison.Ordinal))
        {
            var trimmedHome = home.TrimEnd('/');
            var user = trimmedHome.TrimStart('/');
            homes.Add(new WslUserHomes(
                distro.Name,
                user,
                trimmedHome,
                Home(shareRoot, shareRoot, ".codex", codexEnv ?? trimmedHome + "/.codex", trimmedHome),
                Home(shareRoot, shareRoot, ".claude", claudeEnv ?? trimmedHome + "/.claude", trimmedHome)));
        }

        return homes
            .Where(home => home.CodexHome is not null || home.ClaudeHome is not null)
            .OrderBy(home => home.User, StringComparer.Ordinal)
            .ToList();
    }

    /// <summary>
    /// One provider's home for one user: the default user's override when
    /// they set one, else the usual folder; only when it exists.
    /// </summary>
    private static string? Home(string shareRoot, string userDirectory, string folder,
                                string? overrideLinuxPath, string? homeLinux)
    {
        var linux = Expanded(overrideLinuxPath, homeLinux);
        if (linux is not null) return Existing(WslShare.Translate(shareRoot, linux));
        return Existing(Path.Combine(userDirectory, folder));
    }

    /// <summary>
    /// A tilde in an override expands against the default user's home;
    /// without that home the override is not understood, and the usual
    /// folder stands.
    /// </summary>
    private static string? Expanded(string? value, string? homeLinux) =>
        value is null ? null
        : value.StartsWith('~') ? homeLinux is null ? null : homeLinux + value[1..]
        : value;

    private static string? Existing(string? path) =>
        path is not null && Directory.Exists(path) ? path : null;

    private static string? Value(IWslDistroEnvSource env, string distro, string name) =>
        env.TryGetValue(distro, name, out var value) && !string.IsNullOrEmpty(value) ? value : null;

    private static bool SamePath(string left, string right) =>
        left.TrimEnd('/') == right.TrimEnd('/');

    private static IReadOnlyList<string> HomeDirectories(string shareRoot)
    {
        var home = Path.Combine(shareRoot, "home");
        try
        {
            return Directory.EnumerateDirectories(home).ToList();
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // No /home to list, or it cannot be read this moment: the
            // distribution still yields whatever its environment says.
            return [];
        }
    }
}
