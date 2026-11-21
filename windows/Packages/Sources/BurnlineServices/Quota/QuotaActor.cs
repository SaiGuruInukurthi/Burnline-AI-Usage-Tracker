//
//  QuotaActor.cs
//  Burnline (Windows port)
//
//  Copyright (C) 2026 Challapalli Harshavardhan Reddy
//  Licensed under the GNU Affero General Public License v3. See LICENSE and NOTICE.
//

using BurnlineCore.Providers;
using BurnlineCore.Quota;
using BurnlineProviders.Quota;
using BurnlineStore;
using BurnlineStore.Database;

namespace BurnlineServices.Quota;

/// <summary>What one successful read changed, for notifications.</summary>
public sealed record QuotaUpdate(
    IReadOnlyDictionary<string, QuotaSnapshot> Previous,
    ProviderQuotaState State,
    IReadOnlyList<QuotaEvent> Events);

/// <summary>
/// Live quota state for every provider: read on a conservative schedule,
/// recorded as history, and checked for resets.
///
/// A reset is reported only when a fresh read confirms it: refresh first,
/// confirm second, notify third. Notifications act on
/// <see cref="QuotaUpdate"/>. A read that fails leaves the last figures in
/// place, marked stale with their age, never zero. One provider failing
/// never touches another's state, and each quota is tracked on its own, so
/// simultaneous resets are separate events.
///
/// The Mac runs this as a Swift actor. C# locks are not reentrant, so the
/// actor's state is a monitor lock instead: reads run outside it, state
/// changes hold it, and the callbacks fire outside it, which keeps the
/// actor's one-at-a-time behaviour without its deadlocks.
/// </summary>
public sealed class QuotaActor
{
    private readonly BurnlineDatabase database;
    private readonly IReadOnlyList<IQuotaReader> readers;
    private readonly TimeProvider clock;
    private readonly IPowerSource power;
    private readonly Func<QuotaUpdate, Task> onUpdate;
    private readonly Func<ProviderQuotaState, Task> onStateChange;

    private readonly HashSet<string> tracked;

    /// <summary>The providers chosen for tracking; quota is read for no
    /// other, so an untracked tool's credentials are never touched.</summary>
    public IReadOnlySet<string> Tracked => tracked;

    private readonly object state = new();
    private readonly Dictionary<string, Record> records = new();
    private readonly HashSet<string> inFlight = new();

    /// <summary>
    /// A snapshot is recorded when anything about it changes, and at least
    /// this often while unchanged, so history shows the quiet hours too.
    /// </summary>
    public const long UnchangedRecordIntervalSeconds = 3_600;

    /// <summary>
    /// How long an early reset waits for a banked reset to show as spent:
    /// two reads while the provider is in use.
    /// </summary>
    public const long ExplanationGraceSeconds = 10 * 60;

    public const long MinimumWaitSeconds = 5;

    private sealed class Record
    {
        /// <summary>The newest snapshot of each window, as shown.</summary>
        public Dictionary<string, QuotaSnapshot> Current { get; } = new();
        /// <summary>The last snapshot of each window written to the database.</summary>
        public Dictionary<string, QuotaSnapshot> Recorded { get; } = new();
        public Dictionary<string, BankedReset> Resets { get; } = new();
        public string? Plan { get; set; }
        public QuotaHealth Health { get; set; } = QuotaHealth.Ok;
        public long? LastAttempt { get; set; }
        public long? LastSuccess { get; set; }
        public int Failures { get; set; }
        public long? LastUsage { get; set; }
        public Dictionary<string, BurnRateOutcome> BurnRates { get; set; } = new();
        /// <summary>Early resets not yet explained, by quota key.</summary>
        public Dictionary<string, PendingQuotaReset> Pending { get; } = new();
    }

    public QuotaActor(BurnlineDatabase database, IReadOnlyList<IQuotaReader> readers,
                      IEnumerable<string>? tracked = null, TimeProvider? clock = null,
                      IPowerSource? power = null,
                      Func<QuotaUpdate, Task>? onUpdate = null,
                      Func<ProviderQuotaState, Task>? onStateChange = null)
    {
        this.database = database;
        this.readers = readers;
        this.tracked = tracked is null
            ? [ProviderKeys.ClaudeCode, ProviderKeys.Codex]
            : tracked.ToHashSet();
        this.clock = clock ?? TimeProvider.System;
        this.power = power ?? new SystemPowerSource();
        this.onUpdate = onUpdate ?? (_ => Task.CompletedTask);
        this.onStateChange = onStateChange ?? (_ => Task.CompletedTask);
    }

    private IReadOnlyList<IQuotaReader> TrackedReaders =>
        readers.Where(reader => tracked.Contains(reader.Provider)).ToList();

