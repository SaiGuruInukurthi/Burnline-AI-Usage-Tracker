//
//  ReconcilerTests.cs
//  Burnline (Windows port)
//
//  Copyright (C) 2026 Challapalli Harshavardhan Reddy
//  Licensed under the GNU Affero General Public License v3. See LICENSE and NOTICE.
//

using BurnlineCore.Models;
using BurnlineCore.Usage;
using BurnlineServices.Ingestion;
using Microsoft.Extensions.Time.Testing;
using Xunit;

namespace BurnlineServicesTests.Ingestion;

public sealed class ReconcilerTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 21, 12, 0, 0, TimeSpan.Zero);

    private static Reconciler Reconciler(FakeIngestion ingestion, IFileWatcherFactory watchers,
                                         FakeTimeProvider clock, string[]? tracked = null,
                                         List<string>? newUsage = null, List<string?>? storage = null)
    {
        return new Reconciler(ingestion,
            [new ProbeAdapter("codex", @"C:\codex"), new ProbeAdapter("claude_code", @"C:\claude")],
            watchers, clock, tracked,
            provider => { newUsage?.Add(provider); return Task.CompletedTask; },
            failure => { storage?.Add(failure); return Task.CompletedTask; });
    }

    [Fact(DisplayName = "A sync that wrote new events says so, and one that did not stays quiet")]
    public async Task ASyncThatWroteNewEventsSaysSo()
    {
        var ingestion = new FakeIngestion { Result = _ => new ImportResult("codex", ProviderDetection.Installed(@"C:\codex")) { EventsWritten = 5 } };
        var newUsage = new List<string>();
        var reconciler = Reconciler(ingestion, new FakeWatcherFactory(), new FakeTimeProvider(Now),
                                    tracked: ["codex"], newUsage: newUsage);

        await reconciler.ReconcileAsync();

        Assert.Equal(["codex"], newUsage);

        ingestion.Result = _ => new ImportResult("codex", ProviderDetection.Installed(@"C:\codex"));
        await reconciler.ReconcileAsync();
        Assert.Single(newUsage);
    }

    [Fact(DisplayName = "Only the providers chosen for tracking are ever opened")]
    public async Task OnlyTheProvidersChosenForTrackingAreEverOpened()
    {
        var ingestion = new FakeIngestion();
        var reconciler = Reconciler(ingestion, new FakeWatcherFactory(), new FakeTimeProvider(Now),
                                    tracked: ["codex"]);

        await reconciler.ReconcileAsync();

        Assert.Equal(1, ingestion.Syncs["codex"]);
        Assert.False(ingestion.Syncs.ContainsKey("claude_code"));
    }

    [Fact(DisplayName = "Tracking a provider starts with an import of its history now")]
    public async Task TrackingAProviderStartsWithAnImportNow()
    {
        var ingestion = new FakeIngestion();
        var reconciler = Reconciler(ingestion, new FakeWatcherFactory(), new FakeTimeProvider(Now),
                                    tracked: ["codex"]);

        await reconciler.TrackAsync("claude_code");
        Assert.Equal(1, ingestion.Syncs["claude_code"]);

        // Tracking it again does nothing: it is already tracked.
        await reconciler.TrackAsync("claude_code");
        Assert.Equal(1, ingestion.Syncs["claude_code"]);
    }

    [Fact(DisplayName = "A store failure degrades one provider, is reported once, and recovers")]
    public async Task AStoreFailureDegradesOneProviderIsReportedOnceAndRecovers()
    {
        var clock = new FakeTimeProvider(Now);
        var ingestion = new FakeIngestion { FailingProvider = "codex" };
        var storage = new List<string?>();
        var reconciler = Reconciler(ingestion, new FakeWatcherFactory(), clock, tracked: ["codex"], storage: storage);

        await reconciler.ReconcileAsync();

        Assert.Equal("the disk is full", reconciler.StorageFailure);
        var health = reconciler.Health();
        Assert.Equal(ProviderHealthKind.Degraded, health["codex"].Kind);
        Assert.Equal($"New usage is not being saved: the disk is full.", health["codex"].Reason);
        Assert.Equal(Now.ToUnixTimeSeconds(), health["codex"].SinceSeconds);
        Assert.Equal(["the disk is full"], storage);

        // The other provider is untouched by the failure.
        ingestion.FailingProvider = null;
        clock.Advance(TimeSpan.FromMinutes(1));
        await reconciler.ReconcileAsync();

        Assert.Null(reconciler.StorageFailure);
        var recovered = reconciler.Health()["codex"];
        Assert.Equal(ProviderHealthKind.Healthy, recovered.Kind);
        Assert.Equal(clock.GetUtcNow().ToUnixTimeSeconds(), recovered.LastImportSeconds);
        Assert.Equal(["the disk is full", null], storage);
    }

    [Fact(DisplayName = "One provider failing never changes another's health")]
    public async Task OneProviderFailingNeverChangesAnothersHealth()
    {
        var ingestion = new FakeIngestion { FailingProvider = "claude_code" };
        var reconciler = Reconciler(ingestion, new FakeWatcherFactory(), new FakeTimeProvider(Now));

        await reconciler.ReconcileAsync();

        var health = reconciler.Health();
        Assert.Equal(ProviderHealthKind.Degraded, health["claude_code"].Kind);
        Assert.Equal(ProviderHealthKind.Healthy, health["codex"].Kind);
    }

    [Fact(DisplayName = "A provider not yet synced is absent from the health list")]
    public async Task AProviderNotYetSyncedIsAbsentFromTheHealthList()
    {
        var reconciler = Reconciler(new FakeIngestion(), new FakeWatcherFactory(), new FakeTimeProvider(Now),
                                    tracked: ["codex"]);

        Assert.Empty(reconciler.Health());
        await reconciler.ReconcileAsync();
        Assert.Single(reconciler.Health());
    }

    [Fact(DisplayName = "A provider that is not installed shows as a state, not an error")]
    public async Task AProviderThatIsNotInstalledShowsAsAStateNotAnError()
    {
        var ingestion = new FakeIngestion();
        var adapters = new[]
        {
            new ProbeAdapter("codex", @"C:\codex", ProviderDetection.NotInstalled()),
            new ProbeAdapter("claude_code", @"C:\claude"),
        };
        var reconciler = new Reconciler(ingestion, adapters, new FakeWatcherFactory(), new FakeTimeProvider(Now));

        await reconciler.ReconcileAsync();

        var health = reconciler.Health();
        Assert.Equal(ProviderHealthKind.NotInstalled, health["codex"].Kind);
        Assert.Equal(ProviderHealthKind.Healthy, health["claude_code"].Kind);
    }

    [Fact(DisplayName = "A watcher signal reconciles its own provider, and a null watcher is no error")]
    public async Task AWatcherSignalReconcilesItsOwnProviderAndANullWatcherIsNoError()
    {
        var ingestion = new FakeIngestion();
        var watcher = new FakeWatcher();
        var factory = new FakeWatcherFactory();
        // Claude's directory gets no watcher, as across the WSL share: the
        // sweep is its only cover, and that must not be an error.
        factory.Watchers[@"C:\codex"] = watcher;
        var clock = new FakeTimeProvider(Now);
        var reconciler = Reconciler(ingestion, factory, clock);
        using var cancellation = new CancellationTokenSource();
        // The sleeper answers the loop's own token, not the host's:
        // cancelling that token is what this test exercises.
#pragma warning disable xUnit1051
        var running = Task.Run(() => reconciler.RunAsync(cancellation.Token, TimeSpan.FromHours(1),
            (_, token) => Task.Delay(Timeout.Infinite, token)));
#pragma warning restore xUnit1051

        watcher.Signal();
        await Within.BecomesTrue(() => ingestion.Syncs.GetValueOrDefault("codex") == 1, TimeSpan.FromSeconds(10),
            "the watcher signal did not reconcile Codex");
        Assert.False(ingestion.Syncs.ContainsKey("claude_code"));

        cancellation.Cancel();
        await running;
    }

    [Fact(DisplayName = "The sweep reconciles every tracked provider")]
    public async Task TheSweepReconcilesEveryTrackedProvider()
    {
        var ingestion = new FakeIngestion();
        var reconciler = Reconciler(ingestion, new FakeWatcherFactory(), new FakeTimeProvider(Now));
        using var cancellation = new CancellationTokenSource();
        var steps = 0;
        // The sleeper answers the loop's own token, not the host's:
        // cancelling that token is what this test exercises.
#pragma warning disable xUnit1051
        var running = Task.Run(() => reconciler.RunAsync(cancellation.Token, TimeSpan.FromHours(1),
            (_, token) =>
            {
                steps++;
                if (steps > 1)
                    cancellation.Cancel();
                return steps > 1 ? Task.Delay(Timeout.Infinite, token) : Task.CompletedTask;
            }));
#pragma warning restore xUnit1051

        await Within.BecomesTrue(() => steps > 1, TimeSpan.FromSeconds(10), "the sweep never advanced");
        await running;

        Assert.Equal(1, ingestion.Syncs["codex"]);
        Assert.Equal(1, ingestion.Syncs["claude_code"]);
    }

    [Fact(DisplayName = "A repair re-reads every provider from the start")]
    public async Task ARepairReReadsEveryProviderFromTheStart()
    {
        var ingestion = new FakeIngestion();
        var reconciler = Reconciler(ingestion, new FakeWatcherFactory(), new FakeTimeProvider(Now));

        await reconciler.RescanFromStartAsync();

        Assert.Equal(1, ingestion.ForgetCalls);
        Assert.Equal(1, ingestion.Syncs["codex"]);
        Assert.Equal(1, ingestion.Syncs["claude_code"]);
    }
}
