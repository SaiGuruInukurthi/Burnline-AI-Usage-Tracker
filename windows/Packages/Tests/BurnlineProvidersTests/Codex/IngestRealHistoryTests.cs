//
//  IngestRealHistoryTests.cs
//  Burnline (Windows port)
//
//  Copyright (C) 2026 Challapalli Harshavardhan Reddy
//  Licensed under the GNU Affero General Public License v3. See LICENSE and NOTICE.
//

using BurnlineProviders.Codex;
using BurnlineProviders.Identity;
using BurnlineStore.Database;
using BurnlineStore.Ingestion;
using BurnlineStore.Repositories;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Time.Testing;
using Xunit;

namespace BurnlineProvidersTests.Codex;

/// <summary>
/// Opt-in: the whole phase-2 pipeline against this machine's real Codex
/// history — parse every rollout, write every record, then prove the write is
/// idempotent by parsing and writing it all a second time. Skipped unless
/// BURNLINE_REAL_HISTORY is set. The real files are only ever read from a
/// scratch copy; nothing they hold is printed or stored beyond the aggregate
/// counts asserted here.
/// </summary>
public sealed class IngestRealHistoryTests
{
    [Fact(DisplayName = "opt-in: this machine's real Codex history ingests whole and re-ingests empty")]
    public void this_machine_s_real_codex_history_ingests_whole_and_re_ingests_empty()
    {
        if (Environment.GetEnvironmentVariable("BURNLINE_REAL_HISTORY") is null) return;

        var home = Environment.GetEnvironmentVariable("CODEX_HOME")
                   ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".codex");
        var sessions = Path.Combine(home, "sessions");
        Assert.True(Directory.Exists(sessions), "no Codex history on this machine to read");

        using var scratch = new TestDirectory();
        var scratchHome = Path.Combine(scratch.Root, "home");
        var scratchSessions = Path.Combine(scratchHome, "sessions");
        foreach (var original in Directory.EnumerateFiles(sessions, "*", SearchOption.AllDirectories))
        {
            var relative = Path.GetRelativePath(sessions, original);
            var destination = Path.Combine(scratchSessions, relative);
            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            File.Copy(original, destination);
        }
        Assert.True(Directory.EnumerateFiles(scratchSessions, "*", SearchOption.AllDirectories).Any(),
            "no rollout files found under the sessions directory");

        var adapter = new CodexAdapter([scratchHome], new ProjectIdentityResolver());
        var files = adapter.SourceFiles();
        Assert.NotEmpty(files);

        using var database = BurnlineDatabase.Open(
            Path.Combine(scratch.Root, "store", "burnline.sqlite"),
            new FakeTimeProvider(new DateTimeOffset(2026, 11, 21, 12, 0, 0, TimeSpan.Zero)));

        long records = 0;
        long events = 0;
        foreach (var file in files)
        {
            var output = adapter.Parse(file, 0, null);
            Assert.Empty(output.Issues);
            records += output.Records.Count;
            var outcome = database.Ingestion.Ingest(output.Records, output.Issues, "codex",
                new SourceState("codex", Path.GetFileName(file), lastOffset: output.EndOffset));
            events += outcome.EventsWritten;
        }

        Assert.True(records > 0, "parsed the rollouts but no usage records came out");
        Assert.Equal(records, events);

        // The rollups the triggers keep agree with the events they hold.
        Assert.Equal(Scalar(database, "SELECT COUNT(*) FROM usage_events"),
            Scalar(database, "SELECT sum(events) FROM usage_rollups"));
        Assert.Equal(Scalar(database, "SELECT sum(input_tokens) FROM usage_events"),
            Scalar(database, "SELECT sum(input_tokens) FROM usage_rollups"));
        Assert.Equal(Scalar(database, "SELECT sum(output_tokens) FROM usage_events"),
            Scalar(database, "SELECT sum(output_tokens) FROM usage_rollups"));

        // No pricing manifest is loaded in this test, so every event is
        // honestly unpriced: null, never zero.
        Assert.Equal(0L, Scalar(database, "SELECT COUNT(*) FROM usage_events WHERE cost_nanos IS NOT NULL"));
        Assert.Equal(Scalar(database, "SELECT COUNT(*) FROM usage_events"),
            Scalar(database, "SELECT sum(unpriced_events) FROM usage_rollups"));

        // Every file's position was saved with its events.
        Assert.Equal((long)files.Count, Scalar(database, "SELECT COUNT(*) FROM source_states"));

        // The second pass: every file re-read, every record re-sent, and the
        // store absorbs the repeat — nothing doubles, nothing moves.
        var rewritten = 0;
        foreach (var file in files)
        {
            var output = adapter.Parse(file, 0, null);
            rewritten += database.Ingestion.Ingest(output.Records, output.Issues, "codex").EventsWritten;
        }
        Assert.Equal(0, rewritten);
        Assert.Equal(events, Scalar(database, "SELECT COUNT(*) FROM usage_events"));
        Assert.Equal(Scalar(database, "SELECT COUNT(*) FROM usage_events"),
            Scalar(database, "SELECT sum(events) FROM usage_rollups"));
    }

    private static object? Scalar(BurnlineDatabase database, string sql) =>
        database.Read(connection => new SqliteCommand(sql, connection).ExecuteScalar());
}
