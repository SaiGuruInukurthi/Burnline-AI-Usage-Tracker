//
//  Alerts.cs
//  Burnline (Windows port)
//
//  Copyright (C) 2026 Challapalli Harshavardhan Reddy
//  Licensed under the GNU Affero General Public License v3. See LICENSE and NOTICE.
//

using System.Globalization;
using System.Text;
using System.Text.Json;
using BurnlineCore.Money;
using BurnlineCore.Providers;
using BurnlineCore.Quota;
using BurnlineCore.Time;

namespace BurnlineCore.Models;

/// <summary>The notification_events.notification_type column.</summary>
public enum AlertKind
{
    /// <summary>A window crossed one of the warning thresholds.</summary>
    Threshold,
    /// <summary>A window reached 100%.</summary>
    LimitReached,
    /// <summary>A window that had reached its limit reset, as a fresh read confirmed.</summary>
    AvailableAgain,
    /// <summary>The provider reset a window's usage itself, with no banked reset spent.</summary>
    ProviderReset,
    /// <summary>At the current pace a window runs out before it resets.</summary>
    BurnRate,
    /// <summary>A held banked reset will expire soon, unused.</summary>
    BankedResetExpiring,
    /// <summary>A window is at or near its limit while a banked reset is
    /// held: the one combination the banked-reset ledger exists to catch.</summary>
    BankedResetUseful,
    DailySpend,
    WeeklySpend,
    /// <summary>Lifetime usage crossed one of the comparison corpus's milestones.</summary>
    Milestone,
}

/// <summary>The notification_events.notification_type column, as stored.</summary>
public static class AlertKindColumns
{
    public static string ToColumn(this AlertKind kind) => kind switch
    {
        AlertKind.Threshold => "threshold",
        AlertKind.LimitReached => "limit_reached",
        AlertKind.AvailableAgain => "available_again",
        AlertKind.ProviderReset => "provider_reset",
        AlertKind.BurnRate => "burn_rate",
        AlertKind.BankedResetExpiring => "banked_reset_expiring",
        AlertKind.BankedResetUseful => "banked_reset_useful",
        AlertKind.DailySpend => "daily_spend",
        AlertKind.WeeklySpend => "weekly_spend",
        _ => "milestone",
    };

    /// <summary>Null for a value this build does not know, so an unknown
    /// row is skipped rather than guessed.</summary>
    public static AlertKind? ParseKind(string? column) => column switch
    {
        "threshold" => AlertKind.Threshold,
        "limit_reached" => AlertKind.LimitReached,
        "available_again" => AlertKind.AvailableAgain,
        "provider_reset" => AlertKind.ProviderReset,
        "burn_rate" => AlertKind.BurnRate,
        "banked_reset_expiring" => AlertKind.BankedResetExpiring,
        "banked_reset_useful" => AlertKind.BankedResetUseful,
        "daily_spend" => AlertKind.DailySpend,
        "weekly_spend" => AlertKind.WeeklySpend,
        "milestone" => AlertKind.Milestone,
        _ => null,
    };
}

/// <summary>
/// What deduplication keys on. <see cref="CycleToken"/> names the window,
/// day or week an alert belongs to; for a quota it is the window's cycle
/// token, never its reset time, because a banked reset moves the reset time
/// and keying on it would hold back the re-armed alert.
/// </summary>
public sealed record AlertKey(
    string? Provider,
    string? QuotaKey,
    AlertKind Kind,
    double? Threshold,
    string CycleToken);

/// <summary>One notification, decided and worded.</summary>
public sealed record QuotaAlert(AlertKey Key, string Title, string Body, bool Silent)
{
    /// <summary>
    /// Recorded as fired but not shown: a 75% alert when the same read also
    /// crosses 90%, or a threshold alert a banked-reset alert speaks for.
    /// </summary>
}

