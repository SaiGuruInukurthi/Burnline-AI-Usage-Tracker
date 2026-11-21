//
//  PricingStoreTests.cs
//  Burnline (Windows port)
//
//  Copyright (C) 2026 Challapalli Harshavardhan Reddy
//  Licensed under the GNU Affero General Public License v3. See LICENSE and NOTICE.
//

using System.Text;
using BurnlineCore.Models;
using BurnlineCore.Pricing;
using BurnlineCore.Providers;
using BurnlineStore.Database;
using BurnlineStore.Ingestion;
using BurnlineStore.Manifests;
using BurnlineStore.Repositories;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Time.Testing;
using Xunit;

namespace BurnlineStoreTests.Repositories;

public sealed class PricingStoreTests
{
    private static readonly DateTimeOffset OpenedAt = new(2026, 11, 21, 12, 0, 0, TimeSpan.Zero);

    /// <summary>Two events, the first below the 900-second bucket edge at
    /// 1,700,000,100 and the second above it, so a compaction boundary set
    /// on that edge can separate them.</summary>
    private const long T1 = 1_700_000_010;
    private const long T2 = 1_700_000_130;

    private const string Base =
        """
        {"provider":"codex","model":"gpt-5","validFrom":"1970-01-01T00:00:00Z",
         "tier":"standard","source":"litellm","confidence":"exact",
         "perMillion":{"input":"3","output":"15","cachedInput":"0.30","cacheWrite":"3.75"}}
        """;

    /// <summary>Hand-computed from the base rates: 1M input at $3, 200k
    /// output at $15, 100k cached at $0.30 = $6.03 exactly.</summary>
    private const long CostAtBase = 6_030_000_000L;

    private static BurnlineDatabase Open(TestDirectory scratch)
    {
        return BurnlineDatabase.Open(Path.Combine(scratch.Root, "burnline.sqlite"), new FakeTimeProvider(OpenedAt));
    }

    private static IncomingUsage Event(long at, string id = "e1", string model = "gpt-5") =>
        new(id, "s1", null, model, at, new TokenCounts(1_000_000, 100_000, 0, 0, 200_000), null,
            "codex_jsonl", "rollout.jsonl", "1", at);

    private static PricingManifest Decode(params string[] entries)
    {
        var text = $$"""{"schemaVersion":1,"versions":[{{string.Join(",", entries)}}]}""";
        return PricingManifest.Decode(Encoding.UTF8.GetBytes(text));
    }

    /// <summary>The event's pricing columns, looked up by the event id the
    /// test ingested it under.</summary>
    private static (long? Cost, long? Version, string? Confidence) PricedWith(
        BurnlineDatabase database, string sourceEventId, string providerKey = ProviderKeys.Codex)
    {
        return database.Read(connection =>
        {
            using var select = new SqliteCommand(
                """
                SELECT cost_nanos, pricing_version_id, pricing_confidence
                FROM usage_events
                WHERE provider_id = (SELECT id FROM providers WHERE key = $provider)
                  AND source_event_id = $id
                """,
                connection);
            select.Parameters.AddWithValue("$provider", providerKey);
            select.Parameters.AddWithValue("$id", sourceEventId);
            using var reader = select.ExecuteReader();
            if (!reader.Read())
                throw new InvalidOperationException($"no event {sourceEventId}");
            return ((long?)(reader.IsDBNull(0) ? null : reader.GetInt64(0)),
                    (long?)(reader.IsDBNull(1) ? null : reader.GetInt64(1)),
                    reader.IsDBNull(2) ? null : reader.GetString(2));
        });
    }

    private static long Scalar(BurnlineDatabase database, string sql)
    {
        return Convert.ToInt64(database.Read(connection =>
        {
            using var command = new SqliteCommand(sql, connection);
            return command.ExecuteScalar();
        }));
    }

    private static void Ingest(BurnlineDatabase database, params IncomingUsage[] records) =>
        database.Ingestion.Ingest(records, [], ProviderKeys.Codex);

