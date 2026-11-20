//
//  Program.cs
//  Burnline (Windows port)
//
//  Copyright (C) 2026 Challapalli Harshavardhan Reddy
//  Licensed under the GNU Affero General Public License v3. See LICENSE and NOTICE.
//

using System.Text.Json;
using BurnlineStore.Schema;
using Microsoft.Data.Sqlite;

namespace Burnline.CorpusGen;

/// <summary>
/// Authors the conformance corpus in shared/conformance: a small database
/// of invented usage, written at an OLDER schema version so every reader
/// must open it, migrate it and agree on the figures. The expected figures
/// below are hand-computed and written beside the events on purpose: the
/// corpus is only a test when the two can disagree.
/// </summary>
internal static class Program
{
    private const int AuthoredSchemaVersion = 6;

    public static int Main(string[] arguments)
    {
        var output = arguments.Length > 0 ? arguments[0] : FindConformanceDirectory();
        Directory.CreateDirectory(output);
        var database = Path.Combine(output, "corpus.sqlite");
        var figures = Path.Combine(output, "expected.json");

        File.Delete(database);

        // Authored at version 6: the migrations from 7 on then rebuild the
        // event table, backfill the rollups and carry the data forward, so
        // the corpus exercises the whole upgrade path a real database takes.
        var migrations = SchemaBundle.Default()
            .Where(file => file.Version <= AuthoredSchemaVersion)
            .ToList();
        var version = new SchemaRunner(migrations, TimeProvider.System)
            .Migrate(database, Path.Combine(Path.GetTempPath(), "opencode", "burnline-corpus-backups"));
        if (version != AuthoredSchemaVersion)
            throw new InvalidOperationException($"the corpus must be authored at version {AuthoredSchemaVersion}, not {version}");

        using (var connection = new SqliteConnection(
                   new SqliteConnectionStringBuilder { DataSource = database, Pooling = false }.ToString()))
        {
            connection.Open();
            using var transaction = connection.BeginTransaction();
            Execute(connection, transaction, IdentitiesAndPrices);
            Execute(connection, transaction, Events);
            transaction.Commit();

            // Leave one self-contained file: everything checkpointed into
            // the database, no sidecar to commit or forget.
            using (var checkpoint = new SqliteCommand("PRAGMA wal_checkpoint(TRUNCATE)", connection))
                checkpoint.ExecuteNonQuery();
        }

        if (File.Exists(database + "-wal"))
            File.Delete(database + "-wal");

        File.WriteAllText(figures, JsonSerializer.Serialize(HandComputedFigures(), Json()));
        Console.WriteLine($"corpus written: {database}");
        Console.WriteLine($"figures written: {figures}");
        return 0;
    }

    private static void Execute(SqliteConnection connection, SqliteTransaction transaction, string sql)
    {
        using var command = new SqliteCommand(sql, connection, transaction);
        command.ExecuteNonQuery();
    }

