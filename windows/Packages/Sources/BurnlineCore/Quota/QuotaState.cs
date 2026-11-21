//
//  QuotaState.cs
//  Burnline (Windows port)
//
//  Copyright (C) 2026 Challapalli Harshavardhan Reddy
//  Licensed under the GNU Affero General Public License v3. See LICENSE and NOTICE.
//

namespace BurnlineCore.Quota;

/// <summary>Whether a provider's quota could be read last time it was asked.</summary>
public enum QuotaHealthKind
{
    Ok,
    /// <summary>The last read failed. What was read before is still shown,
    /// marked stale; an expired login lands here too.</summary>
    Degraded,
    /// <summary>Nothing can be read on this machine, such as when the tool
    /// is not installed or the account has no subscription limits.</summary>
    Unavailable,
}

public sealed record QuotaHealth(QuotaHealthKind Kind, string? Reason, long? SinceSeconds)
{
    public static QuotaHealth Ok { get; } = new(QuotaHealthKind.Ok, null, null);

    public static QuotaHealth Degraded(string reason, long since) =>
        new(QuotaHealthKind.Degraded, reason, since);

    public static QuotaHealth Unavailable(string reason) =>
        new(QuotaHealthKind.Unavailable, reason, null);
}

/// <summary>
/// One provider's quota as the interface shows it.
/// </summary>
public sealed record ProviderQuotaState(
    string Provider,
    string? Plan,
    IReadOnlyList<QuotaSnapshot> Windows,
    IReadOnlyList<BankedReset> BankedResets,
    QuotaHealth Health,
    long? LastSuccessSeconds,
    IReadOnlyDictionary<string, BurnRateOutcome> BurnRates)
{
    /// <summary>
    /// A figure older than this is stale even if nothing failed, as after
    /// sleep, until the next read replaces it.
    /// </summary>
    public const long StaleAfterSeconds = 30 * 60;

    /// <summary>Stale figures are shown with their age, never replaced by zero.</summary>
    public bool IsStale(long now)
    {
        if (Health.Kind == QuotaHealthKind.Degraded) return true;
        if (LastSuccessSeconds is not long lastSuccess) return true;
        return now - lastSuccess > StaleAfterSeconds;
    }

    /// <summary>Seconds since the figures were read, for "Last updated 18 min ago".</summary>
    public long? Age(long now) =>
        LastSuccessSeconds is long lastSuccess ? Math.Max(0, now - lastSuccess) : null;

    /// <summary>Held banked resets, soonest expiry first.</summary>
    public IReadOnlyList<BankedReset> HeldResets =>
        BankedResets.Where(reset => reset.Status == BankedResetStatus.Held).ToList();

    /// <summary>
    /// Banked resets the provider stopped reporting without saying they were
    /// spent: unconfirmed, never assumed consumed.
    /// </summary>
    public int UnconfirmedResets =>
        BankedResets.Count(reset => reset.Status == BankedResetStatus.Unknown);

    /// <summary>
    /// Whether every window counts the whole account's use, from any device
    /// or app, rather than this machine's alone.
    /// </summary>
    public bool IsAccountWide =>
        Windows.Count > 0 && Windows.All(window => window.Scope == QuotaScope.Account);
}
