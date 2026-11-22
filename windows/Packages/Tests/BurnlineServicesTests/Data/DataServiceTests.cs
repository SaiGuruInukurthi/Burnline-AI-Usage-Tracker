//
//  DataServiceTests.cs
//  Burnline (Windows port)
//
//  Copyright (C) 2026 Challapalli Harshavardhan Reddy
//  Licensed under the GNU Affero General Public License v3. See LICENSE and NOTICE.
//

using System.Text;
using BurnlineCore.Models;
using BurnlineCore.Money;
using BurnlineCore.Pricing;
using BurnlineCore.Providers;
using BurnlineCore.Usage;
using BurnlineServices.Data;
using BurnlineServices.Ingestion;
using BurnlineServices.Status;
using BurnlineStore.Database;
using BurnlineStore.Ingestion;
using BurnlineStore.Manifests;
using BurnlineStore.Repositories;
using BurnlineStore.Schema;
using BurnlineServicesTests.Ingestion;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Time.Testing;
using Xunit;

namespace BurnlineServicesTests.Data;

public class DataServiceTests : IDisposable
{
    private readonly TestDirectory scratch = new();
    private readonly FakeTimeProvider clock = new(new DateTimeOffset(2026, 11, 23, 13, 0, 0, TimeSpan.Zero));

    public void Dispose() => scratch.Dispose();

    private (BurnlineDatabase Database, DataService Data, ChangeFeed Changes) Open()
    {
        var database = BurnlineDatabase.Open(Path.Combine(scratch.Root, "burnline.sqlite"), clock);
        var reconciler = new Reconciler(
            new FakeIngestion(),
            [
                new ProbeAdapter(ProviderKeys.Codex, Path.Combine(scratch.Root, "codex")),
                new ProbeAdapter(ProviderKeys.ClaudeCode, Path.Combine(scratch.Root, "claude")),
            ],
            new FakeWatcherFactory(), clock);
        var changes = new ChangeFeed();
        return (database, new DataService(database, reconciler, changes, clock), changes);
    }

    private static IncomingUsage Record(string id, string model = "gpt-5.1-codex") =>
        new(id, "s1", null, model, 1_700_000_010,
            new TokenCounts(input: 1_000, output: 100),
            null, "codex_jsonl", "rollout.jsonl", "1", 0);

    [Fact]
    public void ExportWritesExactCsv()
    {
        var (database, data, _) = Open();
        database.Ingestion.Ingest([Record("e1")], [], ProviderKeys.Codex);
        var file = Path.Combine(scratch.Root, "export.csv");

        var rows = data.Export(ExportDataset.Events, ExportFormat.Csv, file);

        Assert.Equal(1L, rows);
        Assert.Equal(
            "timestamp,provider,model,project,session,input_tokens,cached_input_tokens," +
            "cache_write_tokens,cache_write_1h_tokens,output_tokens,reasoning_tokens,cost_usd," +
            "cache_savings_usd,pricing_confidence,service_tier\n" +
            "2023-11-14T22:13:30Z,codex,gpt-5.1-codex,,s1,1000,0,0,0,100,0,,,,\n",
            File.ReadAllText(file));
    }

    [Fact]
    public void ExportWritesExactJson()
    {
        var (database, data, _) = Open();
        database.Ingestion.Ingest([Record("e1")], [], ProviderKeys.Codex);
        var file = Path.Combine(scratch.Root, "export.json");

        var rows = data.Export(ExportDataset.Events, ExportFormat.Json, file);

        Assert.Equal(1L, rows);
        Assert.Equal(
            "[\n" +
            "{\"timestamp\":\"2023-11-14T22:13:30Z\",\"provider\":\"codex\"," +
            "\"model\":\"gpt-5.1-codex\",\"project\":null,\"session\":\"s1\"," +
            "\"input_tokens\":1000,\"cached_input_tokens\":0,\"cache_write_tokens\":0," +
            "\"cache_write_1h_tokens\":0,\"output_tokens\":100,\"reasoning_tokens\":0," +
            "\"cost_usd\":null,\"cache_savings_usd\":null,\"pricing_confidence\":null," +
            "\"service_tier\":null}\n" +
            "]\n",
            File.ReadAllText(file));
    }

    [Fact]
    public void AFailedExportLeavesNoFileAndNoStagingDirectory()
    {
        var (database, data, _) = Open();
        database.Ingestion.Ingest([Record("e1")], [], ProviderKeys.Codex);
        var blocked = Path.Combine(scratch.Root, "blocked.txt");
        File.WriteAllText(blocked, "a file where a folder should be");

        Assert.Throws<IOException>(() => data.Export(
            ExportDataset.Events, ExportFormat.Csv, Path.Combine(blocked, "inner", "export.csv")));

        Assert.DoesNotContain(Directory.EnumerateFileSystemEntries(scratch.Root),
            entry => Path.GetFileName(entry).StartsWith(".burnline-export-"));
    }

