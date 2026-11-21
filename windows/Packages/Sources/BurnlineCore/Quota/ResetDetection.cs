//
//  ResetDetection.cs
//  Burnline (Windows port)
//
//  Copyright (C) 2026 Challapalli Harshavardhan Reddy
//  Licensed under the GNU Affero General Public License v3. See LICENSE and NOTICE.
//

namespace BurnlineCore.Quota;

/// <summary>
/// Something about a quota that the provider has confirmed, for
/// notifications to act on. Only a fresh reading confirms anything: local
/// time passing an old reset time never does.
/// </summary>
public abstract record QuotaEvent
{
    /// <summary>
    /// A new window began. Unless the cause is Scheduled it began before
    /// the old window was due to end, and its start is a discontinuity
    /// that burn rate must not average across.
    /// </summary>
    public sealed record WindowReset(string Provider, string Key, string? CycleToken, ResetCause Cause)
        : QuotaEvent;

    /// <summary>
    /// The provider moved the reset time within the same window.
    /// Countdowns follow the new time; nothing re-arms.
    /// </summary>
    public sealed record ResetTimeMoved(string Provider, string Key, long FromSeconds, long ToSeconds)
        : QuotaEvent;

    /// <summary>
    /// A banked reset changed status: newly seen, consumed, expired, or
    /// gone from view without a reason.
    /// </summary>
    public sealed record BankedResetChanged(BankedReset Reset) : QuotaEvent;
}

/// <summary>Why a window reset.</summary>
public enum ResetCause
{
    /// <summary>The window ran its course.</summary>
    Scheduled,
    /// <summary>The user spent a banked reset: one left the provider's
    /// list, or was marked spent, in the same read.</summary>
    BankedReset,
    /// <summary>The provider reset usage itself, as Codex and Claude
    /// sometimes do for everyone: the window ended early and no banked
    /// reset was spent.</summary>
    Provider,
    /// <summary>The window ended early, and the source cannot see banked
    /// resets to say why.</summary>
    Early,
}

/// <summary>
/// An early reset awaiting its banked-reset explanation. Stored through the
/// grace period so restarting does not lose the reset or its before figure.
/// </summary>
public sealed record PendingQuotaReset(
    string Provider,
    string Key,
    string? CycleToken,
    QuotaSnapshot? Before,
    long SeenAtSeconds);

/// <summary>
/// Turns a provider's reading into a snapshot that continues the window it
/// belongs to, and says when a window has reset.
///
/// A reset is confirmed when the reset time advances: if the old window had
/// already ended, it was the scheduled reset; if not, usage must also have
/// fallen, which is what spending a banked reset looks like. An advance
/// with usage still rising is the provider moving the time, not a reset. A
/// fall of ResetDrop points or more with the reset time unchanged, or with
/// none reported, is a reset too: a provider resetting everyone's usage can
/// leave the reset time where it was. Early resets are reported as Early;
/// the caller, which sees the banked resets, says which kind they were.
/// </summary>
public static class ResetDetector
{
    /// <summary>
    /// How far a reset time may drift within one window. Providers round
    /// and re-derive it; a real reset moves it by hours.
    /// </summary>
    public const long AdvanceToleranceSeconds = 15 * 60;

    /// <summary>A fall in usage this large within one window is a reset, not rounding.</summary>
    public const double ResetDropPercent = 20.0;

