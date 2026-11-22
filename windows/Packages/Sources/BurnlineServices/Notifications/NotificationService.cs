//
//  NotificationService.cs
//  Burnline (Windows port)
//
//  Copyright (C) 2026 Challapalli Harshavardhan Reddy
//  Licensed under the GNU Affero General Public License v3. See LICENSE and NOTICE.
//

using System.Globalization;
using BurnlineCore.Models;
using BurnlineCore.Quota;
using BurnlineCore.Time;
using BurnlineServices.Comparisons;
using BurnlineServices.Quota;
using BurnlineStore;
using BurnlineStore.Database;
using BurnlineStore.Repositories;
using Microsoft.Data.Sqlite;

namespace BurnlineServices.Notifications;

/// <summary>Whether the system lets Burnline show notifications.</summary>
public enum NotificationPermission
{
    NotDetermined,
    Denied,
    Allowed,
}

/// <summary>
/// Shows notifications, so tests can record them instead. The Windows
/// implementation that talks to the platform arrives with the tray in the
/// app phase; this service only needs the seam.
/// </summary>
public interface INotificationPoster
{
    /// <summary>Reading this never asks the user for anything.</summary>
    NotificationPermission Permission();

    /// <summary>Asks the user. Only in context, after saying why; never on launch.</summary>
    Task<bool> RequestPermissionAsync();

    /// <summary>Shows one notification. Throws when the system refuses it.</summary>
    Task PostAsync(string title, string body, string identifier);
}

/// <summary>
/// Turns quota updates and usage syncs into notifications, each sent once.
///
/// Every alert decided is recorded, shown or not, so a denied permission
/// degrades to silence and never to a backlog. Permission is asked for in
/// context: by onboarding, after explaining why; by the test button; and,
/// if neither ever asked, by the first alert there is to show, which is
/// then shown if allowed. Once refused, nothing asks again.
///
/// The Mac also announces fresh medals from here. The medal system is a
/// later phase on Windows; the achievement kind and the
/// <see cref="AchievementPrefix"/> it identifies itself with are reserved
/// so that work slots straight in.
///
/// The Mac runs this as a Swift actor. C# locks are not reentrant, so the
/// actor's one-at-a-time is a semaphore instead: a handler holds it across
/// its whole body, including the posting, which is what the actor's awaits
/// amounted to.
/// </summary>
public sealed class NotificationService
{
    /// <summary>Identifies an achievement notification, so a click on it can
    /// open the medals page. Reserved for the medal system's phase.</summary>
    public const string AchievementPrefix = "burnline.achievement";

    /// <summary>Alerts older than this belong to windows, days and weeks long over.</summary>
    public const long MemorySeconds = 40 * 86_400;

    private readonly BurnlineDatabase database;
    private readonly INotificationPoster poster;
    private readonly TimeProvider clock;
    private readonly SemaphoreSlim gate = new(1, 1);
    private AlertPlanner planner;
    private HashSet<AlertKey>? fired;
    /// <summary>Words the milestones, once the comparison corpus has loaded.</summary>
    private ComparisonCorpus? corpus;
    /// <summary>
    /// Lifetime tokens at the last check, first read when milestones are
    /// turned on. A fresh store has none: its first import only sets it,
    /// so a history imported at onboarding does not announce a billion.
    /// </summary>
    private double? lifetimeSeen;

    public NotificationService(
        BurnlineDatabase database,
        INotificationPoster poster,
        LocalCalendar calendar,
        TimeProvider clock,
        AlertSettings? settings = null,
        CultureInfo? culture = null)
    {
        this.database = database;
        this.poster = poster;
        this.clock = clock;
        planner = new AlertPlanner(settings ?? new AlertSettings(), calendar, culture);
    }

    /// <summary>The user changed their alert choices.</summary>
    public void Update(AlertSettings settings) => planner = planner with { Settings = settings };

    /// <summary>Alerts for one fresh quota reading.</summary>
    public async Task HandleAsync(QuotaUpdate update)
    {
        await gate.WaitAsync();
        try
        {
            var firedNow = LoadFired();
            var rates = new Dictionary<string, BurnRate>();
            foreach (var (key, outcome) in update.State.BurnRates)
                if (outcome.Rate is not null) rates[key] = outcome.Rate;
            var alerts = planner.QuotaAlerts(update.Previous, update.State, update.Events, rates,
                NowSeconds(), firedNow);
            await DeliverAsync(alerts);
        }
        finally
        {
            gate.Release();
        }
    }

    /// <summary>Starts announcing milestones, worded from <paramref name="comparisonCorpus"/>.</summary>
    public void UseMilestones(ComparisonCorpus comparisonCorpus)
    {
        corpus = comparisonCorpus;
        var tokens = LifetimeTokens();
        lifetimeSeen = tokens > 0 ? tokens : null;
    }

    /// <summary>
    /// New usage was imported: checks the milestones and the spend alerts.
    /// The achievements check joins this when the medal system arrives.
    /// </summary>
    public async Task NoteUsageAsync()
    {
        await gate.WaitAsync();
        try
        {
            await CheckMilestoneAsync();
            await CheckSpendAsync();
        }
        finally
        {
            gate.Release();
        }
    }

    /// <summary>Whether the system lets Burnline notify. Reading it never asks.</summary>
    public NotificationPermission Permission() => poster.Permission();