/// <summary>
/// What a quota window measures, for choosing its alert thresholds. Plans
/// differ in which they have: Codex Pro and Claude's Ultra plan have no
/// 5-hour window, Claude Max does, so the settings show only the kinds a
/// provider reports.
/// </summary>
public enum QuotaWindowKind
{
    FiveHour,
    /// <summary>Weekly windows, including a model's own weekly limit.</summary>
    Weekly,
    /// <summary>Anything else: a free plan's monthly window, extra usage, a credit limit.</summary>
    Other,
}

public static class QuotaWindowKindExtensions
{
    /// <summary>
    /// From a quota key: <c>five_hour</c>, <c>weekly</c>,
    /// <c>seven_day_opus</c>, or a model limit's <c>id.five_hour</c>.
    /// </summary>
    public static QuotaWindowKind FromQuotaKey(string quotaKey)
    {
        var parts = quotaKey.Split('.');
        var kind = parts.Length > 0 ? parts[^1] : quotaKey;
        if (kind == "five_hour") return QuotaWindowKind.FiveHour;
        if (kind == "weekly" || kind.StartsWith("seven_day", StringComparison.Ordinal))
            return QuotaWindowKind.Weekly;
        return QuotaWindowKind.Other;
    }

    public static string ToColumn(this QuotaWindowKind kind) => kind switch
    {
        QuotaWindowKind.FiveHour => "five_hour",
        QuotaWindowKind.Weekly => "weekly",
        _ => "other",
    };

    public static QuotaWindowKind? ParseKind(string? column) => column switch
    {
        "five_hour" => QuotaWindowKind.FiveHour,
        "weekly" => QuotaWindowKind.Weekly,
        "other" => QuotaWindowKind.Other,
        _ => null,
    };
}

public static class QuotaWindowExtensions
{
    /// <summary>The kind of window this snapshot's quota measures.</summary>
    public static QuotaWindowKind WindowKind(this QuotaSnapshot window) =>
        QuotaWindowKindExtensions.FromQuotaKey(window.Key);

    /// <summary>The kinds of window this account has, in the order first reported.</summary>
    public static IReadOnlyList<QuotaWindowKind> WindowKinds(this ProviderQuotaState state)
    {
        var kinds = new List<QuotaWindowKind>();
        foreach (var window in state.Windows)
        {
            var kind = window.WindowKind();
            if (!kinds.Contains(kind)) kinds.Add(kind);
        }
        return kinds;
    }
}

/// <summary>
/// Which alerts the user wants. Saved as JSON by the app; the settings
/// interface edits it.
/// </summary>
public sealed record AlertSettings(
    IReadOnlyDictionary<AlertSettings.Target, IReadOnlyList<double>>? Thresholds,
    bool LimitReached,
    bool AvailableAgain,
    bool ProviderResets,
    bool BurnRate,
    bool BankedResets,
    Nanodollars? DailySpend,
    Nanodollars? WeeklySpend,
    bool Milestones,
    bool Achievements)
{
    /// <summary>One provider's rules for one kind of window.</summary>
    public sealed record Target(string Provider, QuotaWindowKind Kind);

    /// <summary>The percentages the settings offer for each window.</summary>
    public static readonly IReadOnlyList<double> ThresholdChoices = [50, 75, 90, 95];

    /// <summary>What a target with no rule of its own gets.</summary>
    public static readonly IReadOnlyList<double> DefaultThresholds =
        [QuotaThresholds.Warning, QuotaThresholds.Critical];

    /// <summary>
    /// A threshold alert re-arms within a window once usage falls this far
    /// below it, so a correction and a second climb alert again.
    /// </summary>
    public const double Hysteresis = 5.0;

    /// <summary>
    /// Burn-rate warnings wait until a window is this full: early in a
    /// window one burst projects an exhaustion that rarely happens.
    /// </summary>
    public const double BurnRateFloor = 50.0;

    /// <summary>A projected exhaustion this close to the reset is not worth a warning.</summary>
    public const long BurnRateMinimumLeadSeconds = 10 * 60;

    /// <summary>How long before a banked reset expires the reminder comes.</summary>
    public const long BankedResetReminderSeconds = 12 * 3_600;

    /// <summary>A provider's reset of a window used less than this is not worth saying.</summary>
    public const double ProviderResetFloor = 25.0;

    public AlertSettings() : this(null, true, true, true, true, true, null, null, true, true)
    {
    }

    /// <summary>
    /// The percentages that alert for a provider's kind of window, lowest
    /// first, the limit included when it is on.
    /// </summary>
    public IReadOnlyList<double> ThresholdsFor(string provider, QuotaWindowKind kind)
    {
        var chosen = Thresholds is not null && Thresholds.TryGetValue(new Target(provider, kind), out var rule)
            ? rule : DefaultThresholds;
        var set = chosen.Where(t => t > 0 && t < QuotaThresholds.Exhausted).ToHashSet();
        if (LimitReached) set.Add(QuotaThresholds.Exhausted);
        return set.OrderBy(t => t).ToList();
    }
}

