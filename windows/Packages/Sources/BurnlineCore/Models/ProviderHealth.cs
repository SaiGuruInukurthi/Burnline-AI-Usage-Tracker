//
//  ProviderHealth.cs
//  Burnline (Windows port)
//
//  Copyright (C) 2026 Challapalli Harshavardhan Reddy
//  Licensed under the GNU Affero General Public License v3. See LICENSE and NOTICE.
//

namespace BurnlineCore.Models;

public enum ProviderHealthKind
{
    Healthy,
    Degraded,
    NotInstalled,
    Unavailable,
}

/// <summary>
/// How a provider is doing, as the interface shows it. One provider failing
/// never changes another's health.
/// </summary>
public sealed record ProviderHealth
{
    public ProviderHealthKind Kind { get; }
    /// <summary>When the provider's history was last successfully read.</summary>
    public long? LastImportSeconds { get; }
    /// <summary>Why usage cannot be measured locally, when it cannot.</summary>
    public string? Reason { get; }
    /// <summary>When the current trouble began.</summary>
    public long? SinceSeconds { get; }

    private ProviderHealth(ProviderHealthKind kind, long? lastImportSeconds, string? reason, long? sinceSeconds)
    {
        Kind = kind;
        LastImportSeconds = lastImportSeconds;
        Reason = reason;
        SinceSeconds = sinceSeconds;
    }

    public static ProviderHealth Healthy(long lastImportSeconds) =>
        new(ProviderHealthKind.Healthy, lastImportSeconds, null, null);

    /// <summary>Data is still shown, but the last attempt to read more failed.</summary>
    public static ProviderHealth Degraded(string reason, long sinceSeconds) =>
        new(ProviderHealthKind.Degraded, null, reason, sinceSeconds);

    public static ProviderHealth NotInstalled() =>
        new(ProviderHealthKind.NotInstalled, null, null, null);

    public static ProviderHealth Unavailable(string reason) =>
        new(ProviderHealthKind.Unavailable, null, reason, null);
}
