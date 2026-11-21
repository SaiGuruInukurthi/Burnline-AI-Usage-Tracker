//
//  GitRemote.cs
//  Burnline (Windows port)
//
//  Copyright (C) 2026 Challapalli Harshavardhan Reddy
//  Licensed under the GNU Affero General Public License v3. See LICENSE and NOTICE.
//

using System.Text.RegularExpressions;

namespace BurnlineProviders.Identity;

/// <summary>
/// Normalises a git remote URL to <c>host/owner/repo</c>, so that every form
/// of the same remote identifies the same project:
///
///     git@github.com:owner/repo.git        → github.com/owner/repo
///     ssh://git@github.com:22/owner/repo   → github.com/owner/repo
///     https://user:token@github.com/owner/repo.git/ → github.com/owner/repo
///
/// Credentials are dropped, never stored. A local path or <c>file://</c>
/// remote returns null: it names a directory on this machine, which is no
/// more stable than the repository's own path.
/// </summary>
public static partial class GitRemote
{
    /// <summary>scp-like syntax, <c>user@host:path</c>. A Windows drive letter
    /// would also match, so a one-letter host is treated as a local path.</summary>
    [GeneratedRegex(@"^(?:[^@/:]+@)?([^/:]+):(.+)$")]
    private static partial Regex ScpLike();

    public static string? Normalise(string url) =>
        Repository(url) is { } repository ? $"{repository.Host}/{repository.Path}".ToLowerInvariant() : null;

    /// <summary>The repository's own name, in the case its remote gives it, so
    /// that <c>Burnline-AI-Usage-Tracker</c> is not shown as
    /// <c>burnline-ai-usage-tracker</c>.</summary>
    public static string? Name(string url) =>
        Repository(url)?.Path.Split('/').LastOrDefault(static name => name.Length > 0);

    private static (string Host, string Path)? Repository(string url)
    {
        var trimmed = url.Trim();
        if (trimmed.Length == 0) return null;

        string host;
        string path;
        if (trimmed.Contains("://"))
        {
            if (!Uri.TryCreate(trimmed, UriKind.Absolute, out var parsed))
                return null;
            if (parsed.Scheme.Equals("file", StringComparison.OrdinalIgnoreCase))
                return null;
            if (string.IsNullOrEmpty(parsed.Host))
                return null;
            host = parsed.Host;
            path = Uri.UnescapeDataString(parsed.AbsolutePath);
        }
        else if (ScpLike().Match(trimmed) is { Success: true } match)
        {
            if (match.Groups[1].Value.Length <= 1) return null;
            host = match.Groups[1].Value;
            path = match.Groups[2].Value;
        }
        else
        {
            return null;
        }

        var repository = path.Trim('/');
        if (repository.EndsWith(".git", StringComparison.OrdinalIgnoreCase))
            repository = repository[..^4];
        if (repository.Length == 0) return null;
        // Hosts are case-insensitive, and the major forges treat owner and
        // repository names the same way, so Normalise lowercases both and
        // two clones typed differently agree.
        return (host, repository);
    }
}