/// <summary>
/// Saves and reads the alert settings as JSON, tolerantly: every field is
/// optional, so settings saved by an older build keep their choices and
/// take defaults for what is new, and a file that cannot be read leaves
/// the defaults in place rather than failing.
/// </summary>
public static class AlertSettingsJson
{
    /// <summary>The saved settings, or the defaults when none were saved or they cannot be read.</summary>
    public static AlertSettings Decode(ReadOnlySpan<byte> json)
    {
        try
        {
            var dto = JsonSerializer.Deserialize<Document>(json,
                new JsonSerializerOptions { PropertyNameCaseInsensitive = true })
                ?? throw new JsonException("no document");
            var thresholds = new Dictionary<AlertSettings.Target, IReadOnlyList<double>>();
            foreach (var rule in dto.Thresholds ?? [])
            {
                // An unknown provider or kind of window fails the whole
                // read, exactly as a typed decode would: the file is not
                // one this build understands.
                var provider = rule.Provider == ProviderKeys.ClaudeCode || rule.Provider == ProviderKeys.Codex
                    ? rule.Provider : throw new JsonException($"unknown provider '{rule.Provider}'");
                var kind = QuotaWindowKindExtensions.ParseKind(rule.Kind)
                    ?? throw new JsonException($"unknown window kind '{rule.Kind}'");
                thresholds[new AlertSettings.Target(provider, kind)] = rule.Percents ?? [];
            }
            return new AlertSettings(
                thresholds.Count > 0 ? thresholds : null,
                dto.LimitReached ?? true,
                dto.AvailableAgain ?? true,
                dto.ProviderResets ?? true,
                dto.BurnRate ?? true,
                dto.BankedResets ?? true,
                dto.DailySpendNanos is long daily ? new Nanodollars(daily) : null,
                dto.WeeklySpendNanos is long weekly ? new Nanodollars(weekly) : null,
                dto.Milestones ?? true,
                dto.Achievements ?? true);
        }
        catch (JsonException)
        {
            return new AlertSettings();
        }
    }

    public static byte[] Encode(AlertSettings settings)
    {
        var document = new Document
        {
            Thresholds = (settings.Thresholds ?? new Dictionary<AlertSettings.Target, IReadOnlyList<double>>())
                .Select(rule => new Rule(
                    rule.Key.Provider, rule.Key.Kind.ToColumn(), rule.Value.ToList()))
                .OrderBy(rule => rule.Provider, StringComparer.Ordinal)
                .ThenBy(rule => rule.Kind, StringComparer.Ordinal)
                .ToList(),
            LimitReached = settings.LimitReached,
            AvailableAgain = settings.AvailableAgain,
            ProviderResets = settings.ProviderResets,
            BurnRate = settings.BurnRate,
            BankedResets = settings.BankedResets,
            DailySpendNanos = settings.DailySpend?.Value,
            WeeklySpendNanos = settings.WeeklySpend?.Value,
            Milestones = settings.Milestones,
            Achievements = settings.Achievements,
        };
        return JsonSerializer.SerializeToUtf8Bytes(document,
            new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase });
    }

    private sealed record Document(
        IReadOnlyList<Rule>? Thresholds = null,
        bool? LimitReached = null,
        bool? AvailableAgain = null,
        bool? ProviderResets = null,
        bool? BurnRate = null,
        bool? BankedResets = null,
        long? DailySpendNanos = null,
        long? WeeklySpendNanos = null,
        bool? Milestones = null,
        bool? Achievements = null);

    private sealed record Rule(string Provider, string Kind, IReadOnlyList<double>? Percents);
}