    [Fact]
    public void ABackupFolderHoldsTheStoreAndTheSettingsAndCanRestore()
    {
        var (database, data, _) = Open();
        database.Ingestion.Ingest([Record("e1")], [], ProviderKeys.Codex);
        var folder = Path.Combine(scratch.Root, "backup-folder");

        data.Backup(folder, "settings-bytes"u8.ToArray());

        Assert.True(File.Exists(Path.Combine(folder, "burnline.sqlite")));
        Assert.Equal("settings-bytes", File.ReadAllText(Path.Combine(folder, "settings.json")));
        using (var opened = new SqliteConnection(
            new SqliteConnectionStringBuilder
                { DataSource = Path.Combine(folder, "burnline.sqlite"), Pooling = false }.ToString()))
        {
            opened.Open();
            Assert.Equal(1L, (long)new SqliteCommand(
                "SELECT COUNT(*) FROM usage_events", opened).ExecuteScalar()!);
        }

        var plan = data.StageRestore(folder);

        Assert.Equal(SchemaBundle.LatestVersion, plan.Inspection.SchemaVersion);
        Assert.Equal(1L, plan.Inspection.Events);
        Assert.True(plan.IncludesSettings);
        Assert.True(File.Exists(Path.Combine(
            scratch.Root, "burnline.pending-restore.sqlite")));
        Assert.True(File.Exists(Path.Combine(
            scratch.Root, "burnline.pending-settings.json")));

        data.CancelRestore();

        Assert.False(File.Exists(Path.Combine(scratch.Root, "burnline.pending-restore.sqlite")));
        Assert.False(File.Exists(Path.Combine(scratch.Root, "burnline.pending-settings.json")));
    }

    [Fact]
    public void ARefusedRestoreLeavesNothingStaged()
    {
        var (_, data, _) = Open();
        var stranger = Path.Combine(scratch.Root, "stranger.sqlite");
        using (var connection = new SqliteConnection(
            new SqliteConnectionStringBuilder { DataSource = stranger, Pooling = false }.ToString()))
            connection.Open();

        var error = Assert.Throws<StoreException>(() => data.StageRestore(stranger));

        Assert.Equal("this is not a Burnline backup", error.Message);
        Assert.False(File.Exists(Path.Combine(scratch.Root, "burnline.pending-restore.sqlite")));
        Assert.False(File.Exists(Path.Combine(scratch.Root, "burnline.pending-settings.json")));
    }

    [Fact]
    public void StagedSettingsAreReadOnce()
    {
        var staged = Path.Combine(scratch.Root, "burnline.pending-settings.json");
        File.WriteAllText(staged, "the settings");

        Assert.Equal("the settings", Encoding.UTF8.GetString(DataService.TakeStagedSettings(scratch.Root)!));
        Assert.False(File.Exists(staged));
        Assert.Null(DataService.TakeStagedSettings(scratch.Root));
    }

    [Fact]
    public async Task DeletingEverythingAnnouncesBothProviders()
    {
        var (database, data, changes) = Open();
        database.Ingestion.Ingest([Record("e1")], [], ProviderKeys.Codex);
        using var subscription = changes.Subscribe();

        data.Delete(DeletionScope.Everything);

        Assert.True(await subscription.Reader.WaitToReadAsync(TestContext.Current.CancellationToken));
        Assert.True(subscription.Reader.TryRead(out var first));
        Assert.True(subscription.Reader.TryRead(out var second));
        Assert.False(subscription.Reader.TryRead(out _));
        Assert.Equal([ProviderKeys.ClaudeCode, ProviderKeys.Codex],
            [((StatusChange.Usage)first!).Provider, ((StatusChange.Usage)second!).Provider]);
        Assert.Equal(0L, database.Read(connection => (long)new SqliteCommand(
            "SELECT COUNT(*) FROM usage_events", connection).ExecuteScalar()!));
    }

