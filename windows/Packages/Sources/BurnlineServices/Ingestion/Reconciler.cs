//
//  Reconciler.cs
//  Burnline (Windows port)
//
//  Copyright (C) 2026 Challapalli Harshavardhan Reddy
//  Licensed under the GNU Affero General Public License v3. See LICENSE and NOTICE.
//

using BurnlineCore.Models;
using BurnlineCore.Providers;
using BurnlineCore.Usage;
using BurnlineProviders.Adapter;
using BurnlineStore.Database;

namespace BurnlineServices.Ingestion;

/// <summary>
/// Keeps the database in step with every provider's files.
///
/// Three things start a sync: a file watcher reporting a change, which is how
/// a new reply appears within seconds; a slow sweep, which catches whatever
/// the watcher missed; and an explicit <see cref="ReconcileAsync"/>, which the
/// app calls at launch and after the machine wakes. All of them are the same
/// incremental sync, so a spurious trigger costs a stat per file.
///
/// Providers are synced one at a time and independently: one that fails is
/// recorded and the rest carry on. Only the providers the user chose to track
/// are read; the rest are never opened.
/// </summary>
public sealed class Reconciler
{
    /// <summary>How often to sweep with no watcher signal. The watcher covers
    /// the common case, so this only bounds how stale a missed change can
    /// be.</summary>
    public static readonly TimeSpan DefaultSweepInterval = TimeSpan.FromSeconds(300);

    private readonly IIngestion ingestion;
    private readonly IReadOnlyList<IUsageProviderAdapter> adapters;
    private readonly IFileWatcherFactory watcherFactory;
    private readonly TimeProvider clock;
    /// <summary>Told when a sync wrote new events, so quota is read more
    /// often while a provider is in use.</summary>
    private readonly Func<string, Task> onNewUsage;
    /// <summary>Told when saving starts failing, with the reason, and when it
    /// recovers, with null.</summary>
    private readonly Func<string?, Task> onStorageChange;

    /// <summary>One reconcile pass at a time, exactly the actor this
    /// mirrors. Watcher signals and sweeps queue behind the running
    /// pass.</summary>
    private readonly SemaphoreSlim pass = new(1, 1);
    /// <summary>Guards the small state below; never held across a sync.</summary>
    private readonly object state = new();

    private HashSet<string> tracked;
    private Dictionary<string, ImportResult> latest = [];
    private Dictionary<string, StoreException> failures = [];
    private Dictionary<string, long> syncedAt = [];
    private Dictionary<string, long> failingSince = [];

    public Reconciler(IIngestion ingestion, IReadOnlyList<IUsageProviderAdapter> adapters,
                      IFileWatcherFactory watcherFactory, TimeProvider clock,
                      IEnumerable<string>? tracked = null,
                      Func<string, Task>? onNewUsage = null, Func<string?, Task>? onStorageChange = null)
    {
        this.ingestion = ingestion;
        this.adapters = adapters;
        this.watcherFactory = watcherFactory;
        this.clock = clock;
        this.tracked = [.. (tracked ?? adapters.Select(adapter => adapter.Provider))];
        this.onNewUsage = onNewUsage ?? (_ => Task.CompletedTask);
        this.onStorageChange = onStorageChange ?? (_ => Task.CompletedTask);
    }

    /// <summary>The providers chosen for tracking.</summary>
    public IReadOnlyCollection<string> Tracked
    {
        get
        {
            lock (state)
                return tracked.ToArray();
        }
    }

    /// <summary>Why usage is not being saved, if it is not.</summary>
    public string? StorageFailure
    {
        get
        {
            lock (state)
                return failures.Count == 0 ? null : failures.Values.First().Message;
        }
    }

    /// <summary>Whether each provider's tool is on this machine, without
    /// reading any of its history, for choosing what to track.</summary>
    public IReadOnlyDictionary<string, ProviderDetection> Detections() =>
        adapters.ToDictionary(adapter => adapter.Provider, adapter => adapter.Detect());

    /// <summary>Starts tracking <paramref name="provider"/> and imports its
    /// history now.</summary>
    public async Task TrackAsync(string provider)
    {
        lock (state)
        {
            if (tracked.Contains(provider))
                return;
            tracked.Add(provider);
        }
        foreach (var adapter in adapters.Where(adapter => adapter.Provider == provider))
            await ReconcileAsync(adapter);
    }

