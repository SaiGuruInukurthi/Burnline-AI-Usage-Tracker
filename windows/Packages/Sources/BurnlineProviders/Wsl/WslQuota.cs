//
//  WslQuota.cs
//  Burnline (Windows port)
//
//  Copyright (C) 2026 Challapalli Harshavardhan Reddy
//  Licensed under the GNU Affero General Public License v3. See LICENSE and NOTICE.
//

using BurnlineProviders.Quota;

namespace BurnlineProviders.Wsl;

/// <summary>
/// The quota sources inside one running distribution. Codex's is asked
/// through wsl.exe, so the login stays where Codex keeps it and Burnline
/// never sees it; Claude's is that distribution's own credentials file,
/// read at the moment of use and never kept.
/// </summary>
public static class WslQuota
{
    /// <summary>Codex's quota from inside a running distribution, asked exactly as a terminal there would ask it.</summary>
    public static CodexAppServerReader CodexAppServer(string distro, double timeoutSeconds = 15) =>
        CodexAppServer(distro, new SystemProcessLauncher(), TimeProvider.System, timeoutSeconds);

    /// <summary>Constructor for tests: the launcher and the clock come in as values.</summary>
    internal static CodexAppServerReader CodexAppServer(string distro, IProcessLauncher launcher,
                                                        TimeProvider clock, double timeoutSeconds) =>
        new(launcher, locator: null, clock, Path.GetTempPath(), timeoutSeconds,
            command: () => new CodexCommand(WslExeDistroSource.WslExecutable,
                                            $"-d {Quoted(distro)} codex app-server"),
            notInstalledLabel: $"Codex in {distro}");

    /// <summary>Quotes a value only when its shape needs it, so a plain name stays plain.</summary>
    internal static string Quoted(string value) =>
        value.Contains(' ') || value.Contains('"') ? $"\"{value}\"" : value;

    /// <summary>Claude Code's login file inside a distribution, in Windows spelling.</summary>
    public static string ClaudeCredentialsFile(string distro, string homeLinuxPath) =>
        WslShare.FromLinuxPath(distro, homeLinuxPath.TrimEnd('/') + "/.claude/.credentials.json")!;

    /// <summary>Claude Code's login inside a distribution, read at the moment of use and never kept.</summary>
    public static IClaudeCredentialSource ClaudeCredentials(string distro, string homeLinuxPath) =>
        new FileClaudeCredentials([ClaudeCredentialsFile(distro, homeLinuxPath)]);
}
