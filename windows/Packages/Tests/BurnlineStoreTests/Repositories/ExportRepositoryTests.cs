//
//  ExportRepositoryTests.cs
//  Burnline (Windows port)
//
//  Copyright (C) 2026 Challapalli Harshavardhan Reddy
//  Licensed under the GNU Affero General Public License v3. See LICENSE and NOTICE.
//

using BurnlineCore.Models;
using BurnlineCore.Money;
using BurnlineCore.Providers;
using BurnlineCore.Pricing;
using BurnlineCore.Usage;
using BurnlineStore.Database;
using BurnlineStore.Ingestion;
using BurnlineStore.Repositories;
using Microsoft.Extensions.Time.Testing;
using Xunit;

namespace BurnlineStoreTests.Repositories;

public class ExportRepositoryTests : IDisposable
{
    private const long BucketEdge = 1_700_000_100;

    private readonly TestDirectory scratch = new();
    private readonly FakeTimeProvider clock = new(new DateTimeOffset(2026, 11, 23, 11, 0, 0, TimeSpan.Zero));

    public void Dispose() => scratch.Dispose();

    private static ProjectCandidate Project(string name) =>
        new(ProjectIdentity.GitRemote($"github.com/someone/{name}"), name, $@"C:\work\{name}", true);

    private static IncomingUsage Record(
        string id, string session, ProjectCandidate? project, long at,
        long input, long cached, long output) =>
        new(id, session, project, "alpha", at,
            new TokenCounts(input: input, cachedInput: cached, output: output),
            null, "codex_jsonl", "rollout.jsonl", "1", at);

    /// <summary>A store whose two events carry exact prices: input 3/M,
    /// cached reads 0.30/M, output 15/M.</summary>
    private BurnlineDatabase Seeded()
    {
        var database = BurnlineDatabase.Open(Path.Combine(scratch.Root, "burnline.sqlite"), clock);
        var root = database.Projects.FindOrCreate(Project("burnline"), BucketEdge);
        var child = database.Projects.FindOrCreate(Project("child"), BucketEdge);
        database.Projects.Merge(child, root);
        database.Projects.Rename(root, "My Burnline");
        var model = database.Models.Resolve(ProviderKeys.Codex, "alpha", BucketEdge + 10).ModelId!.Value;
        database.Pricing.Append(model, 0, null, ServiceTier.Standard, 0,
            new TokenRates(
                input: new Nanodollars(3_000_000_000L),
                cachedInput: new Nanodollars(300_000_000L),
                cacheWrite: new Nanodollars(3_750_000_000L),
                cacheWriteOneHour: new Nanodollars(6_000_000_000L),
                output: new Nanodollars(15_000_000_000L)),
            "test", PricingConfidence.Exact);
        database.Ingestion.Ingest(
        [
            // One event at the bucket's start reading 20,000 cached tokens.
            Record("e1", "s1", Project("burnline"), BucketEdge + 10, 1_000, 20_000, 2_000),
            // One event on the next bucket's edge, on the merged child, with
            // no cache traffic at all.
            Record("e2", "s2", Project("child"), BucketEdge + 900, 500, 0, 0),
        ], [], ProviderKeys.Codex);
        return database;
    }

    [Fact]
    public void BothDatasetsNameTheirColumns()
    {
        Assert.Equal(
        [
            "timestamp", "provider", "model", "project", "session", "input_tokens", "cached_input_tokens",
            "cache_write_tokens", "cache_write_1h_tokens", "output_tokens", "reasoning_tokens", "cost_usd",
            "cache_savings_usd", "pricing_confidence", "service_tier",
        ], ExportRepository.Columns(ExportDataset.Events));
        Assert.Equal(
        [
            "bucket_start", "provider", "model", "project", "events", "input_tokens", "cached_input_tokens",
            "cache_write_tokens", "cache_write_1h_tokens", "output_tokens", "reasoning_tokens", "cost_usd",
            "unpriced_events", "cache_savings_usd",
        ], ExportRepository.Columns(ExportDataset.Totals));
    }

