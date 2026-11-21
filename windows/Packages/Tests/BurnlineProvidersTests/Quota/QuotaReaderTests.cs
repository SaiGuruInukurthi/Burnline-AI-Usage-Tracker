//
//  QuotaReaderTests.cs
//  Burnline (Windows port)
//
//  Copyright (C) 2026 Challapalli Harshavardhan Reddy
//  Licensed under the GNU Affero General Public License v3. See LICENSE and NOTICE.
//

using System.Diagnostics;
using BurnlineCore.Providers;
using BurnlineCore.Quota;
using BurnlineProviders.Quota;
using Xunit;

namespace BurnlineProvidersTests.Quota;

public sealed class QuotaReaderTests
{
    private sealed class ScriptedReader(string provider, Func<Task<QuotaReading>> read) : IQuotaReader
    {
        public string Provider { get; } = provider;
        public int Reads { get; private set; }
        public async Task<QuotaReading> ReadAsync()
        {
            Reads += 1;
            return await read();
        }
    }

    private static QuotaReading Reading(string provider) =>
        new(provider, 0, "test", QuotaScope.Account, Plan: null, [], BankedResets: null);

    private static Task<QuotaReading> Failing(QuotaReadError error) =>
        throw new QuotaReadException(error);

    [Fact(DisplayName = "Every error says its reason in words fit to show")]
    public void every_error_says_its_reason_in_words_fit_to_show()
    {
        Assert.Equal("Codex is not installed.", QuotaReadError.NotInstalled("Codex").Reason);
        Assert.Equal("Codex is not signed in with ChatGPT.", QuotaReadError.NotSignedIn("Codex is not signed in with ChatGPT.").Reason);
        Assert.Equal("The login has expired. Using the tool again renews it.", QuotaReadError.CredentialExpired().Reason);
        Assert.Equal("Could not reach the provider: no answer within 15 seconds.", QuotaReadError.Unreachable("no answer within 15 seconds").Reason);
        Assert.Equal("The provider asked Burnline to check less often.", QuotaReadError.RateLimited().Reason);
        Assert.Equal("This Codex account reports no usage limits.", QuotaReadError.Unsupported("This Codex account reports no usage limits.").Reason);
        Assert.Equal("The provider's answer was not understood: rate limits.", QuotaReadError.Malformed("rate limits").Reason);
    }

    [Fact(DisplayName = "Only an account without limits stops the fallback chain")]
    public void only_an_account_without_limits_stops_the_fallback_chain()
    {
        Assert.True(QuotaReadError.Unreachable("down").WorthFallingBack);
        Assert.True(QuotaReadError.CredentialExpired().WorthFallingBack);
        Assert.True(QuotaReadError.RateLimited().WorthFallingBack);
        Assert.False(QuotaReadError.Unsupported("no limits").WorthFallingBack);
    }

    [Fact(DisplayName = "The first reader that answers wins")]
    public async Task the_first_reader_that_answers_wins()
    {
        var first = new ScriptedReader(ProviderKeys.Codex, () => Failing(QuotaReadError.Unreachable("down")));
        var second = new ScriptedReader(ProviderKeys.Codex, () => Task.FromResult(Reading(ProviderKeys.Codex)));
        var chain = new FallbackQuotaReader([first, second]);

        var reading = await chain.ReadAsync();
        Assert.Equal(1, first.Reads);
        Assert.Equal(1, second.Reads);
        Assert.Equal(ProviderKeys.Codex, reading.Provider);
    }

    [Fact(DisplayName = "An account without limits is not retried against a fallback")]
    public async Task an_account_without_limits_is_not_retried_against_a_fallback()
    {
        var first = new ScriptedReader(ProviderKeys.Codex,
            () => Failing(QuotaReadError.Unsupported("This Codex account reports no usage limits.")));
        var second = new ScriptedReader(ProviderKeys.Codex, () => Task.FromResult(Reading(ProviderKeys.Codex)));
        var chain = new FallbackQuotaReader([first, second]);

        var failure = await Assert.ThrowsAsync<QuotaReadException>(() => chain.ReadAsync());
        Assert.Equal(QuotaReadErrorKind.Unsupported, failure.Error.Kind);
        Assert.Equal(0, second.Reads);
    }

    [Fact(DisplayName = "When every reader fails, the preferred source's error is the one reported")]
    public async Task when_every_reader_fails_the_preferred_sources_error_is_the_one_reported()
    {
        var first = new ScriptedReader(ProviderKeys.Codex, () => Failing(QuotaReadError.CredentialExpired()));
        var second = new ScriptedReader(ProviderKeys.Codex, () => Failing(QuotaReadError.RateLimited()));
        var chain = new FallbackQuotaReader([first, second]);

        var failure = await Assert.ThrowsAsync<QuotaReadException>(() => chain.ReadAsync());
        Assert.Equal(QuotaReadErrorKind.CredentialExpired, failure.Error.Kind);
    }

    [Fact(DisplayName = "A fallback chain reads one provider, and is never empty")]
    public void a_fallback_chain_reads_one_provider_and_is_never_empty()
    {
        Assert.Throws<ArgumentException>(() => new FallbackQuotaReader(Array.Empty<IQuotaReader>()));

        var mixed = new[]
        {
            new ScriptedReader(ProviderKeys.Codex, () => Task.FromResult(Reading(ProviderKeys.Codex))),
            new ScriptedReader(ProviderKeys.ClaudeCode, () => Task.FromResult(Reading(ProviderKeys.ClaudeCode))),
        };
        Assert.Throws<ArgumentException>(() => new FallbackQuotaReader(mixed));
    }
}

public sealed class ExecutableLocatorTests : IDisposable
{
    private readonly TestDirectory scratch = new();

