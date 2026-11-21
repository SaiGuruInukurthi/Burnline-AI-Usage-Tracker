//
//  CodexRealQuotaTests.cs
//  Burnline (Windows port)
//
//  Copyright (C) 2026 Challapalli Harshavardhan Reddy
//  Licensed under the GNU Affero General Public License v3. See LICENSE and NOTICE.
//

using BurnlineCore.Providers;
using BurnlineCore.Quota;
using BurnlineProviders.Quota;
using Xunit;

namespace BurnlineProvidersTests.Quota;

/// <summary>
/// Reads this machine's real Codex quota, when BURNLINE_REAL_QUOTA is set.
/// The app-server is asked over its own JSON-RPC, so no credential is
/// touched; the rollout fallback reads a scratch copy of the sessions,
/// never the real files in place. Nothing an account identifies itself by
/// is asserted or printed: the test checks shape, not identity.
/// </summary>
public sealed class CodexRealQuotaTests : IDisposable
{
    private readonly TestDirectory scratch = new();

    public void Dispose() => scratch.Dispose();

    private static string RealCodexHome =>
        Environment.GetEnvironmentVariable("CODEX_HOME") ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".codex");

    [Fact(DisplayName = "The real app-server answers with windows and banked resets")]
    public async Task the_real_app_server_answers_with_windows_and_banked_resets()
    {
        if (Environment.GetEnvironmentVariable("BURNLINE_REAL_QUOTA") is null) return;

        var reader = new CodexAppServerReader();
        var reading = await reader.ReadAsync();

        Assert.Equal(ProviderKeys.Codex, reading.Provider);
        Assert.Equal(CodexAppServerReader.Source, reading.Source);
        Assert.Equal(QuotaScope.Account, reading.Scope);
        Assert.NotNull(reading.Plan);
        Assert.NotEmpty(reading.Windows);
        Assert.All(reading.Windows, window =>
        {
            Assert.False(string.IsNullOrEmpty(window.Key));
            Assert.InRange(window.PercentUsed, 0, 100);
        });
        // The app-server is the one source that reports banked resets; an
        // account may hold none, but the source can always see them.
        Assert.NotNull(reading.BankedResets);
        Assert.All(reading.BankedResets!, reset =>
        {
            Assert.False(string.IsNullOrEmpty(reset.SourceResetId));
            Assert.InRange(reset.ObservedAtSeconds, 1_700_000_000, 2_000_000_000);
        });
    }

    [Fact(DisplayName = "The real rollouts answer from a scratch copy, or honestly say none carry limits")]
    public async Task the_real_rollouts_answer_from_a_scratch_copy_or_honestly_say_none_carry_limits()
    {
        if (Environment.GetEnvironmentVariable("BURNLINE_REAL_QUOTA") is null) return;

        var sessions = Path.Combine(RealCodexHome, "sessions");
        Assert.True(Directory.Exists(sessions), "no Codex sessions to read");
        // A scratch copy: provider files are never read in place by tests.
        var copy = Path.Combine(scratch.Root, "sessions");
        foreach (var file in new DirectoryInfo(sessions).EnumerateFiles("*", SearchOption.AllDirectories))
        {
            var target = Path.Combine(copy, Path.GetRelativePath(sessions, file.FullName));
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(file.FullName, target, true);
        }

        var reader = new CodexRolloutQuotaReader([copy]);
        try
        {
            var reading = await reader.ReadAsync();
            Assert.Equal(CodexRolloutQuotaReader.Source, reading.Source);
            Assert.NotEmpty(reading.Windows);
            Assert.All(reading.Windows, window => Assert.InRange(window.PercentUsed, 0, 100));
        }
        catch (QuotaReadException failure)
        {
            // The sessions on this machine may all predate the limits, and
            // that is the fallback's honest answer, not a failure.
            Assert.Equal(QuotaReadErrorKind.Unreachable, failure.Error.Kind);
        }
    }
}
