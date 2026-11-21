//
//  CodexRealHistoryTests.cs
//  Burnline (Windows port)
//
//  Copyright (C) 2026 Challapalli Harshavardhan Reddy
//  Licensed under the GNU Affero General Public License v3. See LICENSE and NOTICE.
//

using BurnlineProviders.Codex;
using BurnlineProviders.Identity;
using Xunit;

namespace BurnlineProvidersTests.Codex;

/// <summary>
/// Opt-in: reads this machine's real Codex history, so it is skipped unless
/// BURNLINE_REAL_HISTORY is set. The real files are never touched where they
/// live: every rollout is copied to a scratch directory first, and the parse
/// runs on the copies. Nothing the files hold is printed or stored beyond the
/// aggregate counts asserted here.
/// </summary>
public sealed class CodexRealHistoryTests
{
    [Fact(DisplayName = "opt-in: this machine's real Codex rollouts parse whole, with events")]
    public void this_machine_s_real_codex_rollouts_parse_whole_with_events()
    {
        if (Environment.GetEnvironmentVariable("BURNLINE_REAL_HISTORY") is null) return;

        var home = Environment.GetEnvironmentVariable("CODEX_HOME")
                   ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".codex");
        var sessions = Path.Combine(home, "sessions");
        Assert.True(Directory.Exists(sessions), "no Codex history on this machine to read");

        // One scratch home holding a copy of the sessions tree: the adapter's
        // own discovery then runs against the copies exactly as a sync would.
        using var scratch = new TestDirectory();
        var scratchHome = Path.Combine(scratch.Root, "home");
        var scratchSessions = Path.Combine(scratchHome, "sessions");
        var copied = 0;
        foreach (var original in Directory.EnumerateFiles(sessions, "*", SearchOption.AllDirectories)
                                          .OrderBy(static file => file, StringComparer.Ordinal))
        {
            var relative = Path.GetRelativePath(sessions, original);
            var destination = Path.Combine(scratchSessions, relative);
            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            File.Copy(original, destination);
            copied++;
        }
        Assert.True(copied > 0, "no rollout files found under the sessions directory");

        var adapter = new CodexAdapter([scratchHome], new ProjectIdentityResolver());
        var files = adapter.SourceFiles();
        Assert.Equal(copied, files.Count);
        Assert.NotEmpty(files);

        var records = 0L;
        var issues = 0;
        foreach (var file in files)
        {
            var output = adapter.Parse(file, 0, null);
            records += output.Records.Count;
            issues += output.Issues.Count;
            // Every pass ends somewhere to resume from: a plain rollout at its
            // own length, a compressed one at its decompressed length.
            Assert.True(output.EndOffset > 0, $"a pass over {Path.GetFileName(file)} consumed nothing");
            Assert.True(output.LinesRead > 0, $"a pass over {Path.GetFileName(file)} read no lines");
        }

        Assert.True(records > 0, $"parsed {copied} rollouts but no usage events came out");
        Assert.True(issues == 0, $"{issues} parse issues on real rollouts; the reasons are recorded, not printed");
    }
}
