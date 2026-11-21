//
//  ProviderDetection.cs
//  Burnline (Windows port)
//
//  Copyright (C) 2026 Challapalli Harshavardhan Reddy
//  Licensed under the GNU Affero General Public License v3. See LICENSE and NOTICE.
//

namespace BurnlineCore.Models;

public enum ProviderDetectionKind
{
    Installed,
    NotInstalled,
    Unavailable,
}

/// <summary>
/// Whether a provider's data can be read on this machine. Not installed is a
/// state to show, not an error to report.
/// </summary>
public sealed record ProviderDetection
{
    public ProviderDetectionKind Kind { get; }
    /// <summary>The provider's home directory, when it is installed.</summary>
    public string? DataDirectory { get; }
    /// <summary>Why usage cannot be measured locally, when it cannot.</summary>
    public string? Reason { get; }

    private ProviderDetection(ProviderDetectionKind kind, string? dataDirectory, string? reason)
    {
        Kind = kind;
        DataDirectory = dataDirectory;
        Reason = reason;
    }

    public static ProviderDetection Installed(string dataDirectory) =>
        new(ProviderDetectionKind.Installed, dataDirectory, null);

    public static ProviderDetection NotInstalled() =>
        new(ProviderDetectionKind.NotInstalled, null, null);

    public static ProviderDetection Unavailable(string reason) =>
        new(ProviderDetectionKind.Unavailable, null, reason);
}