    /// <summary>
    /// Each of the state's windows with its readings so far and the windows
    /// before it, for the Limits page. Reads the store only, so it never
    /// waits on a quota read in progress.
    /// </summary>
    public IReadOnlyDictionary<string, LimitHistory> History(ProviderQuotaState of)
    {
        var cycles = Try(() => database.Quota.Cycles(), Array.Empty<QuotaCycle>());
        var history = new Dictionary<string, LimitHistory>();
        foreach (var window in of.Windows)
        {
            long start = window.WindowStartedAtSeconds ?? window.ObservedAtSeconds;
            var observations = Try(
                () => database.Quota.History(of.Provider, window.Key, start),
                Array.Empty<QuotaSnapshot>());
            history[window.Key] = LimitHistory.Of(window, observations, cycles);
        }
        return history;
    }

    /// <summary>Starts reading the provider's quota, with a read now.</summary>
    public async Task TrackAsync(string provider)
    {
        bool added;
        lock (state) added = tracked.Add(provider);
        if (added) await RefreshAsync(provider);
    }

    /// <summary>
    /// Reads the provider now, unless a read of it is already under way or
    /// it is not tracked.
    /// </summary>
    public async Task<ProviderQuotaState> RefreshAsync(string provider)
    {
        IQuotaReader? reader;
        lock (state)
        {
            if (!tracked.Contains(provider)) return StateOf(provider);
            reader = readers.FirstOrDefault(candidate => candidate.Provider == provider);
            if (reader is null || !inFlight.Add(provider)) return StateOf(provider);
            LoadRecord(provider).LastAttempt = NowSeconds();
        }
        try
        {
            try
            {
                var reading = await reader.ReadAsync();
                QuotaUpdate? update = null;
                lock (state)
                {
                    var record = LoadRecord(provider);
                    if (record.LastSuccess is long last && reading.ObservedAtSeconds < last)
                    {
                        Fail(provider, QuotaReadError.Unreachable(
                            "the available quota reading is older than the last observation"));
                    }
                    else
                    {
                        update = Apply(reading);
                    }
                }
                if (update is not null) await onUpdate(update);
            }
            catch (QuotaReadException failure)
            {
                lock (state) Fail(provider, failure.Error);
            }
            return await AnnounceAsync(provider);
        }
        finally
        {
            lock (state) inFlight.Remove(provider);
        }
    }

    /// <summary>
    /// Reads every provider now, as after waking from sleep, when stale
    /// figures must be refreshed before any reset is judged.
    /// </summary>
    public async Task RefreshAllAsync()
    {
        foreach (var reader in TrackedReaders) await RefreshAsync(reader.Provider);
    }

    /// <summary>Reads every provider whose next read is due.</summary>
    public async Task RefreshDueAsync()
    {
        long now = NowSeconds();
        var due = new List<string>();
        lock (state)
        {
            foreach (var reader in TrackedReaders)
                if (NextRefresh(reader.Provider) <= now) due.Add(reader.Provider);
        }
        foreach (var provider in due) await RefreshAsync(provider);
    }

    /// <summary>New usage was imported for the provider: while it is in
    /// use, its quota is read more often.</summary>
    public void NoteUsage(string provider)
    {
        lock (state) LoadRecord(provider).LastUsage = NowSeconds();
    }

