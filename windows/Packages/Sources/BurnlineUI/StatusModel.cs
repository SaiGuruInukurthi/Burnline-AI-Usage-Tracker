//
//  StatusModel.cs
//  Burnline (Windows port)
//
//  Copyright (C) 2026 Challapalli Harshavardhan Reddy
//  Licensed under the GNU Affero General Public License v3. See LICENSE and NOTICE.
//

using BurnlineCore.Models;
using BurnlineCore.Providers;
using BurnlineCore.Quota;
using BurnlineCore.Time;
using BurnlineServices.Quota;
using BurnlineServices.Status;
using BurnlineStore.Database;

namespace BurnlineUI;

/// <summary>
/// Everything the tray shows, kept current by pushed changes rather than
/// polling, so the flyout opens instantly from what is already here.
/// It exists before ingestion starts, empty, so the interface can be built
/// at launch; <see cref="Connect"/> fills it once the services are up.
/// Ported from the Mac's <c>StatusModel.swift</c>.
/// </summary>
public sealed class StatusModel : IDisposable
{
    private readonly TimeProvider clock;
    private readonly SemaphoreSlim gate = new(1, 1);
    private CancellationTokenSource? lifetime;
    private Task? pump;
    private ChangeFeed.ChangeSubscription? feed;
    private StatusServices? services;

    public TodayStatus? Today { get; private set; }
    public IReadOnlyList<ProviderQuotaState> Quotas { get; private set; } = [];
    public LiveActivity? Live { get; private set; }
    public HeatScale HeatScale { get; private set; } = HeatScale.Starting;
    public LocalCalendar Calendar { get; private set; } = new(TimeZoneInfo.Local);
    public bool Refreshing { get; private set; }
    public StoreFailure? StoreFailure { get; private set; }
    public bool FailedToStart { get; private set; }
    /// <summary>Counts requests to bring the dashboard forward from outside
    /// a view, as a notification's click does.</summary>
    public long DashboardRequests { get; private set; }

    /// <summary>Raised whenever a figure the tray shows may have changed.</summary>
    public event EventHandler? Changed;

    public StatusModel(TimeProvider? clock = null) =>
        this.clock = clock ?? TimeProvider.System;

    public void RequestDashboard()
    {
        DashboardRequests++;
        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Starts following the services: the figures already stored
    /// first, then every change as it is pushed, and a fresh day at
    /// midnight.</summary>
    public void Connect(StatusService status, QuotaActor quota, ChangeFeed changes,
                        LocalCalendar calendar)
    {
        services = new StatusServices(status, quota);
        Calendar = calendar;
        StoreFailure = null;
        FailedToStart = false;

        feed = changes.Subscribe();
        pump = Task.Run(PumpAsync);
        FireAndForget(ReloadUsageAsync);
        FireAndForget(LoadScaleAsync);

        lifetime = new CancellationTokenSource();
        FireAndForget(MidnightAsync);
    }

    /// <summary>The database could not be opened: there is nothing to follow.</summary>
    public void Fail(StoreFailure failure)
    {
        StoreFailure = failure;
        FailedToStart = true;
        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Reads quota now and reloads the totals: the flyout's refresh.</summary>
    public async Task RefreshAsync()
    {
        if (services is null || Refreshing)
            return;
        Refreshing = true;
        Changed?.Invoke(this, EventArgs.Empty);
        try
        {
            await services.Quota.RefreshAllAsync();
            await ReloadUsageAsync();
            await LoadScaleAsync();
        }
        finally
        {
            Refreshing = false;
            Changed?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <summary>Providers whose usage is not being saved, with why, for the
    /// banner the tray and the dashboard carry while it lasts.</summary>
    public IReadOnlyList<(string Provider, string Reason)> SavingProblems =>
        [.. Quotas
            .SelectMany(state => state.Health.Reason is string reason
                ? [(state.Provider, reason)]
                : Array.Empty<(string, string)>())];

    private async Task PumpAsync()
    {
        try
        {
            var token = lifetime?.Token ?? CancellationToken.None;
            while (!token.IsCancellationRequested)
            {
                var change = await feed!.Reader.ReadAsync(token);
                switch (change)
                {
                    case StatusChange.Usage:
                        FireAndForget(ReloadUsageAsync);
                        break;
                    case StatusChange.Quota pushed:
                        ReplaceQuota(pushed.State);
                        break;
                    case StatusChange.Storage failure:
                        StoreFailure = failure.Failure;
                        Changed?.Invoke(this, EventArgs.Empty);
                        break;
                }
            }
        }
        catch (OperationCanceledException)
        {
        }
    }

    /// <summary>Coalesces bursts of usage changes into one reload, so a
    /// whole sync arriving at once reads once. A request made during a
    /// read waits for it rather than racing it.</summary>
    private Task? usageReload;

    private Task ReloadUsageAsync()
    {
        if (usageReload is { IsCompleted: false })
            return usageReload;
        usageReload = ReloadUsageOnceAsync();
        return usageReload;
    }

    private async Task ReloadUsageOnceAsync()
    {
        try
        {
            await Task.Yield();
            var current = services;
            if (current is null)
                return;
            Today = current.Status.Today();
            Live = current.Status.Live();
            Changed?.Invoke(this, EventArgs.Empty);
        }
        catch (Exception ex) when (ex is StoreException or Microsoft.Data.Sqlite.SqliteException
                                   or ObjectDisposedException)
        {
            // The tray never blanks over a busy store; the next change reloads.
        }
    }

    private async Task LoadScaleAsync()
    {
        try
        {
            if (services is not null)
                HeatScale = services.Status.Scale();
        }
        catch (Exception ex) when (ex is StoreException or Microsoft.Data.Sqlite.SqliteException
                                   or ObjectDisposedException)
        {
            HeatScale = HeatScale.Starting;
        }
        Changed?.Invoke(this, EventArgs.Empty);
        await Task.CompletedTask;
    }

    private void ReplaceQuota(ProviderQuotaState state)
    {
        var fresh = Quotas.Where(existing => existing.Provider != state.Provider).ToList();
        fresh.Add(state);
        Quotas = Order(fresh);
        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Quota states in the providers' own order, so the tray never
    /// reshuffles for a clock tick.</summary>
    private static IReadOnlyList<ProviderQuotaState> Order(IEnumerable<ProviderQuotaState> states) =>
        [.. states.OrderBy(state => Array.IndexOf(ProviderKeys.All, state.Provider))];

    /// <summary>Today starts over at midnight, used or not.</summary>
    private async Task MidnightAsync()
    {
        var token = lifetime!.Token;
        try
        {
            while (!token.IsCancellationRequested)
            {
                long wait;
                if (Today is { } today)
                {
                    var now = clock.GetUtcNow().ToUnixTimeSeconds();
                    wait = Math.Max(1, today.EndsAtSeconds - now);
                }
                else
                {
                    wait = 60;
                }
                await Task.Delay(TimeSpan.FromSeconds(wait), clock, token);
                await ReloadUsageAsync();
                await LoadScaleAsync();
            }
        }
        catch (OperationCanceledException)
        {
        }
    }

    private void FireAndForget(Func<Task> work) =>
        _ = Task.Run(async () =>
        {
            try { await work(); }
            catch (OperationCanceledException) { }
        });

    public void Dispose()
    {
        lifetime?.Cancel();
        feed?.Dispose();
        gate.Dispose();
        lifetime?.Dispose();
    }

    private sealed record StatusServices(StatusService Status, QuotaActor Quota);
}
