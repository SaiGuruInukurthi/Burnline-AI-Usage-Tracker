//
//  PricingUpdaterTests.cs
//  Burnline (Windows port)
//
//  Copyright (C) 2026 Challapalli Harshavardhan Reddy
//  Licensed under the GNU Affero General Public License v3. See LICENSE and NOTICE.
//

using System.Text;
using BurnlineCore.Models;
using BurnlineCore.Providers;
using BurnlineServices.Pricing;
using BurnlineStore.Database;
using BurnlineStore.Ingestion;
using BurnlineStore.Manifests;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Time.Testing;
using Xunit;

namespace BurnlineServicesTests.Pricing;

public sealed class PricingUpdaterTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 21, 12, 0, 0, TimeSpan.Zero);
    private const long T1 = 1_700_000_010;

    /// <summary>The bundled manifest's only version: codex gpt-5 from the
    /// epoch: input $3, output $15, cached $0.30, write $3.75 per
    /// million.</summary>
    private const string GptEntry =
        """
        {"provider":"codex","model":"gpt-5","validFrom":"1970-01-01T00:00:00Z",
         "tier":"standard","source":"litellm","confidence":"exact",
         "perMillion":{"input":"3","output":"15","cachedInput":"0.30","cacheWrite":"3.75"}}
        """;

    /// <summary>A band above 200k prompt tokens: input $6, output $30,
    /// cached $0.60 per million.</summary>
    private const string BandEntry =
        """
        {"provider":"codex","model":"gpt-5","validFrom":"1970-01-01T00:00:00Z",
         "tier":"standard","abovePromptTokens":200000,"source":"litellm","confidence":"exact",
         "perMillion":{"input":"6","output":"30","cachedInput":"0.60","cacheWrite":"7.50"}}
        """;

    private static string Wrap(params string[] entries) =>
        $$"""{"schemaVersion":1,"generatedAt":"2026-11-20T00:00:00Z","versions":[{{string.Join(",", entries)}}]}""";

    private static byte[] Bytes(string text) => Encoding.UTF8.GetBytes(text);

    private sealed class FakeCache : PricingCacheStore
    {
        public readonly Dictionary<string, byte[]> Files = new();
        public DateTimeOffset? Written;

        public DateTimeOffset? LastWrittenUtc(string path) => Files.ContainsKey(path) ? Written : null;

        public byte[]? TryReadBytes(string path) => Files.TryGetValue(path, out var contents) ? contents : null;

        public void WriteAtomically(string path, byte[] contents, DateTimeOffset writtenAtUtc)
        {
            Files[path] = contents;
            Written = writtenAtUtc;
        }
    }

    private sealed class Fixture : IDisposable
    {
        public readonly TestDirectory Scratch = new();
        public readonly BurnlineDatabase Database;
        public readonly FakeTimeProvider Clock = new(Now);
        public readonly FakeCache Cache = new();
        public readonly string CachePath;

        public Fixture()
        {
            Database = BurnlineDatabase.Open(Path.Combine(Scratch.Root, "burnline.sqlite"), Clock);
            CachePath = Path.Combine(Scratch.Root, "pricing-cache.json");
        }

        public PricingManifest Bundled => PricingManifest.Decode(Bytes(Wrap(GptEntry)));

        public int FetchCalls;
        public string Fetched = Wrap(GptEntry);

        public PricingUpdater Updater(bool enabled = true) =>
            new(Database, Bundled, CachePath, Clock, enabled,
                fetch: _ =>
                {
                    FetchCalls++;
                    return Task.FromResult(Bytes(Fetched));
                },
                cache: Cache);

        public void IngestEvent(string id = "e1") =>
            Database.Ingestion.Ingest(
                [new IncomingUsage(id, "s1", null, "gpt-5", T1,
                    new TokenCounts(1_000_000, 100_000, 0, 0, 200_000), null,
                    "codex_jsonl", "rollout.jsonl", "1", T1)],
                [], ProviderKeys.Codex);

        public (long? Cost, long Pending) State(string id = "e1")
        {
            var cost = Database.Read(connection =>
            {
                using var select = new SqliteCommand(
                    """
                    SELECT cost_nanos FROM usage_events
                    WHERE provider_id = (SELECT id FROM providers WHERE key = 'codex')
                      AND source_event_id = $id
                    """,
                    connection);
                select.Parameters.AddWithValue("$id", id);
                using var reader = select.ExecuteReader();
                return reader.Read() && !reader.IsDBNull(0) ? (long?)reader.GetInt64(0) : null;
            });
            var pending = Convert.ToInt64(Database.Read(connection =>
            {
                using var command = new SqliteCommand("SELECT COUNT(*) FROM pending_repricing", connection);
                return command.ExecuteScalar();
            }));
            return (cost, pending);
        }

        public void Dispose()
        {
            Database.Dispose();
            Scratch.Dispose();
        }
    }

    [Fact(DisplayName = "a disabled updater fetches nothing")]
    public async Task a_disabled_updater_fetches_nothing()
    {
        using var fixture = new Fixture();
        var outcome = await fixture.Updater(enabled: false).RefreshAsync();
        Assert.Equal(PricingUpdater.OutcomeKind.Disabled, outcome.Kind);
        Assert.Equal(0, fixture.FetchCalls);
    }

    [Fact(DisplayName = "a cache younger than a day is fresh without a fetch")]
    public async Task a_cache_younger_than_a_day_is_fresh_without_a_fetch()
    {
        using var fixture = new Fixture();
        fixture.Cache.Files[fixture.CachePath] = Bytes(Wrap(GptEntry));
        fixture.Cache.Written = Now - TimeSpan.FromHours(1);

        var outcome = await fixture.Updater().RefreshAsync();
        Assert.Equal(PricingUpdater.OutcomeKind.Fresh, outcome.Kind);
        Assert.Equal(0, fixture.FetchCalls);
    }

    [Fact(DisplayName = "the clock going back makes the updater fetch rather than trust the cache")]
    public async Task the_clock_going_back_makes_the_updater_fetch()
    {
        using var fixture = new Fixture();
        // The cache claims to be from tomorrow: the freshness window rejects it,
        // and the fetch prices a store that has nothing yet.
        fixture.Cache.Files[fixture.CachePath] = Bytes(Wrap(GptEntry));
        fixture.Cache.Written = Now + TimeSpan.FromDays(1);

        var outcome = await fixture.Updater().RefreshAsync();
        Assert.Equal(PricingUpdater.OutcomeKind.Updated, outcome.Kind);
        Assert.Equal(1, outcome.Versions);
        Assert.Equal(1, fixture.FetchCalls);
    }

    [Fact(DisplayName = "a forced check fetches even past a fresh cache")]
    public async Task a_forced_check_fetches_even_past_a_fresh_cache()
    {
        using var fixture = new Fixture();
        fixture.Cache.Files[fixture.CachePath] = Bytes(Wrap(GptEntry));
        fixture.Cache.Written = Now - TimeSpan.FromMinutes(1);

        var outcome = await fixture.Updater().RefreshAsync(force: true);
        Assert.Equal(PricingUpdater.OutcomeKind.Updated, outcome.Kind);
        Assert.Equal(1, outcome.Versions);
        Assert.Equal(1, fixture.FetchCalls);
    }

    [Fact(DisplayName = "a download failure reports the reason and caches nothing")]
    public async Task a_download_failure_reports_the_reason()
    {
        using var fixture = new Fixture();
        var updater = new PricingUpdater(fixture.Database, fixture.Bundled, fixture.CachePath, fixture.Clock,
            fetch: _ => throw new IOException("offline"), cache: fixture.Cache);

        var outcome = await updater.RefreshAsync();
        Assert.Equal(PricingUpdater.OutcomeKind.Failed, outcome.Kind);
        Assert.Equal("download: offline", outcome.Failure);
        Assert.Empty(fixture.Cache.Files);
        Assert.Equal(0, fixture.Database.Pricing.Count());
    }

    [Fact(DisplayName = "a manifest that does not decode fails without touching the store")]
    public async Task a_manifest_that_does_not_decode_fails()
    {
        using var fixture = new Fixture();
        fixture.Fetched = "not a manifest";

        var outcome = await fixture.Updater().RefreshAsync();
        Assert.Equal(PricingUpdater.OutcomeKind.Failed, outcome.Kind);
        Assert.StartsWith("unreadable:", outcome.Failure);
        Assert.Equal(0, fixture.Database.Pricing.Count());
        Assert.Empty(fixture.Cache.Files);
    }

    [Fact(DisplayName = "EC-R9 a fetched manifest that rewrites a bundled price is refused whole")]
    public async Task a_fetched_manifest_that_rewrites_a_bundled_price_is_refused()
    {
        using var fixture = new Fixture();
        fixture.Fetched = Wrap(GptEntry.Replace("\"input\":\"3\"", "\"input\":\"4\"", StringComparison.Ordinal));

        var outcome = await fixture.Updater().RefreshAsync();
        Assert.Equal(PricingUpdater.OutcomeKind.Failed, outcome.Kind);
        Assert.Equal("refused: it changes prices already recorded", outcome.Failure);
        Assert.Equal(0, fixture.Database.Pricing.Count());
        Assert.Empty(fixture.Cache.Files);
    }

    [Fact(DisplayName = "EC-R9 a fetched manifest that drops a bundled version is refused whole")]
    public async Task a_fetched_manifest_that_drops_a_bundled_version_is_refused()
    {
        using var fixture = new Fixture();
        fixture.Fetched = Wrap(BandEntry);

        var outcome = await fixture.Updater().RefreshAsync();
        Assert.Equal(PricingUpdater.OutcomeKind.Failed, outcome.Kind);
        Assert.Equal("refused: it changes prices already recorded", outcome.Failure);
        Assert.Empty(fixture.Cache.Files);
    }

    [Fact(DisplayName = "EC-R9 a fetched manifest must also keep everything the previous fetch carried")]
    public async Task a_fetched_manifest_must_keep_the_previous_fetch()
    {
        using var fixture = new Fixture();
        // Yesterday's fetch added the band version; today's drops it while
        // still preserving the bundled one.
        fixture.Cache.Files[fixture.CachePath] = Bytes(Wrap(GptEntry, BandEntry));
        fixture.Cache.Written = Now - TimeSpan.FromDays(2);
        fixture.Fetched = Wrap(GptEntry);

        var outcome = await fixture.Updater().RefreshAsync();
        Assert.Equal(PricingUpdater.OutcomeKind.Failed, outcome.Kind);
        Assert.Equal("refused: it changes prices already recorded", outcome.Failure);
    }

    [Fact(DisplayName = "a fetched manifest that only adds re-prices what it covers and caches itself")]
    public async Task a_fetched_manifest_that_only_adds_reprices_and_caches_itself()
    {
        using var fixture = new Fixture();
        fixture.IngestEvent();
        fixture.Fetched = Wrap(GptEntry, BandEntry);

        var outcome = await fixture.Updater().RefreshAsync();
        Assert.Equal(PricingUpdater.OutcomeKind.Updated, outcome.Kind);
        // Both versions are new to this store: the bundled one and the band.
        Assert.Equal(2, outcome.Versions);
        // The event's prompt is 1.1M tokens, over the 200k band: 1M input at
        // $6, 200k output at $30, 100k cached at $0.60 = $12.06 exactly.
        var (cost, pending) = fixture.State();
        Assert.Equal(12_060_000_000L, cost);
        Assert.Equal(0, pending);
        // The fetched copy is now the cache, dated by the injected clock.
        Assert.Single(fixture.Cache.Files);
        Assert.Equal(Now, fixture.Cache.Written);

        // Within a day, the next refresh is fresh without a fetch.
        var again = await fixture.Updater().RefreshAsync();
        Assert.Equal(PricingUpdater.OutcomeKind.Fresh, again.Kind);
        Assert.Equal(1, fixture.FetchCalls);
    }

    [Fact(DisplayName = "ApplyLocal prices history from the bundled manifest, then a preserving cache")]
    public void applyLocal_prices_history_from_the_bundled_manifest_then_a_preserving_cache()
    {
        using var fixture = new Fixture();
        fixture.IngestEvent();

        var first = fixture.Updater().ApplyLocal();
        Assert.Equal(1, first);
        Assert.Equal(6_030_000_000L, fixture.State().Cost);

        // A fetched copy that only adds the band: applied after the bundled
        // one, and the event moves to the band it belongs to.
        fixture.Cache.Files[fixture.CachePath] = Bytes(Wrap(GptEntry, BandEntry));
        fixture.Cache.Written = Now - TimeSpan.FromHours(2);

        var second = fixture.Updater().ApplyLocal();
        Assert.Equal(1, second);
        Assert.Equal(12_060_000_000L, fixture.State().Cost);
    }

    [Fact(DisplayName = "EC-R9 ApplyLocal ignores a cached copy that rewrote history")]
    public void applyLocal_ignores_a_cached_copy_that_rewrote_history()
    {
        using var fixture = new Fixture();
        fixture.IngestEvent();

        fixture.Cache.Files[fixture.CachePath] = Bytes(Wrap(
            GptEntry.Replace("\"input\":\"3\"", "\"input\":\"4\"", StringComparison.Ordinal)));
        fixture.Cache.Written = Now - TimeSpan.FromHours(2);

        fixture.Updater().ApplyLocal();
        // The bundled price, not the rewritten one, priced the event.
        Assert.Equal(6_030_000_000L, fixture.State().Cost);
        Assert.Equal(1, fixture.Database.Pricing.Count());
    }

    [Fact(DisplayName = "re-applying what is already stored changes nothing")]
    public void reapplying_what_is_already_stored_changes_nothing()
    {
        using var fixture = new Fixture();
        fixture.IngestEvent();
        var updater = fixture.Updater();
        updater.ApplyLocal();
        Assert.Equal(0, updater.ApplyLocal());
        Assert.Equal(6_030_000_000L, fixture.State().Cost);
    }

    [Fact(DisplayName = "Info reports the version count and when prices were last fetched")]
    public void info_reports_the_version_count_and_the_cache_time()
    {
        using var fixture = new Fixture();
        fixture.Cache.Files[fixture.CachePath] = Bytes(Wrap(GptEntry));
        fixture.Cache.Written = Now - TimeSpan.FromMinutes(90);

        var updater = fixture.Updater();
        updater.ApplyLocal();
        var (versions, fetchedAt) = updater.Info();
        Assert.Equal(1, versions);
        Assert.Equal(Now - TimeSpan.FromMinutes(90), fetchedAt);
    }
}