/// <summary>
/// Decides which alerts a fresh quota reading or a usage sync calls for,
/// and words them. Pure: the caller keeps <c>fired</c>, the set of alerts
/// already sent, and records what is returned.
///
/// Only fresh figures alert. A window whose figure is stale, or whose
/// reset time has passed without a read confirming the reset, alerts
/// nothing (EC-T6). Each quota keeps its own state, so simultaneous
/// resets are independent (EC-Q7).
/// </summary>
public sealed record AlertPlanner(AlertSettings Settings, LocalCalendar Calendar, CultureInfo? Culture = null)
{
    /// <summary>
    /// Alerts for one provider's fresh reading. <paramref name="previous"/>
    /// holds each window's figure from before the reading.
    /// </summary>
    public IReadOnlyList<QuotaAlert> QuotaAlerts(
        IReadOnlyDictionary<string, QuotaSnapshot> previous,
        ProviderQuotaState state,
        IReadOnlyList<QuotaEvent> events,
        IReadOnlyDictionary<string, BurnRate> burnRates,
        long now,
        HashSet<AlertKey> fired)
    {
        if (state.IsStale(now)) return [];
        var alerts = new List<QuotaAlert>();
        var label = Label(state.Provider, state.Windows.FirstOrDefault()?.Scope);
        var held = Settings.BankedResets
            ? state.HeldResets.Where(reset => reset.ExpiresAtSeconds is not long expiry || expiry > now).ToList()
            : [];

        foreach (var @event in events)
        {
            if (@event is not QuotaEvent.WindowReset(_, var key, _, var cause)) continue;
            if (!previous.TryGetValue(key, out var beforeWindow)
                || beforeWindow.PercentageUsed is not double before) continue;
            var window = state.Windows.FirstOrDefault(w => w.Key == key);
            if (window is null || now - window.ObservedAtSeconds > ProviderQuotaState.StaleAfterSeconds) continue;

            var name = Lowered(window.Name);
            var blocked = before >= QuotaThresholds.Exhausted;
            void Alert(AlertKind kind, string title, string body)
            {
                var alertKey = new AlertKey(state.Provider, key, kind, null, CycleOf(window));
                if (!fired.Add(alertKey)) return;
                alerts.Add(new QuotaAlert(alertKey, title, body, Silent: false));
            }

            if (cause == ResetCause.Provider && Settings.ProviderResets && before >= AlertSettings.ProviderResetFloor)
            {
                // Said in place of available again: it explains why.
                Alert(AlertKind.ProviderReset, $"{Company(state.Provider)} reset your {label} {name} usage",
                    (blocked ? $"You can use {label} again. " : "")
                    + $"The window is back to {(int)(window.PercentageUsed ?? 0)}% early, "
                    + "and no banked reset was spent.");
            }
            else if (blocked && Settings.AvailableAgain)
            {
                Alert(AlertKind.AvailableAgain, $"{label} is available again",
                    $"Your {name} allowance has reset.");
            }
        }

        foreach (var window in state.Windows)
        {
            if (window.PercentageUsed is not double percent) continue;
            if (now - window.ObservedAtSeconds > ProviderQuotaState.StaleAfterSeconds) continue;
            // A window whose reset time has passed without a fresh read
            // confirming the reset alerts nothing: never assume one (EC-T6).
            if (window.ResetAtSeconds is long reset && reset <= now) continue;

            var cycle = CycleOf(window);
            AlertKey Key(AlertKind kind, double? threshold = null) =>
                new(state.Provider, window.Key, kind, threshold, cycle);
            var name = Lowered(window.Name);
            var thresholds = Settings.ThresholdsFor(state.Provider, window.WindowKind());
            foreach (var threshold in thresholds.Where(t => percent < t - AlertSettings.Hysteresis))
                fired.Remove(Key(KindOf(threshold), threshold));

            var spokenFor = false;
            if (held.Count > 0 && percent >= QuotaThresholds.Critical
                && fired.Add(Key(AlertKind.BankedResetUseful)))
            {
                var reached = percent >= QuotaThresholds.Exhausted;
                alerts.Add(new QuotaAlert(
                    Key(AlertKind.BankedResetUseful),
                    $"{label} {name} limit {(reached ? "reached" : "nearly reached")}",
                    HeldSentence(held, now), Silent: false));
                spokenFor = true;
            }

            var crossed = thresholds.Where(t => percent >= t && !fired.Contains(Key(KindOf(t), t))).ToList();
            foreach (var threshold in crossed)
            {
                var alertKey = Key(KindOf(threshold), threshold);
                fired.Add(alertKey);
                string title, body;
                if (threshold >= QuotaThresholds.Exhausted)
                {
                    title = $"{label} usage limit reached";
                    body = window.ResetAtSeconds is long resetAt
                        ? $"Your {name} window is expected to reset {At(resetAt, now)}."
                        : $"Your {name} window has no reset time yet.";
                }
                else
                {
                    title = $"{label} {name} usage reached {(int)threshold}%";
                    body = window.ResetAtSeconds is long resetAt
                        ? $"Resets in {Countdown.Compact(resetAt - now)}." : "";
                }
                alerts.Add(new QuotaAlert(alertKey, title, body,
                    Silent: spokenFor || threshold != crossed[^1]));
            }

            if (Settings.BurnRate && percent >= AlertSettings.BurnRateFloor
                && percent < QuotaThresholds.Exhausted
                && burnRates.TryGetValue(window.Key, out var rate)
                && rate.ExhaustionLead is long lead
                && lead >= AlertSettings.BurnRateMinimumLeadSeconds
                && fired.Add(Key(AlertKind.BurnRate)))
            {
                // A pace drawn from the whole window is not a rise happening now.
                var recent = rate.Basis != BurnRateBasis.Window;
                alerts.Add(new QuotaAlert(
                    Key(AlertKind.BurnRate),
                    recent ? $"{label} usage is rising quickly" : $"{label} usage is on pace to run out",
                    (recent ? "At the current rate" : "At this window's pace so far")
                    + $", your {name} allowance may run out about {Countdown.Spoken(lead)} before reset.",
                    Silent: false));
            }
        }

        // One reminder per expiry: Claude grants several resets that end together.
        foreach (var group in held.Where(reset => reset.ExpiresAtSeconds is not null)
            .GroupBy(reset => reset.ExpiresAtSeconds!.Value).OrderBy(g => g.Key))
        {
            var expiry = group.Key;
            var resets = group.ToList();
            var left = expiry - now;
            if (left <= 0 || left > AlertSettings.BankedResetReminderSeconds) continue;
            var alertKey = new AlertKey(state.Provider, null, AlertKind.BankedResetExpiring, null,
                $"expires:{expiry}");
            if (!fired.Add(alertKey)) continue;
            var what = resets.Count == 1
                ? $"Your banked {label} reset expires"
                : $"Your {resets.Count} banked {label} resets expire";
            alerts.Add(new QuotaAlert(alertKey, $"{what} in {Countdown.Compact(left)}",
                $"Unused, {(resets.Count == 1 ? "it is" : "they are")} lost {At(expiry, now)}.",
                Silent: false));
        }
        return alerts;
    }