    /// <summary>
    /// The snapshot for one window of a reading, and the event the change
    /// from <paramref name="previous"/> amounts to, if any.
    /// </summary>
    public static (QuotaSnapshot Snapshot, QuotaEvent? Event) Snapshot(
        QuotaWindowReading window, QuotaReading reading, QuotaSnapshot? previous)
    {
        long? derivedStart = window.ResetAtSeconds is long reset && window.WindowSeconds is long seconds
            ? reset - seconds
            : null;
        long? start = previous?.WindowStartedAtSeconds ?? derivedStart;
        QuotaEvent? quotaEvent = null;

        double used = previous?.PercentageUsed ?? 0;
        bool dropped = previous is not null && used - window.PercentUsed >= ResetDropPercent;

        if (previous is not null
            && previous.ResetAtSeconds is long old && window.ResetAtSeconds is long @new
            && (@new > old + AdvanceToleranceSeconds || @new < old - AdvanceToleranceSeconds))
        {
            if (@new > old + AdvanceToleranceSeconds)
            {
                bool due = old <= reading.ObservedAtSeconds;
                if (previous.WindowStartedAtSeconds is long restarted && restarted >= old)
                {
                    // The fall was seen first and already began this window;
                    // the new reset time only confirms it.
                }
                else if (due || window.PercentUsed < used)
                {
                    // A scheduled window began when the old one ended.
                    start = derivedStart ?? (due ? old : reading.ObservedAtSeconds);
                    quotaEvent = new QuotaEvent.WindowReset(reading.Provider, window.Key,
                        start is long tokenStart ? CycleToken(reading.Provider, window.Key, tokenStart) : null,
                        due ? ResetCause.Scheduled : ResetCause.Early);
                }
                else
                {
                    quotaEvent = new QuotaEvent.ResetTimeMoved(reading.Provider, window.Key, old, @new);
                }
            }
            else
            {
                quotaEvent = new QuotaEvent.ResetTimeMoved(reading.Provider, window.Key, old, @new);
            }
        }
        else if (dropped)
        {
            // The window started over where it stood. Past the old reset
            // time it is the scheduled reset, seen before its new reset
            // time is.
            start = reading.ObservedAtSeconds;
            bool due = previous?.ResetAtSeconds is long previousReset && previousReset <= reading.ObservedAtSeconds;
            quotaEvent = new QuotaEvent.WindowReset(reading.Provider, window.Key,
                CycleToken(reading.Provider, window.Key, reading.ObservedAtSeconds),
                due ? ResetCause.Scheduled : ResetCause.Early);
        }

        var snapshot = new QuotaSnapshot(
            reading.Provider, window.Key, window.Name, reading.Scope, reading.ObservedAtSeconds,
            Used: null, Remaining: null, Limit: null, Unit: "percent",
            PercentageUsed: window.PercentUsed, WindowStartedAtSeconds: start,
            ResetAtSeconds: window.ResetAtSeconds,
            Status: QuotaColumns.ForPercent(window.PercentUsed), Source: reading.Source);
        return (snapshot, quotaEvent);
    }

    /// <summary>The same text QuotaSnapshot.CycleToken produces.</summary>
    public static string CycleToken(string provider, string key, long startSeconds) =>
        $"{provider}:{key}:{startSeconds}";
}

/// <summary>
/// Keeps the record of banked resets in step with what a provider reports.
///
/// The provider's word decides: a reset it calls redeemed is consumed, one
/// it still lists is held. One that disappears is expired if its expiry has
/// passed, and otherwise of unknown status, never assumed consumed.
/// </summary>
public static class BankedResetLedger
{
    /// <summary>
    /// The rows to save: those that are new or whose status or expiry
    /// changed. A null <paramref name="observed"/> means the source cannot
    /// see banked resets, so nothing changes.
    /// </summary>
    public static IReadOnlyList<BankedReset> Reconcile(
        IReadOnlyList<BankedReset> stored, IReadOnlyList<BankedReset>? observed, long now)
    {
        if (observed is null) return [];

        var known = new Dictionary<string, BankedReset>();
        foreach (var reset in stored)
        {
            known.TryAdd(reset.SourceResetId, reset);
        }

        var changes = new List<BankedReset>();
        foreach (var reset in observed)
        {
            known.TryGetValue(reset.SourceResetId, out var previous);
            long? consumedAt = reset.Status == BankedResetStatus.Consumed
                ? previous?.ConsumedAtSeconds ?? reset.ConsumedAtSeconds ?? now
                : null;
            var current = reset.With(reset.Status, consumedAt, reset.GrantedAtSeconds ?? previous?.GrantedAtSeconds);
            if (previous is null || !previous.SameState(current)) changes.Add(current);
        }

        var seen = observed.Select(reset => reset.SourceResetId).ToHashSet();
        foreach (var reset in stored)
        {
            if (seen.Contains(reset.SourceResetId) || reset.Status != BankedResetStatus.Held) continue;
            bool expired = reset.ExpiresAtSeconds is long expires && expires <= now;
            changes.Add(reset.With(expired ? BankedResetStatus.Expired : BankedResetStatus.Unknown,
                                    consumedAtSeconds: null, observedAtSeconds: now));
        }
        return changes;
    }
}
