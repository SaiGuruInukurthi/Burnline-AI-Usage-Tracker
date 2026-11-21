//
//  Quota.cs
//  Burnline (Windows port)
//
//  Copyright (C) 2026 Challapalli Harshavardhan Reddy
//  Licensed under the GNU Affero General Public License v3. See LICENSE and NOTICE.
//

namespace BurnlineCore.Quota;

/// <summary>
/// The quota_snapshots.status column. Stored as its lower-case snake spelling.
/// </summary>
public enum QuotaStatus
{
    Healthy,
    Warning,
    Critical,
    Exhausted,
    ResetPending,
    Unavailable,
    Stale,
    Unknown,
}

/// <summary>
/// What a quota figure covers. Some providers report usage across the whole
/// account rather than for the one tool Burnline reads, and that must be
/// labelled rather than passed off as the tool's own.
/// </summary>
public enum QuotaScope
{
    Account,
    Surface,
}

public static class QuotaColumns
{
    /// <summary>The status a percentage used falls in. Staleness and a pending
    /// reset are judged when the figure is shown, not stored with it.</summary>
    public static QuotaStatus ForPercent(double percentUsed)
    {
        if (percentUsed >= QuotaThresholds.Exhausted) return QuotaStatus.Exhausted;
        if (percentUsed >= QuotaThresholds.Critical) return QuotaStatus.Critical;
        if (percentUsed >= QuotaThresholds.Warning) return QuotaStatus.Warning;
        return QuotaStatus.Healthy;
    }

    public static string ToColumn(this QuotaStatus status) => status switch
    {
        QuotaStatus.Healthy => "healthy",
        QuotaStatus.Warning => "warning",
        QuotaStatus.Critical => "critical",
        QuotaStatus.Exhausted => "exhausted",
        QuotaStatus.ResetPending => "reset_pending",
        QuotaStatus.Unavailable => "unavailable",
        QuotaStatus.Stale => "stale",
        _ => "unknown",
    };

    public static QuotaStatus ParseStatus(string? column) => column switch
    {
        "healthy" => QuotaStatus.Healthy,
        "warning" => QuotaStatus.Warning,
        "critical" => QuotaStatus.Critical,
        "exhausted" => QuotaStatus.Exhausted,
        "reset_pending" => QuotaStatus.ResetPending,
        "unavailable" => QuotaStatus.Unavailable,
        "stale" => QuotaStatus.Stale,
        _ => QuotaStatus.Unknown,
    };

    public static string ToColumn(this QuotaScope scope) =>
        scope == QuotaScope.Account ? "account" : "surface";

    public static QuotaScope ParseScope(string? column) =>
        column == "surface" ? QuotaScope.Surface : QuotaScope.Account;
}

/// <summary>
/// One observation of a provider's quota. Quota state is a separate system
/// from usage history: token counts cannot reproduce a subscription
/// allowance.
///
/// Usage amounts are plain numbers in the provider's own unit, not money, so
/// they are floating point like the schema's REAL columns.
/// </summary>
public sealed record QuotaSnapshot(
    string Provider,
    string Key,
    string Name,
    QuotaScope Scope,
    long ObservedAtSeconds,
    double? Used,
    double? Remaining,
    double? Limit,
    string? Unit,
    double? PercentageUsed,
    long? WindowStartedAtSeconds,
    long? ResetAtSeconds,
    QuotaStatus Status,
    string Source)
{
    /// <summary>
    /// Identifies the window itself: quota identity plus window start.
    /// Notification deduplication keys on this rather than on the reset
    /// time, because a banked reset moves the reset time and keying on it
    /// would suppress the re-armed alert. Null when the provider does not
    /// report a window start.
    /// </summary>
    public string? CycleToken => WindowStartedAtSeconds is long start
        ? $"{Provider}:{Key}:{start}"
        : null;

    /// <summary>
    /// The status to show at <paramref name="now"/>. Once the reset time
    /// passes, the window is waiting for the provider to confirm the reset,
    /// never assumed to have one.
    /// </summary>
    public QuotaStatus StatusAt(long now) =>
        ResetAtSeconds is long reset && reset <= now ? QuotaStatus.ResetPending : Status;
}

/// <summary>
/// The banked_resets.status column. Unknown is required: Burnline observes
/// rather than controls these, so a reset that disappears without an
/// observable transition is not guessed to be consumed.
/// </summary>
public enum BankedResetStatus
{
    Held,
    Consumed,
    Expired,
    Unknown,
}

public static class BankedResetColumns
{
    public static string ToColumn(this BankedResetStatus status) => status switch
    {
        BankedResetStatus.Held => "held",
        BankedResetStatus.Consumed => "consumed",
        BankedResetStatus.Expired => "expired",
        _ => "unknown",
    };

    public static BankedResetStatus ParseStatus(string? column) => column switch
    {
        "held" => BankedResetStatus.Held,
        "consumed" => BankedResetStatus.Consumed,
        "expired" => BankedResetStatus.Expired,
        _ => BankedResetStatus.Unknown,
    };
}

/// <summary>
/// A consumable that clears a usage window early.
///
/// It is not extra allowance: it does not raise a limit or add capacity. It
/// sets consumed usage back to zero and is spent doing so. Unused, it
/// expires and is lost. A window resets; a banked reset expires.
/// </summary>
public sealed record BankedReset(
    string Provider,
    string SourceResetId,
    string? AppliesToQuotaKey,
    long? GrantedAtSeconds,
    long? ExpiresAtSeconds,
    long? ConsumedAtSeconds,
    BankedResetStatus Status,
    string Source,
    long ObservedAtSeconds)
{
    /// <summary>
    /// Seconds left to use this reset, for the expiry countdown. Null
    /// unless it is held and has a known expiry; zero once the expiry has
    /// passed but the provider has not yet confirmed it, since that is
    /// never assumed.
    /// </summary>
    public long? SecondsUntilExpiry(long now)
    {
        if (Status != BankedResetStatus.Held || ExpiresAtSeconds is not long expires) return null;
        return Math.Max(0, expires - now);
    }

    /// <summary>The same reset with the given fields replaced. A null
    /// parameter keeps the field it stands for, except the status and the
    /// consumed time, which are the point of the call.</summary>
    public BankedReset With(BankedResetStatus status, long? consumedAtSeconds,
                            long? grantedAtSeconds = null, long? observedAtSeconds = null) =>
        this with
        {
            Status = status,
            ConsumedAtSeconds = consumedAtSeconds,
            GrantedAtSeconds = grantedAtSeconds ?? GrantedAtSeconds,
            ObservedAtSeconds = observedAtSeconds ?? ObservedAtSeconds,
        };

    /// <summary>Equal apart from when it was last seen.</summary>
    public bool SameState(BankedReset other) =>
        Status == other.Status && ExpiresAtSeconds == other.ExpiresAtSeconds
        && AppliesToQuotaKey == other.AppliesToQuotaKey && ConsumedAtSeconds == other.ConsumedAtSeconds;
}
