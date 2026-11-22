//
//  DeletionTests.cs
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
using BurnlineStore.Compaction;
using BurnlineStore.Database;
using BurnlineStore.Ingestion;
using BurnlineStore.Repositories;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Time.Testing;
using Xunit;

namespace BurnlineStoreTests.Database;

public class DeletionTests : IDisposable
{
    private const long BucketEdge = 1_700_000_100;

    private readonly TestDirectory scratch = new();
    private readonly FakeTimeProvider clock = new(new DateTimeOffset(2026, 11, 23, 8, 0, 0, TimeSpan.Zero));

    public void Dispose() => scratch.Dispose();

    private BurnlineDatabase Open() =>
        BurnlineDatabase.Open(Path.Combine(scratch.Root, "burnline.sqlite"), clock);

    private static ProjectCandidate Project(string name) =>
        new(ProjectIdentity.GitRemote($"github.com/someone/{name}"), name, $@"C:\work\{name}", true);

    private static IncomingUsage Record(
        string id, string session, ProjectCandidate? project, long at, string provider = ProviderKeys.Codex) =>
        new(id, session, project, "gpt-5.1-codex", at,
            new TokenCounts(input: 1_000, output: 100),
            null, "codex_jsonl", "rollout.jsonl", "1", at);

    private static QuotaSnapshot Snapshot(string provider, long at) =>
        new(provider, "weekly", "Weekly", QuotaScope.Account, at,
            50, null, 100, "requests", 50, null, null, QuotaStatus.Healthy, "app-server");

    [Fact]
    public void ProviderDeletionRemovesOnlyThatProvidersUsageAndHistory()
    {
        using var database = Open();
        var codex = new[]
        {
            Record("c1", "sc1", Project("burnline"), 1_700_000_010),
            Record("c2", "sc1", Project("burnline"), 1_700_000_020),
        };
        var claude = new[]
        {
            Record("a1", "sa1", Project("burnline"), 1_700_000_030, ProviderKeys.ClaudeCode),
        };
        database.Ingestion.Ingest(
            codex, [new ParseIssue("rollout.jsonl", 3, "not a valid record: unreadable JSON")],
            ProviderKeys.Codex,
            new SourceState(ProviderKeys.Codex, "rollout.jsonl", lastOffset: 8));
        database.Ingestion.Ingest(
            claude, [new ParseIssue("session.jsonl", 4, "not a valid record: unreadable JSON")],
            ProviderKeys.ClaudeCode);
        database.Quota.Append(Snapshot(ProviderKeys.Codex, 1_700_000_040));
        database.Quota.Append(Snapshot(ProviderKeys.ClaudeCode, 1_700_000_050));
        database.Quota.Save(new BankedReset(
            ProviderKeys.Codex, "reset-1", null, null, null, null,
            BankedResetStatus.Held, "app-server", 1_700_000_060));
        database.Quota.Save(new BankedReset(
            ProviderKeys.ClaudeCode, "reset-2", null, null, null, null,
            BankedResetStatus.Held, "endpoint", 1_700_000_070));
        database.Notifications.Record(
            new AlertKey(ProviderKeys.Codex, "weekly", AlertKind.LimitReached, null, "codex:weekly:1"), 1);
        database.Notifications.Record(
            new AlertKey(ProviderKeys.ClaudeCode, "weekly", AlertKind.LimitReached, null, "claude:weekly:1"), 1);

        var report = database.Delete(new DeletionScope.ProviderScope(ProviderKeys.Codex));

        Assert.Equal(new DeletionReport(2, 1), report);
        // The other provider keeps everything, and the shared project stays.
        Assert.Equal(1L, Count(database, "usage_events"));
        Assert.Equal(1L, Count(database, "sessions", "WHERE source_session_id = 'sa1'"));
        Assert.Equal(1L, Count(database, "projects"));
        // The codex history went with its usage; the claude history stays.
        Assert.Equal(0L, Count(database, "quota_snapshots", "WHERE provider_id = 2"));
        Assert.Equal(1L, Count(database, "quota_snapshots"));
        Assert.Equal(0L, Count(database, "banked_resets", "WHERE provider_id = 2"));
        Assert.Equal(1L, Count(database, "banked_resets"));
        Assert.Equal(0L, Count(database, "notification_events", "WHERE provider_id = 2"));
        Assert.Equal(1L, Count(database, "notification_events"));
        Assert.Equal(0L, Count(database, "parser_errors", "WHERE provider_id = 2"));
        Assert.Equal(1L, Count(database, "parser_errors"));
        // Source positions survive, so the deleted usage is not imported again.
        Assert.Equal(1L, Count(database, "source_states"));
        // The deleted provider's rollups went with its events; the shared
        // project row keeps the other provider's quarter hour.
        Assert.Equal(1L, Count(database, "usage_rollups"));
    }

