//
//  WslListParser.cs
//  Burnline (Windows port)
//
//  Copyright (C) 2026 Challapalli Harshavardhan Reddy
//  Licensed under the GNU Affero General Public License v3. See LICENSE and NOTICE.
//

namespace BurnlineProviders.Wsl;

/// <summary>
/// Reads the table <c>wsl.exe --list --verbose</c> prints. The table is
/// positional, not keyed: names may hold single spaces, so a row is read
/// from its ends inward — a final version number, then a state, then
/// everything left is the name. A row that does not shape up, such as the
/// notice printed when no distribution is installed, is skipped rather than
/// guessed at.
/// </summary>
internal static class WslListParser
{
    public static IReadOnlyList<WslDistro> Parse(string output)
    {
        var distros = new List<WslDistro>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        bool pastHeader = false;
        foreach (var rawLine in output.TrimStart('\uFEFF').Split(["\r\n", "\n"], StringSplitOptions.None))
        {
            var line = rawLine.Trim();
            if (line.Length == 0) continue;
            if (!pastHeader)
            {
                pastHeader = true; // the column titles, in whatever language Windows speaks
                continue;
            }

            bool isDefault = false;
            if (line[0] == '*')
            {
                isDefault = true;
                line = line[1..].TrimStart();
            }

            var fields = line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            if (fields.Length < 2) continue;
            string name;
            string state;
            if (fields.Length >= 3 && AllDigits(fields[^1]))
            {
                name = string.Join(' ', fields[..^2]);
                state = fields[^2];
            }
            else
            {
                name = string.Join(' ', fields[..^1]);
                state = fields[^1];
            }

            // A state is a word of letters; anything else is a notice, not a row.
            if (name.Length == 0 || !AllLetters(state)) continue;
            // One row per distribution; the first row wins.
            if (!seen.Add(name)) continue;
            distros.Add(new WslDistro(name, IsRunning(state), isDefault));
        }
        return distros;
    }

    private static bool AllDigits(string text) => text.Length > 0 && text.All(char.IsAsciiDigit);

    private static bool AllLetters(string text) => text.Length > 0 && text.All(char.IsLetter);

    private static bool IsRunning(string state) =>
        state.Equals("Running", StringComparison.OrdinalIgnoreCase);
}
