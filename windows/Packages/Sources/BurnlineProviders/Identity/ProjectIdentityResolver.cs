//
//  ProjectIdentityResolver.cs
//  Burnline (Windows port)
//
//  Copyright (C) 2026 Challapalli Harshavardhan Reddy
//  Licensed under the GNU Affero General Public License v3. See LICENSE and NOTICE.
//

using System.Security.Cryptography;
using System.Text.RegularExpressions;
using BurnlineCore.Models;
using BurnlineStore.Ingestion;

namespace BurnlineProviders.Identity;

/// <summary>
/// Turns a working directory into a project identity, in the contract's
/// order: git remote, then git root, then the directory itself.
///
/// Reads <c>.git</c> directly instead of running <c>git</c>, because history
/// import resolves thousands of records and spawning a process for each is
/// slow. Results are cached per directory within a sync.
/// </summary>
public sealed class ProjectIdentityResolver
{
    private readonly object gate = new();
    private readonly Dictionary<string, ProjectCandidate> cache = [];

    public void ClearCache()
    {
        lock (gate) cache.Clear();
    }

    public ProjectCandidate Candidate(string workingDirectory)
    {
        lock (gate)
        {
            if (cache.TryGetValue(workingDirectory, out var cached)) return cached;
        }
        var candidate = Resolve(workingDirectory);
        lock (gate) cache[workingDirectory] = candidate;
        return candidate;
    }

    internal static ProjectCandidate Resolve(string path)
    {
        var directory = CanonicalPath(path);
        var exists = Directory.Exists(directory);
        if (GitRepository.Containing(directory) is not { } repository)
        {
            // Outside any repository.
            return new ProjectCandidate(ProjectIdentity.Path(Hash(directory)),
                                        LastComponent(directory), directory, exists);
        }
        if (repository.RemoteUrl is { } url && GitRemote.Normalise(url) is { } remote)
        {
            // Survives the directory moving, and two clones of one
            // repository agree.
            return new ProjectCandidate(ProjectIdentity.GitRemote(remote),
                                        GitRemote.Name(url) ?? LastComponent(remote), repository.Root, exists);
        }
        // No remote: the root path, so a move splits it until merged.
        return new ProjectCandidate(ProjectIdentity.GitRoot(Hash(repository.Root)),
                                    LastComponent(repository.Root), repository.Root, exists);
    }

    /// <summary>Absolute, with <c>.</c> and <c>..</c> removed and symlinks
    /// resolved where the path still exists, so that a link and its target
    /// agree.</summary>
    internal static string CanonicalPath(string path)
    {
        var full = Path.GetFullPath(path);
        try
        {
            if (Directory.Exists(full))
            {
                var target = new DirectoryInfo(full).ResolveLinkTarget(returnFinalTarget: true);
                if (target is not null) full = target.FullName;
            }
            else if (File.Exists(full))
            {
                var target = new FileInfo(full).ResolveLinkTarget(returnFinalTarget: true);
                if (target is not null) full = target.FullName;
            }
        }
        catch (IOException)
        {
            // An unreadable link is resolved no further; the path as written
            // still identifies the directory well enough to hash.
        }
        return full.Length > 1 && (full.EndsWith(Path.DirectorySeparatorChar) || full.EndsWith(Path.AltDirectorySeparatorChar))
            ? full.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
            : full;
    }

    internal static string Hash(string path) =>
        Convert.ToHexStringLower(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(path)));

    private static string LastComponent(string path) =>
        path.Split([Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar], StringSplitOptions.RemoveEmptyEntries)
            .LastOrDefault() ?? path;
}

/// <summary>The parts of a git repository's layout that identify it.</summary>
internal sealed partial record GitRepository(string Root, string? RemoteUrl)
{
    [GeneratedRegex(@"gitdir:\s*(.+)")]
    private static partial Regex GitDirectoryPointer();

    [GeneratedRegex(@"^\[\s*remote\s+""(?<name>[^""]+)""\s*\]")]
    private static partial Regex RemoteHeader();

    [GeneratedRegex(@"^url\s*=\s*(?<url>.+)")]
    private static partial Regex RemoteUrlEntry();

    /// <summary>Walks up from <paramref name="directory"/> to the nearest
    /// <c>.git</c>. Directories that no longer exist are walked too, so a
    /// deleted subdirectory of a repository that still exists resolves to
    /// that repository.</summary>
    internal static GitRepository? Containing(string directory)
    {
        var current = directory;
        while (true)
        {
            var dotGit = Path.Combine(current, ".git");
            if (Directory.Exists(dotGit))
                return new GitRepository(current, RemoteInConfig(Path.Combine(dotGit, "config")));
            if (File.Exists(dotGit))
                return Linked(dotGit, current);
            var parent = Path.GetDirectoryName(current.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
            if (parent is null || parent == current) return null;
            current = parent;
        }
    }

    /// <summary>A <c>.git</c> file points elsewhere: <c>gitdir: &lt;path&gt;</c>.
    /// A linked worktree's git directory has a <c>commondir</c> leading back
    /// to the main repository; a submodule's does not, and it is a repository
    /// of its own.</summary>
    private static GitRepository? Linked(string dotGitFile, string workingTree)
    {
        if (File.ReadAllText(dotGitFile) is not { } contents) return null;
        var match = GitDirectoryPointer().Match(contents);
        if (!match.Success) return null;
        var gitDirectory = ResolvePointer(match.Groups[1].Value, workingTree);

        var commonFile = Path.Combine(gitDirectory, "commondir");
        if (File.Exists(commonFile))
        {
            var commonDirectory = ResolvePointer(File.ReadAllText(commonFile), gitDirectory);
            var mainRoot = Path.GetFileName(commonDirectory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)) == ".git"
                ? Path.GetDirectoryName(commonDirectory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar))!
                : commonDirectory;
            return new GitRepository(ProjectIdentityResolver.CanonicalPath(mainRoot),
                                     RemoteInConfig(Path.Combine(commonDirectory, "config")));
        }
        return new GitRepository(workingTree, RemoteInConfig(Path.Combine(gitDirectory, "config")));
    }

    /// <summary>A path from a git pointer file: absolute as written, or
    /// relative to <paramref name="against"/> itself (not to its parent).</summary>
    private static string ResolvePointer(string pointer, string against)
    {
        var path = pointer.Trim();
        return Path.IsPathRooted(path) ? Path.GetFullPath(path) : Path.GetFullPath(Path.Combine(against, path));
    }

    /// <summary>The <c>origin</c> URL from a git config file, or the first
    /// remote's when there is no <c>origin</c>.</summary>
    internal static string? RemoteInConfig(string configPath)
    {
        if (!File.Exists(configPath)) return null;
        string? section = null;
        var urls = new List<(string Remote, string Url)>();
        foreach (var rawLine in File.ReadLines(configPath))
        {
            var line = rawLine.Trim();
            if (RemoteHeader().Match(line) is { Success: true } header)
                section = header.Groups["name"].Value;
            else if (line.StartsWith('['))
                section = null;
            else if (section is not null && RemoteUrlEntry().Match(line) is { Success: true } entry)
                urls.Add((section, entry.Groups["url"].Value));
        }
        return urls.FirstOrDefault(pair => pair.Remote == "origin").Url
               ?? urls.FirstOrDefault().Url;
    }
}
