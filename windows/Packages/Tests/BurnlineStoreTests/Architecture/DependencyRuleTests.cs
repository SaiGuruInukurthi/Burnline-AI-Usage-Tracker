//
//  DependencyRuleTests.cs
//  Burnline (Windows port)
//
//  Copyright (C) 2026 Challapalli Harshavardhan Reddy
//  Licensed under the GNU Affero General Public License v3. See LICENSE and NOTICE.
//

using System.Xml.Linq;
using Xunit;

namespace BurnlineStoreTests.Architecture;

/// <summary>
/// The port's own dependency rule, as the Mac fitness tests carry theirs:
/// every module may import only what the architecture allows, and a new
/// module is refused until the rule table names it.
/// </summary>
public sealed class DependencyRuleTests
{
    private static readonly Dictionary<string, string[]> AllowedProjectReferences = new()
    {
        ["BurnlineCore"] = [],
        ["BurnlineStore"] = ["BurnlineCore"],
        ["BurnlineProviders"] = ["BurnlineCore", "BurnlineStore"],
        ["BurnlineServices"] = ["BurnlineCore", "BurnlineStore", "BurnlineProviders"],
        ["BurnlineUI"] = ["BurnlineCore", "BurnlineServices"],
    };

    private static IEnumerable<(string Module, string Project, XDocument Csproj)> SourceProjects()
    {
        var sources = Path.Combine(RepoPaths.PackagesDirectory, "Sources");
        foreach (var directory in Directory.EnumerateDirectories(sources))
        {
            var project = Path.Combine(directory, $"{Path.GetFileName(directory)}.csproj");
            yield return (Path.GetFileName(directory), project, XDocument.Load(project));
        }
    }

    [Fact(DisplayName = "every module imports only what the rule allows")]
    public void every_module_imports_only_what_the_rule_allows()
    {
        var violations = new List<string>();
        var seen = new List<string>();

        foreach (var (module, _, csproj) in SourceProjects())
        {
            seen.Add(module);
            if (!AllowedProjectReferences.TryGetValue(module, out var allowed))
            {
                violations.Add($"{module} is not in the dependency rule; name what it may import");
                continue;
            }
            foreach (var reference in csproj.Root!.Descendants("ProjectReference"))
            {
                var name = Path.GetFileNameWithoutExtension(reference.Attribute("Include")!.Value);
                if (!allowed.Contains(name))
                    violations.Add($"{module} imports {name}, which the rule does not allow");
            }
        }

        Assert.True(seen.Count > 0, $"no source projects found under {RepoPaths.PackagesDirectory}");
        Assert.Empty(violations);
    }

    [Fact(DisplayName = "Core carries no package, and Store only the SQLite binding")]
    public void core_carries_no_package_and_store_only_the_sqlite_binding()
    {
        foreach (var (module, _, csproj) in SourceProjects())
        {
            var packages = csproj.Root!.Descendants("PackageReference")
                .Select(reference => reference.Attribute("Include")!.Value)
                .ToList();
            switch (module)
            {
                case "BurnlineCore":
                    Assert.Empty(packages);
                    break;
                case "BurnlineStore":
                    Assert.Equal(["Microsoft.Data.Sqlite"], packages);
                    break;
                case "BurnlineProviders":
                    // The reading layer needs zstd and nothing else; JSON and
                    // hashing come with the framework.
                    Assert.Equal(["ZstdSharp.Port"], packages);
                    break;
                default:
                    // Later modules choose their packages with their phase.
                    break;
            }
        }
    }
}
