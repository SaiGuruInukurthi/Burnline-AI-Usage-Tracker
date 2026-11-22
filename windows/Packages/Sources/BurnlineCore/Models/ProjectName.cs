//
//  ProjectName.cs
//  Burnline (Windows port)
//
//  Copyright (C) 2026 Challapalli Harshavardhan Reddy
//  Licensed under the GNU Affero General Public License v3. See LICENSE and NOTICE.
//

namespace BurnlineCore.Models;

/// <summary>
/// Turns a project's derived name, a repository or folder slug such as
/// <c>Burnline-AI-Usage-Tracker</c> or <c>crop_recommendation</c>, into one
/// to read: <c>Burnline AI Usage Tracker</c>, <c>Crop Recommendation</c>.
///
/// Only the stored name is touched; a name the user gave is shown as typed.
/// </summary>
public static class ProjectName
{
    /// <summary>
    /// The name as stored, from a project last seen at <paramref name="path"/>.
    /// A name with a space in it was written as prose and is kept. Hyphens
    /// between digits stay, so a date reads as one.
    /// </summary>
    public static string Readable(string name, string? path)
    {
        name = WithCase(name, path);
        if (name.Contains(' ')) return name;

        var words = new List<string>();
        var word = "";
        var separator = "";
        foreach (var character in name)
        {
            if (character == '-' || character == '_')
            {
                separator += character;
                continue;
            }
            if (separator.Length > 0 && word.Length > 0)
            {
                if (separator == "-" && char.IsAsciiDigit(word[^1]) && char.IsAsciiDigit(character))
                {
                    // Hyphens between digits are part of the word: a date
                    // stays one number.
                    word += separator;
                }
                else
                {
                    words.Add(word);
                    word = "";
                }
            }
            separator = "";
            word += character;
        }
        if (word.Length > 0) words.Add(word);
        if (words.Count == 0) return name;

        // An all-lowercase slug gets capitals; one that has any keeps its own.
        var lowercase = name.ToLowerInvariant() == name;
        return string.Join(" ", words.Select(word =>
            lowercase && word.All(char.IsLetter)
                ? char.ToUpperInvariant(word[0]) + word[1..]
                : word));
    }

    /// <summary>
    /// Projects stored before names kept their case hold a lowercased
    /// remote name. The folder they were last seen in is the same name with
    /// the case the user gave it, when the two agree but for case and
    /// separators.
    /// </summary>
    private static string WithCase(string name, string? path)
    {
        if (name.ToLowerInvariant() != name) return name;
        var parts = path?.Split('/');
        var folder = parts is null || parts.Length == 0 ? null : parts[^1];
        if (string.IsNullOrEmpty(folder)) return name;

        string Letters(string text) =>
            new(text.ToLowerInvariant().Where(char.IsLetterOrDigit).ToArray());
        return Letters(folder) == Letters(name) ? folder : name;
    }
}