    [Fact]
    public void ReapplyingModelNamesMovesEventsAndRepricesThem()
    {
        var (database, data, _) = Open();
        // An event arrives under a name the manifest has not learned yet, so
        // it keeps the name as its own unpriced model.
        database.Ingestion.Ingest([Record("e1", "gpt-5.5-2026-06")], [], ProviderKeys.Codex);
        var manifestPath = Path.Combine(scratch.Root, "aliases.json");
        File.WriteAllText(manifestPath, """
            {
              "schemaVersion": 1,
              "providers": {
                "codex": {
                  "models": [
                    {
                      "canonical": "gpt-5.5", "display": "GPT-5.5", "family": "gpt",
                      "aliases": [{"raw": "gpt-5.5-2026-06"}]
                    }
                  ],
                  "nonModels": []
                }
              }
            }
            """);
        database.Models.Sync(ModelAliasManifest.Load(manifestPath));
        var model = database.Models.Resolve(ProviderKeys.Codex, "gpt-5.5", 1_700_000_010).ModelId!.Value;
        database.Pricing.Append(model, 0, null, ServiceTier.Standard, 0,
            new TokenRates(
                input: new Nanodollars(3_000_000_000L),
                output: new Nanodollars(15_000_000_000L)),
            "test", PricingConfidence.Exact);

        var moved = data.ReapplyModelNames();

        Assert.Equal(1L, moved);
        // 1,000 input at 3/M plus 100 output at 15/M.
        Assert.Equal(4_500_000L, database.Read(connection => (long)new SqliteCommand(
            "SELECT cost_nanos FROM usage_events WHERE source_event_id = 'e1'", connection).ExecuteScalar()!));
        Assert.Equal("exact", database.Read(connection => (string)new SqliteCommand(
            "SELECT pricing_confidence FROM usage_events WHERE source_event_id = 'e1'",
            connection).ExecuteScalar()!));
    }

    [Fact]
    public void RecalculatingPricesPricedEventsThatArrivedBeforeTheirRates()
    {
        var (database, data, _) = Open();
        database.Ingestion.Ingest([Record("e1")], [], ProviderKeys.Codex);
        var model = database.Models.Resolve(ProviderKeys.Codex, "gpt-5.1-codex", 1_700_000_010).ModelId!.Value;

        Assert.Equal(DBNull.Value, database.Read(connection => new SqliteCommand(
            "SELECT cost_nanos FROM usage_events WHERE source_event_id = 'e1'",
            connection).ExecuteScalar()));

        database.Pricing.Append(model, 0, null, ServiceTier.Standard, 0,
            new TokenRates(
                input: new Nanodollars(3_000_000_000L),
                output: new Nanodollars(15_000_000_000L)),
            "test", PricingConfidence.Exact);
        var repriced = data.RecalculatePrices();

        Assert.Equal(1L, repriced);
        // 1,000 input at 3/M plus 100 output at 15/M: 3,000,000 + 1,500,000.
        Assert.Equal(4_500_000L, database.Read(connection => (long)new SqliteCommand(
            "SELECT cost_nanos FROM usage_events WHERE source_event_id = 'e1'",
            connection).ExecuteScalar()!));
    }

    [Fact]
    public void TheStoreChecksHealthyThroughTheService()
    {
        var (database, data, _) = Open();
        database.Ingestion.Ingest([Record("e1")], [], ProviderKeys.Codex);

        var check = data.Check();

        Assert.True(check.IsHealthy);
        Assert.Empty(check.Problems);
    }

    [Fact]
    public void DiagnosticsCarryFiguresAndRedactTheHome()
    {
        var (database, data, _) = Open();
        database.Ingestion.Ingest([Record("e1")], [], ProviderKeys.Codex);
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

        var diagnostics = data.Diagnostics("Burnline 0.1.0 (Windows)", [$"home: {home}\\Documents"]);

        var lines = diagnostics.Split('\n');
        Assert.Equal("Burnline diagnostics", lines[0]);
        Assert.Equal("App: Burnline 0.1.0 (Windows)", lines[1]);
        Assert.StartsWith("Windows: ", lines[2]);
        Assert.Equal($"Setting: home: ~\\Documents", lines[3]);
        Assert.Equal($"Schema: {SchemaBundle.LatestVersion}", lines[4]);
        Assert.StartsWith("Store: ", lines[5]);
        Assert.StartsWith("Rows: ", lines[6]);
        // Every tracked provider explains itself, with nothing synced yet.
        Assert.Contains("codex: not yet synced", lines);
        Assert.Contains("claude_code: not yet synced", lines);
        Assert.Contains("Check: healthy", lines);
        // The home path never appears in full.
        Assert.DoesNotContain(home, diagnostics);
    }

    [Fact]
    public void FromErrorClassifiesEveryStoreRefusal()
    {
        // A classified refusal carries its own failure instance through.
        var original = new StoreFailure.DiskFull();
        var carried = StoreFailureExtensions.FromError(new StoreException("x", original));
        Assert.Same(original, carried);

        Assert.IsType<StoreFailure.Corrupt>(
            StoreFailureExtensions.FromError(new SqliteException("the file is not a database", 26)));

        Assert.IsType<StoreFailure.NewerVersion>(
            StoreFailureExtensions.FromError(new SchemaTooNewException(15, 14)));

        var migration = Assert.IsType<StoreFailure.MigrationFailed>(
            StoreFailureExtensions.FromError(new MigrationException(1, @"C:\burnline.sqlite", "boom")));
        Assert.Equal(@"C:\burnline.sqlite", migration.BackupPath);

        var other = Assert.IsType<StoreFailure.Other>(
            StoreFailureExtensions.FromError(new SqliteException("locked", 5)));
        Assert.Contains("locked", other.Reason);
    }
}
