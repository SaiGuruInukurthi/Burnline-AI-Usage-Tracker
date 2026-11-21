//
//  SecretString.cs
//  Burnline (Windows port)
//
//  Copyright (C) 2026 Challapalli Harshavardhan Reddy
//  Licensed under the GNU Affero General Public License v3. See LICENSE and NOTICE.
//

namespace BurnlineCore.Providers;

/// <summary>
/// A credential as an opaque value. It exists so a token logged by accident
/// prints as nothing: the only way to see the token is to read it for one
/// request. It is read at the moment of use and never stored, logged or
/// renewed; renewing would write to the provider's own login, and Burnline
/// is read-only toward providers.
/// </summary>
public readonly record struct SecretString(string Value)
{
    public override string ToString() => "«not shown»";
}
