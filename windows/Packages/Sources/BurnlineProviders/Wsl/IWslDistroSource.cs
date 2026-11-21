//
//  IWslDistroSource.cs
//  Burnline (Windows port)
//
//  Copyright (C) 2026 Challapalli Harshavardhan Reddy
//  Licensed under the GNU Affero General Public License v3. See LICENSE and NOTICE.
//

namespace BurnlineProviders.Wsl;

/// <summary>
/// The distributions installed on this machine, with their running state.
/// The real source asks <c>wsl.exe</c>, which reports state without booting
/// anything; an implementation must never touch a stopped distribution's
/// share to learn anything about it.
/// </summary>
public interface IWslDistroSource
{
    IReadOnlyList<WslDistro> List();
}
