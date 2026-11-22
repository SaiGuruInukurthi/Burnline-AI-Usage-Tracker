//
//  StatusService.cs
//  Burnline (Windows port)
//
//  Copyright (C) 2026 Challapalli Harshavardhan Reddy
//  Licensed under the GNU Affero General Public License v3. See LICENSE and NOTICE.
//

using BurnlineCore.Models;
using BurnlineCore.Money;
using BurnlineCore.Time;
using BurnlineCore.Usage;
using BurnlineStore.Database;
using BurnlineServices.Aggregation;
using Microsoft.Data.Sqlite;

namespace BurnlineServices.Status;

/// <summary>Today's totals, for the tray's title and the popover's headline.</summary>
public sealed record TodayStatus(long Tokens, Nanodollars Cost, double? CostCoverage, long EndsAtSeconds);

/// <summary>One session producing usage right now, named for its project.</summary>
public sealed record ActiveSession(long Id, string Name, string? Provider, Nanodollars CostPerHour);

/// <summary>
/// A provider producing usage right now, from its recent events alone. The
/// token rates are the figures a person can picture: the processed rate
/// counts cache re-reads, the new-token rate does not, because an agent
/// re-reads its whole conversation from cache on every reply.
/// </summary>
public sealed record LiveActivity(
    string Provider,
    string? Model,
    string? Project,
    double TokensPerMinute,
    Nanodollars CostPerMinute,
    long EndsAtSeconds,
    double NewTokensPerMinute,
    IReadOnlyList<ActiveSession> Sessions)
{
    /// <summary>Equivalent cost an hour across every active session: what heat is measured by.</summary>
    public Nanodollars CostPerHour =>
        new(Sessions.Aggregate(0L, (sum, session) => checked(sum + session.CostPerHour.Value)));
}

/// <summary>
/// What the tray shows that is not quota: today's totals and live
/// activity. Every read that fails reads as "no figure" rather than an
/// error: the tray must never be blank for a reason it cannot show.
/// </summary>
public sealed class StatusService(
    AggregationService aggregation, LocalCalendar calendar, TimeProvider? timeProvider = null)
{
    private readonly TimeProvider clock = timeProvider ?? TimeProvider.System;

    /// <summary>A provider is live while its last event is this recent.</summary>
    public const long LiveWindow = 2 * 60;

    /// <summary>The span its rate is measured over: the stretch heat is judged by.</summary>
    public const long RateWindow = HeatScale.Span;

    private long NowUtcSeconds() => clock.GetUtcNow().ToUnixTimeSeconds();

    /// <summary>Today's totals, or null when the store cannot answer.</summary>
    public TodayStatus? Today()
    {
        var day = calendar.DayWindow(NowUtcSeconds());
        return Summary(new RangePreset.Custom(day)) is { } summary
            ? new TodayStatus(summary.Totals.Tokens.Processed, summary.Totals.Cost,
                              summary.Totals.CostCoverage, day.EndUtcSeconds)
            : null;
    }

    /// <summary>
    /// The provider whose usage arrived most recently, if within
    /// <see cref="LiveWindow"/>, with its pace over the last
    /// <see cref="RateWindow"/> and the model and project it is mostly
    /// using.
    /// </summary>
    public LiveActivity? Live()
    {
        try
        {
            var now = NowUtcSeconds();
            var recentRange = new RangePreset.Custom(new TimeWindow(now - RateWindow, now + 1));
            var latest = Breakdown(recentRange, BreakdownKey.Provider)?
                .Where(row => row.LastUsedUtcSeconds is not null)
                .MaxBy(row => row.LastUsedUtcSeconds!.Value);
            if (latest is null
                || latest.Key is not GroupKey.OfProvider(var provider)
                || latest.LastUsedUtcSeconds is not { } lastUsed
                || now - lastUsed > LiveWindow)
                return null;

            var only = UsageFilters.OfProviders(new HashSet<string> { provider });
            var model = Breakdown(recentRange, BreakdownKey.Model, only)?.FirstOrDefault()?.Name;
            var project = Breakdown(recentRange, BreakdownKey.Project, only)?.FirstOrDefault()?.Name;
            var minutes = (double)RateWindow / 60;
            var perHour = 3_600 / RateWindow;
            var sessions = new List<ActiveSession>();
            foreach (var row in Breakdown(recentRange, BreakdownKey.Session)
                         ?? Array.Empty<BreakdownRow>())
            {
                if (row.Key is not GroupKey.OfSession(var id)) continue;
                if (row.LastUsedUtcSeconds is not { } last) continue;
                if (now - last > LiveWindow) continue;
                sessions.Add(new ActiveSession(
                    id, row.Name, row.Provider,
                    new Nanodollars(checked(row.Totals.Cost.Value * perHour))));
            }
            var tokens = latest.Totals.Tokens;
            return new LiveActivity(
                provider, model, project,
                tokens.Processed / minutes,
                new Nanodollars(latest.Totals.Cost.Value / (long)minutes),
                lastUsed + LiveWindow,
                (tokens.Processed - tokens.CachedInput) / minutes,
                sessions);
        }
        catch (OverflowException)
        {
            return null;
        }
    }

    /// <summary>
    /// How hard this history works when it works, from the last
    /// <see cref="HeatScale.Lookback"/> of usage: the scale live
    /// heat is judged on. A store that cannot answer leaves the default
    /// scale in place.
    /// </summary>
    public HeatScale Scale()
    {
        var now = NowUtcSeconds();
        try
        {
            return new HeatScale(
                aggregation.BusySpanCosts(new TimeWindow(now - HeatScale.Lookback, now),
                                           HeatScale.Span));
        }
        catch (StoreException)
        {
            return HeatScale.Starting;
        }
        catch (SqliteException)
        {
            return HeatScale.Starting;
        }
    }

    /// <summary>
    /// What this machine sent to <paramref name="provider"/> from
    /// <paramref name="fromSeconds"/> until now, or until
    /// <paramref name="untilSeconds"/> if that is sooner: a window waiting
    /// for its reset to be confirmed counts nothing after it.
    /// </summary>
    public UsageTotals? Usage(string provider, long fromSeconds, long? untilSeconds)
    {
        var now = NowUtcSeconds();
        var end = Math.Min(now, untilSeconds ?? now);
        if (end <= fromSeconds) return null;
        return Summary(new RangePreset.Custom(new TimeWindow(fromSeconds, end)),
                        UsageFilters.OfProviders(new HashSet<string> { provider }))?.Totals;
    }

    /// <summary>The range's headline figures, or null when the store cannot answer.</summary>
    private UsageSummary? Summary(RangePreset range, UsageFilters? filters = null)
    {
        try
        {
            return aggregation.Summary(range, filters);
        }
        catch (StoreException)
        {
            return null;
        }
        catch (SqliteException)
        {
            return null;
        }
    }

    /// <summary>The range's rows, or null when the store cannot answer.</summary>
    private IReadOnlyList<BreakdownRow>? Breakdown(RangePreset range, BreakdownKey by,
                                                   UsageFilters? filters = null)
    {
        try
        {
            return aggregation.Breakdown(range, by, filters);
        }
        catch (StoreException)
        {
            return null;
        }
        catch (SqliteException)
        {
            return null;
        }
    }
}
