//
//  ProcessEnvironment.cs
//  Burnline (Windows port)
//
//  Copyright (C) 2026 Challapalli Harshavardhan Reddy
//  Licensed under the GNU Affero General Public License v3. See LICENSE and NOTICE.
//

namespace BurnlineProviders.Adapter;

/// <summary>The process environment as a read-once map, so adapters take
/// their homes as a value and tests inject their own. Windows environment
/// names are case-insensitive, so the map is too.</summary>
internal static class ProcessEnvironment
{
    public static IReadOnlyDictionary<string, string?> Variables()
    {
        var map = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        foreach (System.Collections.DictionaryEntry entry in Environment.GetEnvironmentVariables())
            map[(string)entry.Key] = (string?)entry.Value;
        return map;
    }
}
