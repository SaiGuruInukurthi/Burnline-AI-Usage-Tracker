//
//  WslExeDistroSource.cs
//  Burnline (Windows port)
//
//  Copyright (C) 2026 Challapalli Harshavardhan Reddy
//  Licensed under the GNU Affero General Public License v3. See LICENSE and NOTICE.
//

using System.Diagnostics;
using System.Text;

namespace BurnlineProviders.Wsl;

/// <summary>
/// The distributions as wsl.exe lists them. Listing reads the service's
/// own state: no distribution is started to answer it, and the listing is
/// the only sanctioned way to learn which ones run, because touching a
/// stopped distribution's share would boot it.
/// </summary>
public sealed class WslExeDistroSource : IWslDistroSource
{
    /// <summary>How long the listing may take before it is abandoned.</summary>
    internal const int TimeoutSeconds = 10;

    private readonly Func<string?> runList;

    public WslExeDistroSource() => runList = RunList;

    /// <summary>Constructor for tests: the listing comes in as a value.</summary>
    internal WslExeDistroSource(Func<string?> runList) => this.runList = runList;

    public IReadOnlyList<WslDistro> List() => WslListParser.Parse(runList() ?? "");

    /// <summary>wsl.exe lives with the operating system; no path search is needed.</summary>
    internal static string WslExecutable =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "wsl.exe");

    private static string? RunList()
    {
        try
        {
            using var process = new Process
            {
                StartInfo = new ProcessStartInfo
                {
                    FileName = WslExecutable,
                    Arguments = "--list --verbose",
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    CreateNoWindow = true,
                    // wsl.exe writes its own table in UTF-16 without a byte-order
                    // mark; reading it as anything else garbles every letter.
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
            // The exit has happened; the pipe may still be draining.
            return reading.Wait(TimeoutSeconds * 1000) ? reading.Result : null;
        }
        catch
        {
            // No WSL on this machine, or it cannot answer right now: this
            // cycle sees no distributions rather than a failure the picker
            // would have nothing to show for.
            return null;
        }
    }
}
