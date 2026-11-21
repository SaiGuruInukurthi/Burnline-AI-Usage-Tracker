//
//  ProviderHomes.cs
//  Burnline (Windows port)
//
//  Copyright (C) 2026 Challapalli Harshavardhan Reddy
//  Licensed under the GNU Affero General Public License v3. See LICENSE and NOTICE.
//

namespace BurnlineProviders.Adapter;

/// <summary>
/// Every place a provider's tool keeps history on this machine. The
/// command-line tools and their editor front ends share one home each, so a
/// lifetime total reads that home. WSL homes are added by the WSL layer, not
/// here: they are read through the distro's own filesystem, and a native home
/// and a WSL home are never the same directory.
/// </summary>
public static class ProviderHomes
{
    public static string User => Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

    /// <summary><c>CLAUDE_CONFIG_DIR</c> or <c>%USERPROFILE%\.claude</c>.</summary>
    public static IReadOnlyList<string> Claude(IReadOnlyDictionary<string, string?> environment) =>
        [Home(environment, "CLAUDE_CONFIG_DIR", ".claude")];

    /// <summary><c>CODEX_HOME</c> or <c>%USERPROFILE%\.codex</c>.</summary>
    public static IReadOnlyList<string> Codex(IReadOnlyDictionary<string, string?> environment) =>
        [Home(environment, "CODEX_HOME", ".codex")];

    private static string Home(IReadOnlyDictionary<string, string?> environment, string variable, string defaultFolder) =>
        environment.TryGetValue(variable, out var value) && !string.IsNullOrEmpty(value)
            ? value
            : System.IO.Path.Combine(User, defaultFolder);

    /// <summary>The directories in <paramref name="candidates"/> that exist.</summary>
    public static IReadOnlyList<string> Existing(IEnumerable<string> candidates) =>
        candidates.Where(Directory.Exists).ToList();
}
