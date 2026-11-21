//
//  WslExeDistroEnvSource.cs
//  Burnline (Windows port)
//
//  Copyright (C) 2026 Challapalli Harshavardhan Reddy
//  Licensed under the GNU Affero General Public License v3. See LICENSE and NOTICE.
//

using System.Diagnostics;
using System.Text;

namespace BurnlineProviders.Wsl;

/// <summary>
/// Reads a distribution's environment by asking a login shell inside it,
/// so a value exported in the user's profile is seen exactly as a tool
/// started from that shell would see it. Only running distributions are
/// ever asked; the caller holds that rule.
/// </summary>
public sealed class WslExeDistroEnvSource : IWslDistroEnvSource
{
    /// <summary>How long the shell may take before the value is given up on.</summary>
    internal const int TimeoutSeconds = 10;

    private readonly Func<string, string, string?> readValue;

    public WslExeDistroEnvSource() => readValue = ReadValue;

    /// <summary>Constructor for tests: the values come in as a table.</summary>
    internal WslExeDistroEnvSource(Func<string, string, string?> readValue) => this.readValue = readValue;

    public bool TryGetValue(string distro, string name, out string? value)
    {
        value = readValue(distro, name);
        return value is not null;
    }

    private static string? ReadValue(string distro, string name)
    {
        // The variable's name is one Burnline chose; the value is printed
        // and nothing else, so no other output can disguise itself as it.
        var arguments = $"-d \"{distro}\" sh -lc \"printf %s \\\"${name}\\\"\"";
        try
        {
            using var process = new Process
            {
                StartInfo = new ProcessStartInfo
                {
                    FileName = WslExeDistroSource.WslExecutable,
                    Arguments = arguments,
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    CreateNoWindow = true,
                    // wsl.exe hands the shell's answer over in UTF-16.
                    StandardOutputEncoding = Encoding.Unicode,
                },
            };
            process.Start();
            var reading = process.StandardOutput.ReadToEndAsync();
            if (!process.WaitForExit(TimeoutSeconds * 1000))
            {
                try { process.Kill(entireProcessTree: true); } catch { /* already gone */ }
                return null;
            }
            if (!reading.Wait(TimeoutSeconds * 1000)) return null;
            // printf adds no newline of its own; the bridge may add the console's.
            var value = reading.Result.TrimEnd('\r', '\n');
            return value.Length == 0 ? null : value;
        }
        catch
        {
            // A distribution that cannot answer keeps its usual folders.
            return null;
        }
    }
}