    /// <summary>
    /// Spend alerts after a usage sync. <paramref name="day"/> and
    /// <paramref name="week"/> are the local day's and week's equivalent
    /// cost so far; <paramref name="now"/> decides which day and week.
    /// </summary>
    public IReadOnlyList<QuotaAlert> SpendAlerts(Nanodollars day, Nanodollars week, long now,
        HashSet<AlertKey> fired)
    {
        var alerts = new List<QuotaAlert>();
        void Check(AlertKind kind, Nanodollars total, Nanodollars? limit, string cycle, string period)
        {
            if (limit is not Nanodollars limitNanos || total.Value < limitNanos.Value) return;
            var key = new AlertKey(null, null, kind, (double)limitNanos.Value, cycle);
            if (!fired.Add(key)) return;
            alerts.Add(new QuotaAlert(key, $"{period} equivalent cost passed {Money(limitNanos)}",
                $"{Money(total)} so far at API prices.", Silent: false));
        }
        Check(AlertKind.DailySpend, day, Settings.DailySpend,
            $"day:{Calendar.DayContaining(now).Date:yyyy-MM-dd}", "Today's");
        Check(AlertKind.WeeklySpend, week, Settings.WeeklySpend,
            $"week:{Calendar.DayContaining(Calendar.WeekContaining(now).StartUtcSeconds).Date:yyyy-MM-dd}",
            "This week's");
        return alerts;
    }