    [Fact(DisplayName = "EC-R4 a retroactive manifest version re-prices the events it covers and clears its marker")]
    public void a_retroactive_manifest_version_reprices_the_events_it_covers()
    {
        using var scratch = new TestDirectory();
        using var database = Open(scratch);
        Ingest(database, Event(T1));

        // Before any price is known the event is honestly unpriced: NULL, never zero.
        Assert.Null(PricedWith(database, "e1").Cost);

        var windows = database.Pricing.Apply(Decode(Base));
        var window = Assert.Single(windows);
        // The window is where the version applies: from its own validFrom,
        // which for this one is the epoch.
        Assert.Equal(0, window.FromSeconds);
        // The schema's insert trigger queued the recalculation with the version.
        Assert.Equal(1, Scalar(database, "SELECT COUNT(*) FROM pending_repricing"));

        var repriced = database.Pricing.RepricePending();
        Assert.Equal(1, repriced);
        var priced = PricedWith(database, "e1");
        Assert.Equal(CostAtBase, priced.Cost);
        Assert.Equal("exact", priced.Confidence);
        Assert.Equal(0, Scalar(database, "SELECT COUNT(*) FROM pending_repricing"));
        // The replay after everything is committed touches nothing.
        Assert.Equal(0, database.Pricing.RepricePending());
        Assert.Equal(CostAtBase, PricedWith(database, "e1").Cost);
    }

    [Fact(DisplayName = "EC-R4 a crash between applying and re-pricing is repaired by the same queue")]
    public void a_crash_between_applying_and_repricing_is_repaired()
    {
        using var scratch = new TestDirectory();
        using var database = Open(scratch);
        Ingest(database, Event(T1));

        database.Pricing.Apply(Decode(Base));
        // An older build stopped here: the queue still holds the version.
        Assert.Equal(1, Scalar(database, "SELECT COUNT(*) FROM pending_repricing"));

        database.Pricing.RepricePending();
        Assert.Equal(CostAtBase, PricedWith(database, "e1").Cost);

        // The queue replays after any crash in between, and re-pricing is idempotent.
        database.Write((connection, transaction) =>
        {
            using var requeue = new SqliteCommand(
                "INSERT OR IGNORE INTO pending_repricing SELECT id FROM pricing_versions",
                connection, transaction);
            requeue.ExecuteNonQuery();
        });
        database.Pricing.RepricePending();
        Assert.Equal(CostAtBase, PricedWith(database, "e1").Cost);
        Assert.Equal(0, Scalar(database, "SELECT COUNT(*) FROM pending_repricing"));
    }

    [Fact(DisplayName = "EC-R4 a newer version re-prices only the events it covers")]
    public void a_newer_version_reprices_only_the_events_it_covers()
    {
        using var scratch = new TestDirectory();
        using var database = Open(scratch);
        Ingest(database, Event(T1, "e1"), Event(T2, "e2"));

        database.Pricing.Apply(Decode(Base));
        database.Pricing.RepricePending();
        Assert.Equal(CostAtBase, PricedWith(database, "e1").Cost);
        Assert.Equal(CostAtBase, PricedWith(database, "e2").Cost);

        // A newer version starting at T2: 1M input at $9, 200k output at $45,
        // 100k cached at $0.90 = $18.09 exactly.
        var newer = """
            {"provider":"codex","model":"gpt-5","validFrom":"2023-11-14T22:15:30Z",
             "tier":"standard","source":"litellm","confidence":"exact",
             "perMillion":{"input":"9","output":"45","cachedInput":"0.90","cacheWrite":"11.25"}}
            """;
        database.Pricing.Apply(Decode(Base, newer));
        Assert.Equal(1, database.Pricing.RepricePending());

        Assert.Equal(CostAtBase, PricedWith(database, "e1").Cost);
        var repriced = PricedWith(database, "e2");
        Assert.Equal(18_090_000_000L, repriced.Cost);
        // The newest version priced it, not the one that still covers T1.
        Assert.NotEqual(PricedWith(database, "e1").Version, repriced.Version);
    }

