//
//  SchemaFile.cs
//  Burnline (Windows port)
//
//  Copyright (C) 2026 Challapalli Harshavardhan Reddy
//  Licensed under the GNU Affero General Public License v3. See LICENSE and NOTICE.
//

namespace BurnlineStore.Schema;

/// <summary>
/// One migration file: version NNN from its name, the SQL applied verbatim.
/// </summary>
public sealed record SchemaFile(int Version, string Name, string Sql);

/// <summary>
/// A failure applying the shipped schema. The reason is carried, never
/// content, so a log line never holds a line of the database's data.
/// </summary>
public class SchemaException(string message) : Exception(message);

/// <summary>
/// The database's schema version is newer than this build understands
/// (EC-D6), so it is refused and never partially opened.
/// </summary>
public class SchemaTooNewException(int found, int understood)
    : SchemaException($"the database is at schema version {found}, newer than this build's {understood}; "
        + "it is refused and never partially opened")
{
    public int FoundVersion { get; } = found;
    public int UnderstoodVersion { get; } = understood;
}

/// <summary>
/// The shipped migrations from shared/schema, as files named
/// NNN_description.sql — one per version, applied in number order.
/// Nothing here rewrites the SQL: it is the interface between platforms.
/// </summary>
public static class SchemaBundle
{
    private static IReadOnlyList<SchemaFile>? bundled;

    /// <summary>The highest version the bundled migrations reach.</summary>
    public static int LatestVersion => Default().Max(file => file.Version);

    /// <summary>The migrations bundled beside the assembly.</summary>
    public static IReadOnlyList<SchemaFile> Default()
    {
        if (bundled is not null)
            return bundled;
        var directory = Path.Combine(AppContext.BaseDirectory, "schema");
        if (!Directory.Exists(directory))
            throw new SchemaException($"no bundled schema directory at {directory}");
        return bundled = FromDirectory(directory);
    }

    public static IReadOnlyList<SchemaFile> FromDirectory(string directory)
    {
        var files = new List<SchemaFile>();
        foreach (var path in Directory.EnumerateFiles(directory, "*.sql"))
        {
            var name = Path.GetFileName(path);
            var separator = name.IndexOf('_');
            if (separator <= 0 || !int.TryParse(name[..separator], out var version) || version < 1)
                throw new SchemaException($"schema file '{name}' does not follow NNN_name.sql; refusing to guess its version");
            files.Add(new SchemaFile(version, name, File.ReadAllText(path)));
        }
        var versions = files.Select(file => file.Version).ToList();
        if (versions.Count != versions.Distinct().Count())
            throw new SchemaException("two schema files claim the same version; refusing to choose");
        return files.OrderBy(file => file.Version).ToList();
    }
}
