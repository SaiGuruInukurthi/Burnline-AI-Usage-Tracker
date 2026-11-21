//
//  QuotaReading.cs
//  Burnline (Windows port)
//
//  Copyright (C) 2026 Challapalli Harshavardhan Reddy
//  Licensed under the GNU Affero General Public License v3. See LICENSE and NOTICE.
//

namespace BurnlineCore.Quota;

/// <summary>
/// One window as a provider reported it, before Burnline compares it with
/// what it saw last. Reset detection turns it into a QuotaSnapshot.
/// </summary>
public sealed record QuotaWindowReading(
    string Key,
    string Name,
    double PercentUsed,
    long? ResetAtSeconds,
    long? WindowSeconds);

/// <summary>
/// Everything one read of a provider's quota returned.
/// </summary>
public sealed record QuotaReading(
    string Provider,
    long ObservedAtSeconds,
    string Source,
    QuotaScope Scope,
    string? Plan,
    IReadOnlyList<QuotaWindowReading> Windows,
    IReadOnlyList<BankedReset>? BankedResets);

/// <summary>
/// The default alert levels, as percentages used. Each quota keeps its own
/// notification state against them.
/// </summary>
public static class QuotaThresholds
{
    public const double Warning = 75.0;
    public const double Critical = 90.0;
    public const double Exhausted = 100.0;
}
