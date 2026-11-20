//
//  RepoPaths.cs
//  Burnline (Windows port)
//
//  Copyright (C) 2026 Challapalli Harshavardhan Reddy
//  Licensed under the GNU Affero General Public License v3. See LICENSE and NOTICE.
//

namespace BurnlineStoreTests;

/// <summary>
/// Where the repository under test sits, found by walking up from the
/// test assembly to the directory that holds AGENTS.md and shared/ —
/// the tests read the conformance corpus and the project files from
/// there.
/// </summary>
public static class RepoPaths
{
    private static string? root;

    public static string Root()
    {
        if (root is not null)
            return root;
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null)
        {
            if (File.Exists(Path.Combine(directory.FullName, "AGENTS.md"))
                && Directory.Exists(Path.Combine(directory.FullName, "shared")))
                return root = directory.FullName;
            directory = directory.Parent;
        }
        throw new InvalidOperationException(
            $"no repository root above '{AppContext.BaseDirectory}': the tests must run from a checkout");
    }

    public static string ConformanceDirectory => Path.Combine(Root(), "shared", "conformance");

    public static string PackagesDirectory => Path.Combine(Root(), "windows", "Packages");
}