    // Wording

    /// <summary>
    /// Claude's quota covers the whole account, not only Claude Code, so it
    /// is named for the account.
    /// </summary>
    internal static string Label(string provider, QuotaScope? scope)
    {
        if (provider == ProviderKeys.ClaudeCode && scope != QuotaScope.Surface) return "Claude";
        return provider == ProviderKeys.ClaudeCode ? "Claude Code" : "Codex";
    }

    /// <summary>Who resets a provider's usage.</summary>
    internal static string Company(string provider) =>
        provider == ProviderKeys.ClaudeCode ? "Anthropic" : "OpenAI";

    /// <summary>"Weekly · Opus" reads "weekly · Opus" mid-sentence.</summary>
    internal static string Lowered(string name)
    {
        if (string.IsNullOrEmpty(name)) return name;
        return char.ToLowerInvariant(name[0]) + name[1..];
    }

    internal static AlertKind KindOf(double threshold) =>
        threshold >= QuotaThresholds.Exhausted ? AlertKind.LimitReached : AlertKind.Threshold;

    /// <summary>
    /// The window's cycle token, or, when the provider gives no window
    /// start, one token for the quota, which only the hysteresis re-arms.
    /// </summary>
    internal static string CycleOf(QuotaSnapshot window) =>
        window.CycleToken ?? $"{window.Provider}:{window.Key}:open";

    private string At(long instantSeconds, long now)
    {
        var moment = Countdown.Moment(instantSeconds, now, Calendar, Culture);
        return moment.Length > 0 && char.IsAsciiDigit(moment[0]) ? $"at {moment}" : $"on {moment}";
    }

    private string HeldSentence(IReadOnlyList<BankedReset> held, long now)
    {
        var first = held.Where(reset => reset.ExpiresAtSeconds is not null)
            .Select(reset => reset.ExpiresAtSeconds!.Value).ToList();
        var soonest = first.Count > 0 ? first.Min() : (long?)null;
        var until = soonest is long expiry ? $" until {Countdown.Moment(expiry, now, Calendar, Culture)}" : "";
        return held.Count == 1
            ? $"You have a banked reset available{until}."
            : $"You have {held.Count} banked resets available{(soonest is null ? "" : $"; the first lasts{until}")}.";
    }

    private string Money(Nanodollars amount)
    {
        // "$8,567" and "$5", not "$8,567.00" and "$5.00": cents say nothing
        // at that size, or when there are none.
        var culture = Culture ?? CultureInfo.CurrentCulture;
        if (amount.Value >= 100 * Nanodollars.PerDollar || amount.Value % Nanodollars.PerDollar == 0)
            return '$' + (amount.Value / (decimal)Nanodollars.PerDollar).ToString("N0", culture);
        return '$' + (amount.Value / (decimal)Nanodollars.PerDollar).ToString("N2", culture);
    }
}
