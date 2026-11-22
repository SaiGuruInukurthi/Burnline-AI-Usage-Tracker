//
//  ProviderKeys.cs
//  Burnline (Windows port)
//
//  Copyright (C) 2026 Challapalli Harshavardhan Reddy
//  Licensed under the GNU Affero General Public License v3. See LICENSE and NOTICE.
//

namespace BurnlineCore.Providers;

/// <summary>
/// The provider keys the schema stores in providers.key. Every adapter,
/// read and filter uses these spellings, so a provider's rows mean the
/// same thing on both platforms.
/// </summary>
public static class ProviderKeys
{
    public const string ClaudeCode = "claude_code";
    public const string Codex = "codex";

    /// <summary>
    /// Every provider this build knows. The Mac also lists Cursor for
    /// detection only; it is left out here until the owner asks for that
    /// parity, and the engine is adapter-list-driven, so it slots in without
    /// redesign when that day comes.
    /// </summary>
    public static readonly string[] All = [ClaudeCode, Codex];

    /// <summary>
    /// The name the interface shows for a provider key, the same one the
    /// schema's providers table carries as its display name.
    /// </summary>
    public static string DisplayName(string key) => key switch
    {
        ClaudeCode => "Claude Code",
        Codex => "Codex",
        _ => key,
    };
}