    /// <summary>Reads on schedule until the calling task is cancelled.</summary>
    public async Task RunAsync(CancellationToken cancellation)
    {
        while (!cancellation.IsCancellationRequested)
        {
            await RefreshDueAsync();
            long wait;
            lock (state)
            {
                long now = NowSeconds();
                var next = TrackedReaders.Select(reader => NextRefresh(reader.Provider)).ToList();
                long soonest = next.Count > 0 ? next.Min() : now + QuotaSchedule.IdleIntervalSeconds;
                wait = Math.Clamp(soonest - now, MinimumWaitSeconds, QuotaSchedule.IdleIntervalSeconds);
            }
            try
            {
                await Task.Delay(TimeSpan.FromSeconds(wait), cancellation);
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }
    }

    internal long NextRefresh(string provider)
    {
        var record = LoadRecord(provider);
        long now = NowSeconds();
        bool nearLimit = record.Current.Values
            .Any(snapshot => (snapshot.PercentageUsed ?? 0) >= QuotaThresholds.Critical);
        // A reset is still pending until its grace has passed, so a read
        // just after it keeps the confirmation deadline.
        long? nextReset = record.Current.Values
            .Select(snapshot => snapshot.ResetAtSeconds)
            .Where(reset => reset is not null)
            .Select(reset => reset!.Value)
            .Where(reset => reset + QuotaSchedule.ResetGraceSeconds > (record.LastAttempt ?? now))
            .Cast<long?>()
            .Min();
        return QuotaSchedule.Next(
            new QuotaSchedule.Inputs(record.LastAttempt, record.Failures, record.LastUsage, nearLimit,
                                      power.OnBattery, nextReset),
            now);
    }

    public ProviderQuotaState StateOf(string provider)
    {
        var record = LoadRecord(provider);
        long now = NowSeconds();
        return new ProviderQuotaState(
            provider, record.Plan,
            record.Current.Values.OrderBy(snapshot => snapshot.Key).ToList(),
            record.Resets.Values
                .OrderBy(reset => (reset.ExpiresAtSeconds ?? long.MaxValue, reset.SourceResetId))
                .ToList(),
            record.Health, record.LastSuccess,
            record.BurnRates.ToDictionary(pair => pair.Key, pair =>
            {
                // A rate goes stale with the figure it came from.
                if (pair.Value.Rate is { } rate
                    && now - rate.ObservedAtSeconds <= ProviderQuotaState.StaleAfterSeconds)
                    return BurnRateOutcome.Success(rate);
                return BurnRateOutcome.Failure(BurnRateGap.Stale);
            }));
    }

    public IReadOnlyList<ProviderQuotaState> States() =>
        TrackedReaders.Select(reader => StateOf(reader.Provider)).ToList();

    private async Task<ProviderQuotaState> AnnounceAsync(string provider)
    {
        ProviderQuotaState latest;
        lock (state) latest = StateOf(provider);
        await onStateChange(latest);
        return latest;
    }

    // The whole method runs under the state lock: it reads the record it
    // continues from and writes the one it becomes, as one step.
    private QuotaUpdate Apply(QuotaReading reading)
    {
        var record = LoadRecord(reading.Provider);
        var previous = new Dictionary<string, QuotaSnapshot>(record.Current);
        var current = new Dictionary<string, QuotaSnapshot>();
        var events = new List<QuotaEvent>();
        foreach (var window in reading.Windows)
        {
            record.Current.TryGetValue(window.Key, out var prior);
            var (snapshot, quotaEvent) = ResetDetector.Snapshot(window, reading, prior);
            current[window.Key] = snapshot;
            if (quotaEvent is not null) events.Add(quotaEvent);
            record.Recorded.TryGetValue(window.Key, out var recorded);
            if (WorthRecording(snapshot, recorded))
            {
                // History is a convenience; a failed write must not lose the live figure.
                if (TryVoid(() => database.Quota.Append(snapshot))) record.Recorded[window.Key] = snapshot;
            }
        }
        record.Current.Clear();
        foreach (var (key, snapshot) in current) record.Current[key] = snapshot;
        record.BurnRates = current.ToDictionary(pair => pair.Key, pair => BurnRateOf(pair.Value));

        var changes = BankedResetLedger.Reconcile(
            record.Resets.Values.ToList(), reading.BankedResets, reading.ObservedAtSeconds);
        // A held reset spent, or gone without expiring, in this same read.
        bool spent = changes.Any(reset =>
            (reset.Status is BankedResetStatus.Consumed or BankedResetStatus.Unknown)
            && record.Resets.TryGetValue(reset.SourceResetId, out var was) && was.Status == BankedResetStatus.Held);
        foreach (var reset in changes)
        {
            if (TryVoid(() => database.Quota.Save(reset))) record.Resets[reset.SourceResetId] = reset;
            events.Add(new QuotaEvent.BankedResetChanged(reset));
        }

        // The detector cannot tell a banked reset from the provider's own;
        // the banked resets can, when this source sees them. One spent now
        // explains every early reset waiting; without one, a reset waits
        // out the grace before it is called the provider's.
        var before = new Dictionary<string, QuotaSnapshot>(previous);
        void Explain(PendingQuotaReset waiting, ResetCause cause)
        {
            events.Add(new QuotaEvent.WindowReset(waiting.Provider, waiting.Key, waiting.CycleToken, cause));
            if (waiting.Before is null) before.Remove(waiting.Key);
            else before[waiting.Key] = waiting.Before;
            record.Pending.Remove(waiting.Key);
            TryVoid(() => database.Quota.RemovePending(reading.Provider, waiting.Key));
        }
        bool sees = reading.BankedResets is not null;
        var fresh = new List<PendingQuotaReset>();
        foreach (var quotaEvent in events)
        {
            if (quotaEvent is QuotaEvent.WindowReset reset && reset.Cause == ResetCause.Early)
            {
                previous.TryGetValue(reset.Key, out var beforeSnapshot);
                fresh.Add(new PendingQuotaReset(reset.Provider, reset.Key, reset.CycleToken,
                                                beforeSnapshot, reading.ObservedAtSeconds));
            }
        }
        if (sees) events.RemoveAll(quotaEvent =>
            quotaEvent is QuotaEvent.WindowReset reset && reset.Cause == ResetCause.Early);

        // An explanation belongs to the cycle that dropped. A later reset
        // must keep its own before figure and notification state.
        foreach (var waiting in record.Pending.Values.OrderBy(pending => pending.Key).ToList())
        {
            if (current.TryGetValue(waiting.Key, out var window) && window.CycleToken != waiting.CycleToken)
            {
                record.Pending.Remove(waiting.Key);
                TryVoid(() => database.Quota.RemovePending(reading.Provider, waiting.Key));
                continue;
            }
            if (sees && spent) Explain(waiting, ResetCause.BankedReset);
            else if (reading.ObservedAtSeconds - waiting.SeenAtSeconds >= ExplanationGraceSeconds
                     || fresh.Any(candidate => candidate.Key == waiting.Key))
                Explain(waiting, sees ? ResetCause.Provider : ResetCause.Early);
        }
        if (sees)
        {
            foreach (var waiting in fresh)
            {
                if (spent) Explain(waiting, ResetCause.BankedReset);
                else
                {
                    record.Pending[waiting.Key] = waiting;
                    TryVoid(() => database.Quota.SavePending(waiting));
                }
            }
        }

        record.Plan = reading.Plan ?? record.Plan;
        record.Health = QuotaHealth.Ok;
        record.LastSuccess = reading.ObservedAtSeconds;
        record.Failures = 0;
        return new QuotaUpdate(before, StateOf(reading.Provider), events);
    }

    /// <summary>The window's rate from its recorded history and its newest figure.</summary>
    private BurnRateOutcome BurnRateOf(QuotaSnapshot snapshot)
    {
        long since = snapshot.ObservedAtSeconds - BurnRateEstimator.LookbackSeconds;
        var points = new List<QuotaSnapshot>(Try(
            () => database.Quota.History(snapshot.Provider, snapshot.Key, since),
            Array.Empty<QuotaSnapshot>()));
        if (points.Count == 0 || points[^1].ObservedAtSeconds != snapshot.ObservedAtSeconds)
            points.Add(snapshot);
        return BurnRateEstimator.Estimate(points, NowSeconds());
    }

    private void Fail(string provider, QuotaReadError error)
    {
        var record = LoadRecord(provider);
        record.Failures += 1;
        if (error.Kind is QuotaReadErrorKind.NotInstalled or QuotaReadErrorKind.Unsupported)
        {
            record.Health = QuotaHealth.Unavailable(error.Reason);
        }
        else
        {
            long since = record.Health.Kind == QuotaHealthKind.Degraded && record.Health.SinceSeconds is long kept
                ? kept
                : NowSeconds();
            record.Health = QuotaHealth.Degraded(error.Reason, since);
        }
    }

    internal static bool WorthRecording(QuotaSnapshot snapshot, QuotaSnapshot? previous)
    {
        if (previous is null) return true;
        return snapshot.PercentageUsed != previous.PercentageUsed
            || snapshot.ResetAtSeconds != previous.ResetAtSeconds
            || snapshot.WindowStartedAtSeconds != previous.WindowStartedAtSeconds
            || snapshot.Status != previous.Status
            || snapshot.Name != previous.Name
            || snapshot.ObservedAtSeconds - previous.ObservedAtSeconds >= UnchangedRecordIntervalSeconds;
    }

    /// <summary>
    /// Picks up where the last run left off: the last recorded figure of
    /// each window, shown as stale until a read confirms it, and the banked
    /// resets known so far.
    /// </summary>
    private Record LoadRecord(string provider)
    {
        if (records.TryGetValue(provider, out var record)) return record;
        record = new Record();
        var latest = Try(() => database.Quota.Latest(provider), Array.Empty<QuotaSnapshot>());
        foreach (var snapshot in latest)
        {
            record.Current[snapshot.Key] = snapshot;
            record.Recorded[snapshot.Key] = snapshot;
        }
        foreach (var reset in Try(() => database.Quota.BankedResets(provider), Array.Empty<BankedReset>()))
            record.Resets[reset.SourceResetId] = reset;
        foreach (var pending in Try(() => database.Quota.PendingResets(provider), Array.Empty<PendingQuotaReset>()))
            record.Pending[pending.Key] = pending;
        // Figures from an earlier run are as old as they are.
        record.LastSuccess = latest.Count > 0 ? latest.Max(snapshot => snapshot.ObservedAtSeconds) : null;
        records[provider] = record;
        return record;
    }

    private long NowSeconds() => clock.GetUtcNow().ToUnixTimeSeconds();

    /// <summary>
    /// The store's own history is a convenience here, so a failed write
    /// falls back rather than taking the read down with it. The Mac's try?
    /// behaves the same way.
    /// </summary>
    private static T Try<T>(Func<T> work, T fallback)
    {
        try
        {
            return work();
        }
        catch
        {
            return fallback;
        }
    }

    private static bool TryVoid(Action work)
    {
        try
        {
            work();
            return true;
        }
        catch
        {
            return false;
        }
    }
}