    /// <summary>Each tracked provider's health as the interface shows it, from
    /// its latest sync. A provider not yet synced is absent.</summary>
    public IReadOnlyDictionary<string, ProviderHealth> Health()
    {
        var health = new Dictionary<string, ProviderHealth>();
        lock (state)
        {
            foreach (var adapter in adapters)
            {
                if (!tracked.Contains(adapter.Provider))
                    continue;
                var provider = adapter.Provider;
                if (failures.TryGetValue(provider, out var error) && failingSince.TryGetValue(provider, out var since))
                {
                    health[provider] = ProviderHealth.Degraded($"New usage is not being saved: {error.Message}.", since);
                    continue;
                }
                if (!latest.TryGetValue(provider, out var result) || !syncedAt.TryGetValue(provider, out var synced))
                    continue;
                health[provider] = result.Detection.Kind switch
                {
                    ProviderDetectionKind.Installed => ProviderHealth.Healthy(synced),
                    ProviderDetectionKind.NotInstalled => ProviderHealth.NotInstalled(),
                    _ => ProviderHealth.Unavailable(result.Detection.Reason ?? ""),
                };
            }
        }
        return health;
    }

    /// <summary>The most recent result per provider.</summary>
    public IReadOnlyDictionary<string, ImportResult> Latest()
    {
        lock (state)
            return new Dictionary<string, ImportResult>(latest);
    }

    /// <summary>Reads every provider's history again from the start, as for a
    /// repair: what the providers still keep, and Burnline lost or never
    /// read, comes back. Usage the user deleted comes back too.</summary>
    public async Task RescanFromStartAsync()
    {
        ingestion.ForgetSources();
        await ReconcileAsync();
    }

    /// <summary>Syncs every tracked provider once.</summary>
    public async Task ReconcileAsync()
    {
        foreach (var adapter in adapters)
            await ReconcileAsync(adapter);
    }

    /// <summary>
    /// Watches every installed provider and sweeps until the caller cancels.
    /// A provider installed after this starts has no watcher yet, and is
    /// picked up by the sweep.
    /// </summary>
    public async Task RunAsync(CancellationToken cancellation, TimeSpan? sweepEvery = null,
                              Func<TimeSpan, CancellationToken, Task>? sleeper = null)
    {
        var interval = sweepEvery ?? DefaultSweepInterval;
        sleeper ??= (delay, token) => Task.Delay(delay, token);
        var watchers = new List<IFileWatcher>();
        var tasks = new List<Task>();
        try
        {
            foreach (var adapter in adapters)
            {
                foreach (var directory in adapter.WatchedDirectories())
                {
                    // A null watcher means the sweep covers it, as across the
                    // WSL share, where a watcher would see nothing.
                    var watcher = watcherFactory.Create(directory);
                    if (watcher is null)
                        continue;
                    watchers.Add(watcher);
                    tasks.Add(WatchAsync(watcher, adapter, cancellation));
                }
            }
            tasks.Add(SweepAsync(interval, sleeper!, cancellation));
            await Task.WhenAll(tasks);
        }
        finally
        {
            foreach (var watcher in watchers)
                watcher.Dispose();
        }
    }

    private async Task WatchAsync(IFileWatcher watcher, IUsageProviderAdapter adapter, CancellationToken cancellation)
    {
        try
        {
            while (await watcher.Changes.WaitToReadAsync(cancellation))
                while (watcher.Changes.TryRead(out _))
                    await ReconcileAsync(adapter);
        }
        catch (OperationCanceledException)
        {
        }
    }

    private async Task SweepAsync(TimeSpan interval, Func<TimeSpan, CancellationToken, Task> sleeper,
                                  CancellationToken cancellation)
    {
        try
        {
            while (true)
            {
                await sleeper(interval, cancellation);
                await ReconcileAsync();
            }
        }
        catch (OperationCanceledException)
        {
        }
    }

    private async Task ReconcileAsync(IUsageProviderAdapter adapter)
    {
        lock (state)
        {
            if (!tracked.Contains(adapter.Provider))
                return;
        }
        await pass.WaitAsync();
        try
        {
            string? before;
            lock (state)
                before = StorageFailure;

            try
            {
                var result = ingestion.Sync(adapter);
                var now = clock.GetUtcNow().ToUnixTimeSeconds();
                lock (state)
                {
                    latest[adapter.Provider] = result;
                    syncedAt[adapter.Provider] = now;
                    failures.Remove(adapter.Provider);
                    failingSince.Remove(adapter.Provider);
                }
                if (result.EventsWritten > 0)
                    await onNewUsage(adapter.Provider);
            }
            catch (StoreException error)
            {
                lock (state)
                {
                    if (!failures.ContainsKey(adapter.Provider))
                        failingSince[adapter.Provider] = clock.GetUtcNow().ToUnixTimeSeconds();
                    failures[adapter.Provider] = error;
                }
            }

            string? after;
            lock (state)
                after = StorageFailure;
            if (after != before)
                await onStorageChange(after);
        }
        finally
        {
            pass.Release();
        }
    }
}
