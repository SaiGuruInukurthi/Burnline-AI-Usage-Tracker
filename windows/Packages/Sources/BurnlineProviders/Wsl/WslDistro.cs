//
//  WslDistro.cs
//  Burnline (Windows port)
//
//  Copyright (C) 2026 Challapalli Harshavardhan Reddy
//  Licensed under the GNU Affero General Public License v3. See LICENSE and NOTICE.
//

namespace BurnlineProviders.Wsl;

/// <summary>
/// One distribution as <c>wsl.exe --list --verbose</c> reports it. The state
/// comes from that listing, which reads the service without booting
/// anything: a stopped distribution is only ever named here, never touched
/// through its share.
/// </summary>
public sealed record WslDistro(string Name, bool IsRunning, bool IsDefault);