    [Fact]
    public void ProjectDeletionIsRootInclusiveAndRemovesOnlyUnusedProjects()
    {
        using var database = Open();
        var root = database.Projects.FindOrCreate(Project("root"), 1_700_000_000);
        var child = database.Projects.FindOrCreate(Project("child"), 1_700_000_000);
        var other = database.Projects.FindOrCreate(Project("other"), 1_700_000_000);
        database.Projects.Merge(child, root);
        database.Ingestion.Ingest(
        [
            Record("r1", "sr", Project("root"), 1_700_000_010),
            Record("r2", "sr", Project("child"), 1_700_000_020),
        ], [], ProviderKeys.Codex);
        database.Ingestion.Ingest(
            [Record("o1", "so", Project("other"), 1_700_000_030)], [], ProviderKeys.Codex);
        // A session that keeps one event on another project: deleting the
        // root's usage must not take the session its surviving event names.
        database.Ingestion.Ingest(
        [
            Record("s1", "shared", Project("root"), 1_700_000_040),
            Record("s2", "shared", Project("other"), 1_700_000_050),
        ], [], ProviderKeys.Codex);

        var report = database.Delete(new DeletionScope.ProjectScope(root));

        // The root's own event, the merged child's and the shared session's
        // root-side event went together.
        Assert.Equal(new DeletionReport(3, 1), report);
        Assert.Equal(2L, Count(database, "usage_events"));
        // The session that still has an event survives with it.
        Assert.Equal(1L, Count(database, "sessions", "WHERE source_session_id = 'shared'"));
        // The child became unused and went; the root stays, still named by
        // the session that survived with its event on another project.
        Assert.Equal(2L, Count(database, "projects"));
        Assert.Equal(1L, Count(database, "projects", $"WHERE id = {root}"));
        Assert.Equal(0L, Count(database, "projects", $"WHERE id = {child}"));
    }

    [Fact]
    public void RangeDeletionTakesOnlyWholeCompactedQuarterHoursInsideTheWindow()
    {
        using var database = Open();
        database.Ingestion.Ingest(
        [
            Record("old-1", "sold", Project("burnline"), BucketEdge + 10),
            Record("old-2", "sold", Project("burnline"), BucketEdge + 20),
        ], [], ProviderKeys.Codex);
        new Compactor(database).Compact(BucketEdge + 900);
        database.Ingestion.Ingest(
            [Record("live-1", "slive", Project("burnline"), BucketEdge + 1_000)], [], ProviderKeys.Codex);
        database.Quota.Append(Snapshot(ProviderKeys.Codex, BucketEdge + 10));
        database.Quota.Append(Snapshot(ProviderKeys.Codex, BucketEdge + 1_000));

        var report = database.Delete(new DeletionScope.RangeScope(
            new TimeWindow(BucketEdge, BucketEdge + 900)));

        // The compacted events were already gone; the live event sits outside
        // the window and stays, with its quarter hour.
        Assert.Equal(new DeletionReport(0, 1), report);
        Assert.Equal(1L, Count(database, "usage_events"));
        Assert.Equal(1L, Count(database, "usage_rollups"));
        Assert.Equal((BucketEdge + 900) / 900, database.Read(connection =>
            new SqliteCommand("SELECT bucket FROM usage_rollups", connection).ExecuteScalar()));
        // The quota history inside the window went; the live one stays.
        Assert.Equal(1L, Count(database, "quota_snapshots"));
    }

    [Fact]
    public void EverythingDeletionEmptiesEveryTableAndResetsTheBoundary()
    {
        using var database = Open();
        database.Ingestion.Ingest(
        [
            Record("old-1", "sold", Project("burnline"), BucketEdge + 10),
            Record("old-2", "sold", Project("burnline"), BucketEdge + 20),
        ], [], ProviderKeys.Codex);
        new Compactor(database).Compact(BucketEdge + 900);
        database.Ingestion.Ingest(
            [Record("live-1", "slive", Project("burnline"), BucketEdge + 1_000)], [], ProviderKeys.Codex);
        database.Ingestion.Ingest(
            [Record("a1", "sa", null, BucketEdge + 1_100, ProviderKeys.ClaudeCode)], [], ProviderKeys.ClaudeCode);
        database.Quota.Append(Snapshot(ProviderKeys.Codex, BucketEdge + 10));
        database.Quota.Save(new BankedReset(
            ProviderKeys.Codex, "reset-1", null, null, null, null,
            BankedResetStatus.Held, "app-server", BucketEdge + 20));
        database.Notifications.Record(
            new AlertKey(ProviderKeys.Codex, "weekly", AlertKind.LimitReached, null, "codex:weekly:1"), 1);
        database.Write((connection, transaction) =>
        {
            using var achievement = new SqliteCommand(
                "INSERT INTO achievements (key, tier, provider_id, value, awarded_at, created_at) " +
                "VALUES ('first-million', 'bronze', 2, 1000, 0, 0)",
                connection, transaction);
            achievement.ExecuteNonQuery();
        });

        var report = database.Delete(DeletionScope.Everything);

        // The live events went too; the compacted ones were gone already. All
        // three sessions (the compacted one and both live ones) orphaned.
        Assert.Equal(new DeletionReport(2, 3), report);
        foreach (var table in new[]
                 {
                     "usage_events", "usage_rollups", "sessions", "projects",
                     "quota_snapshots", "banked_resets", "notification_events",
                     "parser_errors", "achievements", "pending_quota_resets",
                 })
            Assert.Equal(0L, Count(database, table));
        // No compacted history is left, so the boundary starts over.
        Assert.Equal(0L, database.Read(connection =>
            new SqliteCommand("SELECT compacted_before FROM compaction", connection).ExecuteScalar()));
    }

    private static long Count(BurnlineDatabase database, string table, string where = "") =>
        database.Read(connection => (long)new SqliteCommand(
            $"SELECT COUNT(*) FROM {table} {where}", connection).ExecuteScalar()!);
}