    /// <summary>
    /// The in-app test. Asks for permission first if it was never asked,
    /// since the user just pressed the button. Says whether it was shown.
    /// </summary>
    public async Task<NotificationPermission> SendTestAsync()
    {
        var permission = poster.Permission();
        if (permission == NotificationPermission.NotDetermined)
            permission = await poster.RequestPermissionAsync()
                ? NotificationPermission.Allowed
                : NotificationPermission.Denied;
        if (permission != NotificationPermission.Allowed) return permission;
        try
        {
            await poster.PostAsync(
                "Burnline notifications are on",
                "Limits, resets and banked resets will appear like this.",
                "burnline.test");
            return NotificationPermission.Allowed;
        }
        catch
        {
            return NotificationPermission.Denied;
        }
    }

    /// <summary>Stable per alert, so the system replaces rather than stacks a repeat.</summary>
    public static string Identifier(AlertKey key) => string.Join(".",
        "burnline",
        key.Provider ?? "all",
        key.QuotaKey ?? "-",
        key.Kind.ToColumn(),
        key.Threshold is double threshold ? ((long)threshold).ToString(CultureInfo.InvariantCulture) : "-",
        key.CycleToken);

    private async Task CheckSpendAsync()
    {
        if (planner.Settings.DailySpend is null && planner.Settings.WeeklySpend is null) return;
        var now = NowSeconds();
        try
        {
            var day = planner.Calendar.DayContaining(now);
            var dayCost = database.Aggregation.TotalsIn(day.StartUtcSeconds, day.EndUtcSeconds).Cost;
            var week = planner.Calendar.WeekContaining(now);
            var weekCost = database.Aggregation.TotalsIn(week.StartUtcSeconds, week.EndUtcSeconds).Cost;
            var firedNow = LoadFired();
            var alerts = planner.SpendAlerts(dayCost, weekCost, now, firedNow);
            await DeliverAsync(alerts);
        }
        catch (Exception error) when (error is SqliteException or StoreException or OverflowException)
        {
            // A read that cannot be made alerts nothing this pass; the next
            // sync checks again with the figures it finds.
        }
    }

    /// <summary>
    /// The highest milestone lifetime usage passed since the last check,
    /// if any; each is announced once.
    /// </summary>
    private async Task CheckMilestoneAsync()
    {
        double? seen = lifetimeSeen;
        try
        {
            var total = LifetimeTokens();
            // Whatever happens below, the last-seen figure moves: the defer.
            lifetimeSeen = total > 0 ? total : null;

            if (corpus is null || total <= 0) return;
            if (!planner.Settings.Milestones || seen is null) return;
            var text = corpus.Milestone(total, seen.Value);
            if (text is null) return;
            double? crossed = null;
            foreach (var milestone in corpus.Milestones)
                if (milestone.Tokens > seen && milestone.Tokens <= total
                    && (crossed is null || milestone.Tokens > crossed))
                    crossed = milestone.Tokens;
            if (crossed is null) return;

            var firedNow = LoadFired();
            var key = new AlertKey(null, null, AlertKind.Milestone, crossed, "lifetime");
            if (!firedNow.Add(key)) return;
            await DeliverAsync([new QuotaAlert(key, "Milestone", text, Silent: false)]);
        }
        catch (Exception error) when (error is SqliteException or StoreException or OverflowException)
        {
            // The reading could not be made; the last-seen figure stays, so
            // an unreadable hour is never announced from either end.
        }
    }

    /// <summary>Lifetime processed tokens, or zero before anything is tracked.</summary>
    private double LifetimeTokens()
    {
        var earliest = database.Aggregation.Earliest();
        if (earliest is not long start) return 0;
        return database.Aggregation.TotalsIn(start, NowSeconds()).ProcessedTokens;
    }

    private HashSet<AlertKey> LoadFired()
    {
        if (fired is not null) return fired;
        HashSet<AlertKey> loaded;
        try
        {
            loaded = database.Notifications.Fired(NowSeconds() - MemorySeconds);
        }
        catch (Exception error) when (error is SqliteException or StoreException)
        {
            loaded = [];
        }
        fired = loaded;
        return loaded;
    }

    private async Task DeliverAsync(IReadOnlyList<QuotaAlert> alerts)
    {
        if (alerts.Count == 0) return;
        var now = NowSeconds();
        foreach (var alert in alerts)
        {
            try
            {
                database.Notifications.Record(alert.Key, now);
            }
            catch (Exception error) when (error is SqliteException or StoreException)
            {
                // The record is convenience: a store that will not take it
                // never costs the alert itself.
            }
        }
        foreach (var alert in alerts.Where(alert => !alert.Silent))
            await ShowAsync(alert.Title, alert.Body, Identifier(alert.Key));
    }

    /// <summary>
    /// Posts one notification, asking for permission first if it was never
    /// asked, since there is now something to show.
    /// </summary>
    private async Task ShowAsync(string title, string body, string identifier)
    {
        var permission = poster.Permission();
        if (permission == NotificationPermission.NotDetermined)
            permission = await poster.RequestPermissionAsync()
                ? NotificationPermission.Allowed
                : NotificationPermission.Denied;
        if (permission != NotificationPermission.Allowed) return;
        try
        {
            await poster.PostAsync(title, body, identifier);
        }
        catch
        {
            // The system refused the notification; the alert is recorded
            // either way.
        }
    }

    private long NowSeconds() => clock.GetUtcNow().ToUnixTimeSeconds();
}
