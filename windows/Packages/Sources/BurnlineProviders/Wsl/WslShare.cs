//
//  WslShare.cs
//  Burnline (Windows port)
//
//  Copyright (C) 2026 Challapalli Harshavardhan Reddy
//  Licensed under the GNU Affero General Public License v3. See LICENSE and NOTICE.
//

namespace BurnlineProviders.Wsl;

/// <summary>
/// How a Linux path inside a distribution is spelled on the Windows side.
/// Nothing here reads anything — it only spells paths; the share of a
/// stopped distribution must never be touched, because touching it boots
/// the distribution.
/// </summary>
public static class WslShare
{
    public const string Host = "wsl.localhost";

    /// <summary>The root of a distribution's filesystem as Windows spells it.</summary>
    public static string Root(string distro) => $@"\\{Host}\{distro}";

    /// <summary>
    /// A Linux path with its Windows spelling under a share root; null when
    /// there is no path to translate, or when the value begins with a
    /// tilde, which only the caller can expand against the home it learned.
    /// </summary>
    public static string? Translate(string root, string? linuxPath)
    {
        if (string.IsNullOrWhiteSpace(linuxPath)) return null;
        var trimmed = linuxPath.Trim();
        if (trimmed.StartsWith('~')) return null;
        var body = trimmed.TrimStart('/').Replace('/', '\\');
        return body.Length == 0 ? root : root + "\\" + body;
    }

    /// <summary>A Linux path in a named distribution's share; null on an empty or tilde value.</summary>
    public static string? FromLinuxPath(string distro, string? linuxPath) =>
        Translate(Root(distro), linuxPath);
}
