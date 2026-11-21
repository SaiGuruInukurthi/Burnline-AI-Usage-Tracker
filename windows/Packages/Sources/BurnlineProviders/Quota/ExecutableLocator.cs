//
//  ExecutableLocator.cs
//  Burnline (Windows port)
//
//  Copyright (C) 2026 Challapalli Harshavardhan Reddy
//  Licensed under the GNU Affero General Public License v3. See LICENSE and NOTICE.
//

using BurnlineProviders.Adapter;

namespace BurnlineProviders.Quota;

/// <summary>
/// Finds a provider's command-line tool where its installers put it.
/// Windows executability is the file extension, so a candidate is checked
/// by existence; the .cmd form is included because npm's global commands
/// are batch shims.
/// </summary>
public sealed class ExecutableLocator
{
    private readonly IReadOnlyDictionary<string, string?> environment;
    private readonly IReadOnlyList<string> installDirectories;
    private readonly IReadOnlyList<string> extraCandidates;

    /// <summary>The usual install locations, beside PATH.</summary>
    public static IReadOnlyList<string> CommonDirectoryNames { get; } =
    [
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".local", "bin"),
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "npm"),
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs"),
    ];

    public ExecutableLocator(IReadOnlyDictionary<string, string?>? environment = null,
                             IReadOnlyList<string>? installDirectories = null,
                             IReadOnlyList<string>? extraCandidates = null)
    {
        this.environment = environment ?? ProcessEnvironment.Variables();
        this.installDirectories = installDirectories ?? CommonDirectoryNames;
        this.extraCandidates = extraCandidates ?? [];
    }

    /// <summary>The first executable called <paramref name="name"/> on
    /// PATH, in the usual install locations, or among the extra
    /// candidates. An extra candidate can be a directory whose turn it is
    /// to be searched, marked by a trailing separator.</summary>
    public string? Find(string name)
    {
        var directories = new List<string>();
        if (environment.TryGetValue("PATH", out var path) && !string.IsNullOrEmpty(path))
            directories.AddRange(path.Split(';', StringSplitOptions.RemoveEmptyEntries));
        directories.AddRange(installDirectories);

        var candidates = new List<string>();
        foreach (var directory in directories)
            foreach (var form in Forms(name))
                candidates.Add(Path.Combine(directory, form));
        foreach (var candidate in extraCandidates)
        {
            if (candidate.Length > 0 && Path.EndsInDirectorySeparator(candidate))
                foreach (var form in Forms(name))
                    candidates.Add(Path.Combine(candidate, form));
            else
                candidates.Add(candidate);
        }
        return candidates.FirstOrDefault(File.Exists);
    }

    private static IEnumerable<string> Forms(string name)
    {
        // Windows executability is the extension, and npm's global folder
        // keeps a Unix sh shim beside the batch one, so the executable
        // forms come first and the bare name last.
        yield return name + ".exe";
        yield return name + ".cmd";
        yield return name;
    }
}