    [Fact]
    public void EventRowsCarryExactDollarsAndIsoTimesAndTheMergedRootsName()
    {
        using var database = Seeded();
        var rows = new List<IReadOnlyList<ExportValue>>();
        var count = database.Exports.Rows(ExportDataset.Events, row => rows.Add([.. row]));

        Assert.Equal(2L, count);
        // The merged child is named by the root, and the root by its alias:
        // both events say "My Burnline". Money is written from nanodollars
        // with all nine fraction digits, never through floating point.
        Assert.Equal(
        [
            new ExportValue.Text("2023-11-14T22:15:10Z"),
            new ExportValue.Text("codex"),
            new ExportValue.Text("alpha"),
            new ExportValue.Text("My Burnline"),
            new ExportValue.Text("s1"),
            new ExportValue.Integer(1_000),
            new ExportValue.Integer(20_000),
            new ExportValue.Integer(0),
            new ExportValue.Integer(0),
            new ExportValue.Integer(2_000),
            new ExportValue.Integer(0),
            new ExportValue.Text("0.039000000"),
            new ExportValue.Text("0.054000000"),
            new ExportValue.Text("exact"),
            new ExportValue.Null(),
        ], rows[0]);
        Assert.Equal(
        [
            new ExportValue.Text("2023-11-14T22:30:00Z"),
            new ExportValue.Text("codex"),
            new ExportValue.Text("alpha"),
            new ExportValue.Text("My Burnline"),
            new ExportValue.Text("s2"),
            new ExportValue.Integer(500),
            new ExportValue.Integer(0),
            new ExportValue.Integer(0),
            new ExportValue.Integer(0),
            new ExportValue.Integer(0),
            new ExportValue.Integer(0),
            new ExportValue.Text("0.001500000"),
            new ExportValue.Text("0.000000000"),
            new ExportValue.Text("exact"),
            new ExportValue.Null(),
        ], rows[1]);
    }

    [Fact]
    public void TotalRowsComeFromTheRollupsWithTheSameNaming()
    {
        using var database = Seeded();
        var rows = new List<IReadOnlyList<ExportValue>>();
        var count = database.Exports.Rows(ExportDataset.Totals, row => rows.Add([.. row]));

        Assert.Equal(2L, count);
        Assert.Equal(
        [
            new ExportValue.Text("2023-11-14T22:15:00Z"),
            new ExportValue.Text("codex"),
            new ExportValue.Text("alpha"),
            new ExportValue.Text("My Burnline"),
            new ExportValue.Integer(1),
            new ExportValue.Integer(1_000),
            new ExportValue.Integer(20_000),
            new ExportValue.Integer(0),
            new ExportValue.Integer(0),
            new ExportValue.Integer(2_000),
            new ExportValue.Integer(0),
            new ExportValue.Text("0.039000000"),
            new ExportValue.Integer(0),
            new ExportValue.Text("0.054000000"),
        ], rows[0]);
        Assert.Equal(
        [
            new ExportValue.Text("2023-11-14T22:30:00Z"),
            new ExportValue.Text("codex"),
            new ExportValue.Text("alpha"),
            new ExportValue.Text("My Burnline"),
            new ExportValue.Integer(1),
            new ExportValue.Integer(500),
            new ExportValue.Integer(0),
            new ExportValue.Integer(0),
            new ExportValue.Integer(0),
            new ExportValue.Integer(0),
            new ExportValue.Integer(0),
            new ExportValue.Text("0.001500000"),
            new ExportValue.Integer(0),
            new ExportValue.Text("0.000000000"),
        ], rows[1]);
    }

    [Fact]
    public void AnEventWithoutAProjectOrSessionExportsNulls()
    {
        using var database = Seeded();
        database.Ingestion.Ingest(
            [Record("e3", "s3", null, BucketEdge + 1_800, 100, 0, 0)], [], ProviderKeys.Codex);
        var rows = new List<IReadOnlyList<ExportValue>>();

        database.Exports.Rows(ExportDataset.Events, row => rows.Add([.. row]));

        var orphan = rows.Single(row => ((ExportValue.Text)row[4]).Value == "s3");
        Assert.IsType<ExportValue.Null>(orphan[3]);
        // No cache traffic means no savings either, but the row still has
        // its cost from the input tokens alone.
        Assert.Equal(new ExportValue.Text("0.000300000"), orphan[11]);
        Assert.Equal(new ExportValue.Text("0.000000000"), orphan[12]);
    }
}