    private static string FindConformanceDirectory()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null)
        {
            if (File.Exists(Path.Combine(directory.FullName, "AGENTS.md"))
                && Directory.Exists(Path.Combine(directory.FullName, "shared")))
                return Path.Combine(directory.FullName, "shared", "conformance");
            directory = directory.Parent;
        }
        throw new InvalidOperationException("run from the repository, or pass the output directory");
    }

    private static JsonSerializerOptions Json() => new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
    };

    // ------------------------------------------------------------------
    // The facts: every timestamp is a whole UTC epoch second, every cost a
    // hand-computed literal. The zone the figures group by is
    // America/New_York, whose clocks fall back on 1 November 2026.
    // ------------------------------------------------------------------

    private const string IdentitiesAndPrices = """
        INSERT INTO providers (id, key, display_name, enabled, created_at) VALUES
          (1, 'claude_code', 'Claude Code', 1, 1760000000),
          (2, 'codex', 'Codex', 1, 1760000000);

        INSERT INTO models (id, provider_id, canonical_name, display_name, family, kind, created_at) VALUES
          (1, 1, 'claude-sonnet-4-5', 'Claude Sonnet 4.5', 'claude', 'model', 1760000000),
          (2, 1, 'claude-opus-4-1', 'Claude Opus 4.1', 'claude', 'model', 1760000000),
          (3, 1, '<synthetic>', '<synthetic>', NULL, 'non_model', 1760000000),
          (4, 2, 'gpt-5.1-codex', 'GPT-5.1 Codex', 'gpt', 'model', 1760000000);

        INSERT INTO pricing_versions (
          id, model_id, valid_from, valid_until, input_nanos_per_mtok, cached_input_nanos_per_mtok,
          cache_write_nanos_per_mtok, cache_write_1h_nanos_per_mtok, output_nanos_per_mtok,
          reasoning_nanos_per_mtok, currency, source, confidence, created_at,
          service_tier, above_prompt_tokens)
        VALUES
          (1, 1, 1767225600, NULL, 3000000, 300000, 3750000, 6000000, 15000000, NULL,
             'USD', 'corpus', 'exact', 1760000000, 'standard', 0),
          (2, 4, 1767225600, NULL, 1250000, NULL, NULL, NULL, 10000000, NULL,
             'USD', 'corpus', 'exact', 1760000000, 'standard', 0);

        INSERT INTO projects (
          id, identity_kind, identity_key, display_name, user_alias, last_known_path,
          merged_into_id, first_seen_at, last_seen_at)
        VALUES
          (1, 'git_remote', 'github.com/igharsha7/Burnline-AI-Usage-Tracker', 'Burnline',
             NULL, NULL, NULL, 1793300000, 1793700000);

        INSERT INTO sessions (id, provider_id, source_session_id, project_id, started_at, ended_at) VALUES
          (1, 1, 'session-claude-a', 1, 1793330000, NULL),
          (2, 2, 'session-codex-a', 1, 1793335000, NULL);
        """;

    private const string Events = """
        INSERT INTO usage_events (
          id, provider_id, model_id, session_id, project_id, timestamp,
          input_tokens, cached_input_tokens, cache_write_tokens, cache_write_1h_tokens,
          output_tokens, reasoning_tokens, service_tier, pricing_version_id, cost_nanos,
          pricing_confidence, source_type, source_file, source_event_id, source_schema_version,
          source_offset, created_at)
        VALUES
          (1, 1, 1, 1, 1, 1793337000, 1000, 20000, 0, 0, 2000, 0, NULL, 1, 39000, 'exact',
           'claude_code_jsonl', '/home/user/.claude/projects/burnline/session-claude-a.jsonl',
           'corpus-0001', 'corpus-1', 0, 1793000000),
          (2, 1, 1, 1, 1, 1793396820, 210000, 1900000, 40000, 10000, 50000, 8000, NULL, 1, 2122500, 'exact',
           'claude_code_jsonl', '/home/user/.claude/projects/burnline/session-claude-a.jsonl',
           'corpus-0002', 'corpus-1', 512, 1793000000),
          (3, 1, 3, NULL, NULL, 1793398980, 500, 0, 0, 0, 0, 0, NULL, NULL, NULL, NULL,
           'claude_code_jsonl', '/home/user/.claude/projects/burnline/session-claude-a.jsonl',
           'corpus-0003', 'corpus-1', 1024, 1793000000),
          (4, 2, 4, 2, 1, 1793383200, 500000, 0, 0, 0, 250000, 0, NULL, 2, 3125000, 'exact',
           'codex_jsonl', '/home/user/.codex/sessions/2026/10/rollout-2026-10-30-a.jsonl',
           'corpus-0004', 'corpus-1', 0, 1793000000),
          (5, 1, 1, 1, 1, 1793419800, 5000, 0, 0, 0, 12000, 0, NULL, 1, 195000, 'exact',
           'claude_code_jsonl', '/home/user/.claude/projects/burnline/session-claude-a.jsonl',
           'corpus-0005', 'corpus-1', 1536, 1793000000),
          (6, 2, 4, 2, 1, 1793457600, 2, 0, 0, 0, 0, 0, NULL, 2, 2, 'exact',
           'codex_jsonl', '/home/user/.codex/sessions/2026/10/rollout-2026-10-30-a.jsonl',
           'corpus-0006', 'corpus-1', 256, 1793000000),
          (7, 1, 2, 1, 1, 1793480400, 30000, 0, 0, 0, 45000, 0, NULL, NULL, NULL, NULL,
           'claude_code_jsonl', '/home/user/.claude/projects/burnline/session-claude-a.jsonl',
           'corpus-0007', 'corpus-1', 2048, 1793000000),
          (8, 2, 4, 2, 1, 1793480400, 120000, 0, 0, 0, 30000, 0, 'priority', 2, 450000, 'exact',
           'codex_jsonl', '/home/user/.codex/sessions/2026/10/rollout-2026-10-30-a.jsonl',
           'corpus-0008', 'corpus-1', 512, 1793000000),
          (9, 2, 4, 2, 1, 1793509800, 80000, 0, 0, 0, 15000, 0, NULL, 2, 250000, 'exact',
           'codex_jsonl', '/home/user/.codex/sessions/2026/10/rollout-2026-10-30-a.jsonl',
           'corpus-0009', 'corpus-1', 768, 1793000000),
          (10, 1, 1, 1, 1, 1793527140, 1500, 8000, 0, 0, 3000, 0, NULL, 1, 51900, 'exact',
           'claude_code_jsonl', '/home/user/.claude/projects/burnline/session-claude-a.jsonl',
           'corpus-0010', 'corpus-1', 2560, 1793000000),
          (11, 1, 1, 1, 1, 1793514600, 900, 4000, 0, 0, 2000, 0, NULL, 1, 33900, 'exact',
           'claude_code_jsonl', '/home/user/.claude/projects/burnline/session-claude-a.jsonl',
           'corpus-0011', 'corpus-1', 3072, 1793000000),
          (12, 1, 1, 1, 1, 1793532000, 60000, 250000, 5000, 0, 9000, 0, NULL, 1, 408750, 'exact',
           'claude_code_jsonl', '/home/user/.claude/projects/burnline/session-claude-a.jsonl',
           'corpus-0012', 'corpus-1', 3584, 1793000000),
          (13, 2, 4, 2, 1, 1793577540, 250000, 0, 0, 0, 40000, 0, NULL, 2, 712500, 'exact',
           'codex_jsonl', '/home/user/.codex/sessions/2026/10/rollout-2026-10-30-a.jsonl',
           'corpus-0013', 'corpus-1', 1024, 1793000000),
          (14, 1, 1, 1, 1, 1793599200, 2500, 10000, 0, 0, 1000, 0, NULL, 1, 25500, 'exact',
           'claude_code_jsonl', '/home/user/.claude/projects/burnline/session-claude-a.jsonl',
           'corpus-0014', 'corpus-1', 4096, 1793000000),
          (15, 2, 4, 2, 1, 1793656800, 15000, 0, 0, 0, 25000, 0, NULL, 2, 268750, 'exact',
           'codex_jsonl', '/home/user/.codex/sessions/2026/10/rollout-2026-10-30-a.jsonl',
           'corpus-0015', 'corpus-1', 1280, 1793000000),
          (16, 1, 1, 1, 1, 1793690100, 700, 0, 0, 0, 500, 0, NULL, 1, 9600, 'exact',
           'claude_code_jsonl', '/home/user/.claude/projects/burnline/session-claude-a.jsonl',
           'corpus-0016', 'corpus-1', 4608, 1793000000);
        """;

    // ------------------------------------------------------------------
    // The expectations, computed by hand from the facts above. They are
    // literals on purpose — a generator that derived them could not be
    // wrong, and a corpus that cannot be wrong tests nothing.
    // ------------------------------------------------------------------

    private sealed record Provenance(
        string AuthoredBy, string AuthoredAtUtc, int AuthoredSchemaVersion, int TargetSchemaVersion, string Note);

    private sealed record Anchors(long FirstEventTimestampUtc, long LastEventTimestampUtc);

    private sealed record HalfEvenTie(string SourceEventId, long CostNanos, string Note);

    private sealed record Totals(
        long Events, long InputTokens, long CachedInputTokens, long CacheWriteTokens,
        long CacheWrite1hTokens, long OutputTokens, long ReasoningTokens, long CostNanos, long UnpricedEvents);

    private sealed record ProviderFigures(long Events, long CostNanos, long UnpricedEvents, string Key);

    private sealed record DayFigures(
        string Date, long StartUtc, long EndUtc, long Events, long InputTokens, long CachedInputTokens,
        long CacheWriteTokens, long CacheWrite1hTokens, long OutputTokens, long ReasoningTokens,
        long CostNanos, long UnpricedEvents);

    private sealed record CorpusJson(
        int Format, Provenance Provenance, string Zone, Anchors Anchors, HalfEvenTie HalfEvenTie,
        Totals Totals, IReadOnlyList<ProviderFigures> ByProvider, IReadOnlyList<DayFigures> LocalDays);

    private static CorpusJson HandComputedFigures() => new(
        Format: 1,
        Provenance: new Provenance(
            AuthoredBy: "windows-port",
            AuthoredAtUtc: "2026-11-21T00:00:00Z",
            AuthoredSchemaVersion: AuthoredSchemaVersion,
            TargetSchemaVersion: 14,
            Note: "Interim corpus authored from shared/schema by the Windows port. The Mac-authored database "
                + "owed by the owner supersedes it, with expected figures from the Mac suite; until then both "
                + "suits read these figures against this database."),
        Zone: "America/New_York",
        Anchors: new Anchors(FirstEventTimestampUtc: 1793337000, LastEventTimestampUtc: 1793690100),
        HalfEvenTie: new HalfEvenTie(
            SourceEventId: "corpus-0006", CostNanos: 2,
            Note: "two input tokens at 1,250,000 nanodollars per million is 2.5 exactly; half-even keeps 2"),
        Totals: new Totals(
            Events: 16, InputTokens: 1277102, CachedInputTokens: 2192000, CacheWriteTokens: 45000,
            CacheWrite1hTokens: 10000, OutputTokens: 484500, ReasoningTokens: 8000,
            CostNanos: 7692402, UnpricedEvents: 2),
        ByProvider:
        [
            new ProviderFigures(Events: 10, CostNanos: 2886150, UnpricedEvents: 2, Key: "claude_code"),
            new ProviderFigures(Events: 6, CostNanos: 4806252, UnpricedEvents: 0, Key: "codex"),
        ],
        LocalDays:
        [
            new DayFigures("2026-10-30", 1793332800, 1793419200, 4, 711500, 1920000, 40000, 10000, 302000, 8000, 5286500, 1),
            new DayFigures("2026-10-31", 1793419200, 1793505600, 4, 155002, 0, 0, 0, 87000, 0, 645002, 1),
            new DayFigures("2026-11-01", 1793505600, 1793595600, 5, 392400, 262000, 5000, 0, 69000, 0, 1457050, 0),
            new DayFigures("2026-11-02", 1793595600, 1793682000, 2, 17500, 10000, 0, 0, 26000, 0, 294250, 0),
            new DayFigures("2026-11-03", 1793682000, 1793768400, 1, 700, 0, 0, 0, 500, 0, 9600, 0),
        ]);
}