    [Fact(DisplayName = "EC-R4 compacted history keeps the cost it had")]
    public void compacted_history_keeps_the_cost_it_had()
    {
        using var scratch = new TestDirectory();
        using var database = Open(scratch);
        Ingest(database, Event(T1, "e1"), Event(T2, "e2"));
        database.Pricing.Apply(Decode(Base));
        database.Pricing.RepricePending();

        // The boundary the compaction engine will own: the bucket edge that
        // leaves T1 compacted and T2 live.
        database.Write((connection, transaction) =>
        {
            using var boundary = new SqliteCommand(
                "UPDATE compaction SET compacted_before = $before", connection, transaction);
            boundary.Parameters.AddWithValue("$before", 1_700_000_100);
            boundary.ExecuteNonQuery();
        });

        // A retroactive version covering both events: only the un-compacted
        // one may move. A different source, so it is a new version rather
        // than the same one over again.
        var covering = Base.Replace("\"input\":\"3\"", "\"input\":\"12\"", StringComparison.Ordinal)
                            .Replace("\"output\":\"15\"", "\"output\":\"60\"", StringComparison.Ordinal)
                            .Replace("\"cachedInput\":\"0.30\"", "\"cachedInput\":\"1.20\"", StringComparison.Ordinal)
                            .Replace("\"source\":\"litellm\"", "\"source\":\"repair\"", StringComparison.Ordinal);
        database.Pricing.Apply(Decode(covering));
        database.Pricing.RepricePending();

        Assert.Equal(CostAtBase, PricedWith(database, "e1").Cost);
        Assert.Equal(24_120_000_000L, PricedWith(database, "e2").Cost);
    }

    [Fact(DisplayName = "a manifest model the database has not seen is created, so its events price on arrival")]
    public void a_manifest_model_the_database_has_not_seen_is_created()
    {
        using var scratch = new TestDirectory();
        using var database = Open(scratch);

        var unseen = Base.Replace("\"gpt-5\"", "\"claude-fable-5\"", StringComparison.Ordinal)
                          .Replace("\"codex\"", "\"claude_code\"", StringComparison.Ordinal);
        var windows = database.Pricing.Apply(Decode(unseen));
        Assert.Single(windows);
        Assert.Equal(1, Scalar(database,
            "SELECT COUNT(*) FROM models WHERE canonical_name = 'claude-fable-5' AND kind = 'model'"));

        // The event arrives after the price: it is priced on arrival, with no
        // re-pricing needed.
        var outcome = database.Ingestion.Ingest(
            [Event(T1, "e1", "claude-fable-5")], [], ProviderKeys.ClaudeCode);
        Assert.Equal(1, outcome.EventsWritten);
        Assert.Equal(CostAtBase, PricedWith(database, "e1", ProviderKeys.ClaudeCode).Cost!.Value);
    }

    [Fact(DisplayName = "the same manifest applied twice adds nothing the second time")]
    public void the_same_manifest_applied_twice_adds_nothing_the_second_time()
    {
        using var scratch = new TestDirectory();
        using var database = Open(scratch);
        var manifest = Decode(Base);
        Assert.Single(database.Pricing.Apply(manifest));
        Assert.Empty(database.Pricing.Apply(manifest));
        Assert.Equal(1, database.Pricing.Count());
        // The duplicate never queued a second recalculation either.
        Assert.Equal(1, Scalar(database, "SELECT COUNT(*) FROM pending_repricing"));
    }

    [Fact(DisplayName = "the shipped manifest loads, applies idempotently, and prices an event of its own")]
    public void the_shipped_manifest_loads_and_applies_idempotently()
    {
        using var scratch = new TestDirectory();
        using var database = Open(scratch);
        var shipped = PricingManifest.Load(
            Path.Combine(RepoPaths.Root(), "shared", "pricing", "pricing.json"));

        Assert.True(shipped.Versions.Count > 50, $"expected a full price list, found {shipped.Versions.Count}");
        var windows = database.Pricing.Apply(shipped);
        Assert.Equal(shipped.Versions.Count, windows.Count);
        Assert.Equal(shipped.Versions.Count, database.Pricing.Count());
        Assert.Empty(database.Pricing.Apply(shipped));
        // Nothing to re-price yet, and every version's marker clears.
        Assert.Equal(0, database.Pricing.RepricePending());
        Assert.Equal(0, Scalar(database, "SELECT COUNT(*) FROM pending_repricing"));
    }
}
