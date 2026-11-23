//
//  StatusModelTests.cs
//  Burnline (Windows port)
//
//  Copyright (C) 2026 Challapalli Harshavardhan Reddy
//  Licensed under the GNU Affero General Public License v3. See LICENSE and NOTICE.
//

using BurnlineCore.Models;
using BurnlineCore.Providers;
using BurnlineCore.Quota;
using BurnlineCore.Time;
using BurnlineCore.Usage;
using BurnlineServices.Aggregation;
using BurnlineServices.Quota;
using BurnlineServices.Status;
using BurnlineStore.Database;
using BurnlineStore.Ingestion;
using BurnlineProviders.Quota;
using BurnlineUI;
using Microsoft.Extensions.Time.Testing;
using Xunit;

namespace BurnlineUITests;

/// <summary>
/// The tray's state over a real store: it exists empty before the services
/// start, fills on connect, follows pushed changes instead of polling, and
/// keeps last figures when a read fails.
/// </summary>
public sealed class StatusModelTests : IDisposable
{
    private static readonly DateTimeOffset Now = new(2026, 11, 22, 12, 0, 0, TimeSpan.Zero);

    private const long NowSeconds = 1_795_348_800;

    private readonly TestDirectory scratch = new();
    private readonly FakeTimeProvider clock = new(Now);
    private readonly ChangeFeed changes = new();
    private readonly LocalCalendar calendar = new(TimeZoneInfo.Utc);

    private (BurnlineDatabase Database, StatusService Status) store = default!;

    private BurnlineDatabase OpenStore()
    {
        var database = BurnlineDatabase.Open(Path.Combine(scratch.Root, "burnline.sqlite"), clock);
        store = (database, new StatusService(
            new AggregationService(database, calendar, clock), calendar, clock));
        return database;
    }

    private static ProjectCandidate Project(string name) =>
        new(ProjectIdentity.GitRemote($"github.com/someone/{name}"), name, $@"C:\work\{name}", true);

    private static IncomingUsage Record(long at, long input, long output, string id) =>
        new(id, "s1", Project("Burnline"), "alpha", at,
            new TokenCounts(input, 0, 0, 0, output), null, "codex_jsonl",
            "rollout.jsonl", "1", at);

    [Fact(DisplayName = "A connected tray carries today's figures and follows the pushed quota")]
    public async Task connected_tray_follows_the_pushed_quota()
    {
        using var database = OpenStore();
        database.Ingestion.Ingest([Record(NowSeconds - 100, 1_000, 200, "e1")], [], ProviderKeys.Codex);
        var quota = new QuotaActor(database, [new ScriptedReader()], ["codex"], clock,
            onStateChange: state =>
            {
                changes.Send(new StatusChange.Quota(state));
                return Task.CompletedTask;
            });
        var model = new StatusModel(clock);

        // Before connect there is nothing: the tray exists from launch.
        Assert.Null(model.Today);
        Assert.Empty(model.Quotas);

        model.Connect(store.Status, quota, changes, calendar);
        await model.RefreshAsync();

        Assert.NotNull(model.Today);
        Assert.Equal(1_200L, model.Today.Tokens);
        // Nothing was priced: the cost reads zero and the coverage, which
        // is only about priced events, is honestly zero over one event.
        Assert.Equal(0L, model.Today.Cost.Value);
        Assert.Equal(0.0, model.Today.CostCoverage);
        Assert.NotNull(model.Live);
        Assert.Equal("codex", model.Live.Provider);

        // The read reached the tray through the feed, ordered last.
        Assert.Single(model.Quotas);
        Assert.True(model.Quotas[0].Windows[0].PercentageUsed == 40,
            $"the weekly window reads 40 percent, not {model.Quotas[0].Windows[0].PercentageUsed}");

        // A later pushed state replaces the stored one, keyed by provider.
        // The pump reads the channel on its own task, so the replace is
        // awaited, not assumed.
        changes.Send(new StatusChange.Quota(State(80)));
        await BecomesTrue(
            () => model.Quotas.Count == 1 && model.Quotas[0].Windows[0].PercentageUsed == 80,
            "the newer state replaced the stored one");
    }

    private static async Task BecomesTrue(Func<bool> condition, string because)
    {
        for (var attempt = 0; attempt < 500 && !condition(); attempt++)
            await Task.Delay(10);
        Assert.True(condition(), because);
    }

    private static ProviderQuotaState State(double percent) => new(
        "codex", null,
        [new QuotaSnapshot("codex", "weekly", "Weekly", QuotaScope.Account, NowSeconds,
            null, null, null, null, percent, NowSeconds - 3_600, NowSeconds + 3_600,
            QuotaStatus.Healthy, "scripted")],
        [], QuotaHealth.Ok, NowSeconds, new Dictionary<string, BurnRateOutcome>());

    [Fact(DisplayName = "A tray whose database never opened says so rather than waiting")]
    public void failed_start_is_said()
    {
        var model = new StatusModel(clock);

        var changed = 0;
        model.Changed += (_, _) => changed++;
        model.Fail(new StoreFailure.DiskFull());

        Assert.True(model.FailedToStart);
        Assert.NotNull(model.StoreFailure);
        Assert.True(changed > 0);
    }

    [Fact(DisplayName = "Requesting the dashboard bumps the count the label watches")]
    public void requesting_the_dashboard_bumps_the_count()
    {
        var model = new StatusModel(clock);

        model.RequestDashboard();
        model.RequestDashboard();

        Assert.Equal(2L, model.DashboardRequests);
    }

    private sealed class ScriptedReader : IQuotaReader
    {
        public string Provider => "codex";

        public Task<QuotaReading> ReadAsync() => Task.FromResult(new QuotaReading(
            "codex", NowSeconds, "scripted", QuotaScope.Account, "Pro",
            [new QuotaWindowReading("weekly", "Weekly", 40.0, NowSeconds + 3_600, 604_800)],
            BankedResets: null));
    }

    public void Dispose() => scratch.Dispose();
}