    public void Dispose() => scratch.Dispose();

    [Fact(DisplayName = "A tool is found in an install directory, trying the executable forms")]
    public void a_tool_is_found_in_an_install_directory_trying_the_executable_forms()
    {
        var bin = Path.Combine(scratch.Root, "bin");
        Directory.CreateDirectory(bin);
        File.WriteAllText(Path.Combine(bin, "codex.cmd"), "@echo off");

        var locator = new ExecutableLocator(environment: new Dictionary<string, string?>(),
                                            installDirectories: [bin]);
        Assert.Equal(Path.Combine(bin, "codex.cmd"), locator.Find("codex"));
    }

    [Fact(DisplayName = "PATH is searched before the install directories, and extras come last")]
    public void path_is_searched_before_the_install_directories_and_extras_come_last()
    {
        var onPath = Path.Combine(scratch.Root, "path");
        var installed = Path.Combine(scratch.Root, "installed");
        Directory.CreateDirectory(onPath);
        Directory.CreateDirectory(installed);
        File.WriteAllText(Path.Combine(onPath, "codex.exe"), "");
        File.WriteAllText(Path.Combine(installed, "codex.exe"), "");

        var environment = new Dictionary<string, string?> { ["PATH"] = onPath };
        var locator = new ExecutableLocator(environment, installDirectories: [installed]);
        Assert.Equal(Path.Combine(onPath, "codex.exe"), locator.Find("codex"));

        var direct = Path.Combine(scratch.Root, "direct-codex.exe");
        File.WriteAllText(direct, "");
        var withExtra = new ExecutableLocator(new Dictionary<string, string?>(), [], extraCandidates: [direct]);
        Assert.Equal(direct, withExtra.Find("codex"));
    }

    [Fact(DisplayName = "An extra candidate can be a directory, searched for the tool's forms")]
    public void an_extra_candidate_can_be_a_directory_searched_for_the_tools_forms()
    {
        var vendor = Path.Combine(scratch.Root, "vendor");
        Directory.CreateDirectory(vendor);
        File.WriteAllText(Path.Combine(vendor, "codex.exe"), "");

        var locator = new ExecutableLocator(new Dictionary<string, string?>(), [],
            extraCandidates: [vendor + Path.DirectorySeparatorChar]);
        Assert.Equal(Path.Combine(vendor, "codex.exe"), locator.Find("codex"));
    }

    [Fact(DisplayName = "Nothing found is null, never a guess")]
    public void nothing_found_is_null_never_a_guess()
    {
        var locator = new ExecutableLocator(new Dictionary<string, string?> { ["PATH"] = scratch.Root }, []);
        Assert.Null(locator.Find("never-installed"));
    }
}

public sealed class LineProcessTests
{
    private const string Cmd = "cmd.exe";

    [Fact(DisplayName = "A launched process answers over its stdout, one line at a time")]
    public async Task a_launched_process_answers_over_its_stdout_one_line_at_a_time()
    {
        using var process = new SystemProcessLauncher().Launch(Cmd, "/d /s /c echo {\"id\":1}", Path.GetTempPath());
        var line = await process.ReadLineAsync(TimeSpan.FromSeconds(10));
        Assert.StartsWith("{\"id\":1}", line);
    }

    [Fact(DisplayName = "Lines sent to a process come back on its stdout, others skipped")]
    public async Task lines_sent_to_a_process_come_back_on_its_stdout_others_skipped()
    {
        // findstr holds its output until its input ends, so the read is done
        // after the send: the lines prove the round trip, the filter the
        // skipping.
        using var process = new SystemProcessLauncher().Launch(
            Cmd, "/d /s /c findstr important", Path.GetTempPath());
        process.Send("noise");
        process.Send("this line is important");
        process.Send("more noise");
        process.Terminate();

        var found = await LineProcessSeam.FirstLineAsync(process, 10,
            line => line.Contains("important"));
        Assert.Equal("this line is important", found);
    }

    [Fact(DisplayName = "A silent process times out rather than hanging the read")]
    public async Task a_silent_process_times_out_rather_than_hanging_the_read()
    {
        using var process = new SystemProcessLauncher().Launch(
            Cmd, "/d /s /c ping -n 61 -w 1000 127.0.0.1 > nul", Path.GetTempPath());
        await Assert.ThrowsAsync<TimeoutException>(() => process.ReadLineAsync(TimeSpan.FromSeconds(2)));
        process.Terminate();
    }

    [Fact(DisplayName = "A terminated process ends its lines, and a later read says so")]
    public async Task a_terminated_process_ends_its_lines_and_a_later_read_says_so()
    {
        using var process = new SystemProcessLauncher().Launch(
            Cmd, "/d /s /c ping -n 61 -w 1000 127.0.0.1 > nul", Path.GetTempPath());
        process.Terminate();
        // The read completes with no line: the process is gone, not silent.
        Assert.Null(await process.ReadLineAsync(TimeSpan.FromSeconds(10)));
    }

    [Fact(DisplayName = "A read that times out does not lose the line that follows it")]
    public async Task a_read_that_times_out_does_not_lose_the_line_that_follows_it()
    {
        using var process = new SystemProcessLauncher().Launch(
            Cmd, "/d /s /c ping -n 4 -w 1000 127.0.0.1 > nul & echo {\"id\":2}", Path.GetTempPath());
        // The answer is seconds away; the first read gives up first.
        await Assert.ThrowsAsync<TimeoutException>(() => process.ReadLineAsync(TimeSpan.FromMilliseconds(200)));
        // The pending read is reused, so the answer is not swallowed.
        var line = await process.ReadLineAsync(TimeSpan.FromSeconds(10));
        Assert.StartsWith("{\"id\":2}", line);
    }
}
