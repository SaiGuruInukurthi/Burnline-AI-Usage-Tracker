//
//  LiveIngestionTests.cs
//  Burnline (Windows port)
//
//  Copyright (C) 2026 Challapalli Harshavardhan Reddy
//  Licensed under the GNU Affero General Public License v3. See LICENSE and NOTICE.
//

using BurnlineCore.Quota;
using BurnlineCore.Time;
using BurnlineProviders.Adapter;
using BurnlineProviders.Quota;
using BurnlineServices.Ingestion;
using BurnlineServices.Notifications;
using BurnlineServices.Settings;
using BurnlineServices.Status;
using BurnlineServicesTests.Ingestion;
using Microsoft.Extensions.Time.Testing;
using Xunit;

namespace BurnlineServicesTests.Ingestion;

public sealed class LiveIngestionTests : IDisposable
{
    private readonly TestDirectory scratch = new();
    private readonly FakeTimeProvider clock = new(new DateTimeOffset(2026, 11, 22, 12, 0, 0, TimeSpan.Zero));

    private long Now => 1_795_348_800;

    /// <summary>A minimal resources directory: the two manifests the
    /// composition reads, with no prices, so the store stays hermetic.</summary>
    private string WriteResources()
    {
        var resources = Path.Combine(scratch.Root, "resources");
        Directory.CreateDirectory(Path.Combine(resources, "pricing"));
        File.WriteAllText(Path.Combine(resources, "pricing", "model_aliases.json"),
            """{"schemaVersion":1,"providers":{"codex":{"models":[],"nonModels":[]}}}""");
        File.WriteAllText(Path.Combine(resources, "pricing", "pricing.json"),
            """{"schemaVersion":1,"generatedAt":"2026-11-01T00:00:00Z","versions":[]}""");
        return resources;
    }

    private string WriteHistory()
    {
        var home = Path.Combine(scratch.Root, "home");
        Directory.CreateDirectory(home);
        FakeHistoryAdapter.WriteFile(Path.Combine(home, "rollout.jsonl"), 1, Now - 100);
        return home;
    }

    private LiveIngestion Compose(IReadOnlyList<IQuotaReader> readers,
                                  out RecordingPoster poster,
                                  IReadOnlyList<string>? tracked = null)
    {
        poster = new RecordingPoster();
        var settings = new AppSettings { Tracked = tracked ?? ["codex"] };
        return new LiveIngestion(
            WriteResources(), poster, settings, clock,
            new BurnlineStore.Database.StoreLocation(Path.Combine(scratch.Root, "store")),
            readers, [new FakeHistoryAdapter(WriteHistory())], new FakeWatcherFactory());
    }

    [Fact(DisplayName = "One reconciled import reaches every surface the dashboard reads")]
    public async Task one_reconciled_import_reaches_every_surface_the_dashboard_reads()
    {
        using var live = Compose([new ScriptedReader()], out var poster);

        using var subscription = live.Changes.Subscribe();
        await live.Reconciler.ReconcileAsync();

        var summary = live.Aggregation.Summary(RangePreset.Today);
        Assert.Equal(1u, (uint)summary.Totals.Events);
        Assert.Equal(1_000u, (uint)summary.Totals.Tokens.Input);
        Assert.Equal(200u, (uint)summary.Totals.Tokens.Output);
        // No prices are bundled in the scratch resources, so the honest
        // cost is unknown, never zero.
        Assert.Equal(1u, (uint)summary.Totals.UnpricedEvents);

        Assert.True(subscription.Reader.TryRead(out var change));
        var usage = Assert.IsType<StatusChange.Usage>(change);
        Assert.Equal("codex", usage.Provider);
    }

    [Fact(DisplayName = "A quota read flows to the state the tray shows and to the change feed")]
    public async Task a_quota_read_flows_to_the_state_the_tray_shows()
    {
        using var live = Compose([new ScriptedReader()], out _);

        using var subscription = live.Changes.Subscribe();
        await live.Quota.RefreshAllAsync();

        var state = live.Quota.StateOf("codex");
        var window = Assert.Single(state.Windows);
        Assert.True(window.PercentageUsed == 40, $"weekly window reads 40 percent, not {window.PercentageUsed}");

        var sawQuota = false;
        while (subscription.Reader.TryRead(out var change))
            if (change is StatusChange.Quota)
                sawQuota = true;
        Assert.True(sawQuota);
    }

    [Fact(DisplayName = "Tracking a provider imports it, and tracking it again imports nothing new")]
    public async Task tracking_a_provider_imports_it_and_tracking_again_imports_nothing()
    {
        using var live = Compose([new ScriptedReader()], out _, tracked: []);

        await live.TrackAsync("codex");
        Assert.Equal(1, live.Reconciler.Latest()["codex"].EventsWritten);

        using var subscription = live.Changes.Subscribe();
        await live.TrackAsync("codex");
        Assert.False(subscription.Reader.TryRead(out _));
    }

    [Fact(DisplayName = "Withholding the Claude login reports it honestly rather than pretending to look")]
    public void withholding_the_claude_login_reports_it_honestly()
    {
        var failure = Assert.Throws<QuotaReadException>(
            () => new LiveIngestion.UnreadClaudeCredentials().Login(Now));

        Assert.Equal(QuotaReadErrorKind.NotSignedIn, failure.Error.Kind);
        Assert.Equal("Reading Claude Code's login is off; allow it in Settings.", failure.Error.Reason);
    }

#if DEBUG
    // The variable is honoured only in a debug build, so the test exists
    // only there too; a release build compiles the guard out.
    [Fact(DisplayName = "A debug build follows the scratch store variable, a release one would not")]
    public void a_debug_build_follows_the_scratch_store_variable()
    {
        var previous = Environment.GetEnvironmentVariable("BURNLINE_STORE_DIR");
        try
        {
            Environment.SetEnvironmentVariable("BURNLINE_STORE_DIR",
                Path.Combine(scratch.Root, "scratch-store"));
            var location = LiveIngestion.Location();
            Assert.Equal(Path.Combine(scratch.Root, "scratch-store", "burnline.sqlite"),
                location.DatabaseFile);
        }
        finally
        {
            Environment.SetEnvironmentVariable("BURNLINE_STORE_DIR", previous);
        }
    }
#endif

    /// <summary>Answers one weekly window at 40 percent, whatever is
    /// asked of it.</summary>
    private sealed class ScriptedReader : IQuotaReader
    {
        public string Provider => "codex";

        public Task<QuotaReading> ReadAsync() => Task.FromResult(new QuotaReading(
            "codex", 1_795_348_800, "scripted", QuotaScope.Account, "Pro",
            [new QuotaWindowReading("weekly", "Weekly", 40.0, 1_795_352_400, 604_800)],
            BankedResets: null));
    }

    /// <summary>Records what the composition would show, so a test can
    /// assert that notifications reached the platform seam.</summary>
    private sealed class RecordingPoster : INotificationPoster
    {
        public List<string> Posted { get; } = [];

        public NotificationPermission Permission() => NotificationPermission.Allowed;

        public Task<bool> RequestPermissionAsync() => Task.FromResult(true);

        public Task PostAsync(string title, string body, string identifier)
        {
            Posted.Add(title);
            return Task.CompletedTask;
        }
    }

    public void Dispose() => scratch.Dispose();
}
