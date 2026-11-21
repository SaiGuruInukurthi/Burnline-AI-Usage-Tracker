//
//  IWslDistroEnvSource.cs
//  Burnline (Windows port)
//
//  Copyright (C) 2026 Challapalli Harshavardhan Reddy
//  Licensed under the GNU Affero General Public License v3. See LICENSE and NOTICE.
//

namespace BurnlineProviders.Wsl;

/// <summary>
/// One environment variable as a distribution's default user sees it. The
/// answer requires a process inside the distribution, so only a running
/// distribution may be asked: asking a stopped one would boot it.
/// </summary>
public interface IWslDistroEnvSource
{
    bool TryGetValue(string distro, string name, out string? value);
}
