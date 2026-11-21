//
//  ClaudeQuotaTests.cs
//  Burnline (Windows port)
//
//  Copyright (C) 2026 Challapalli Harshavardhan Reddy
//  Licensed under the GNU Affero General Public License v3. See LICENSE and NOTICE.
//

using System.Text;
using System.Text.Json;
using BurnlineCore.Providers;
using BurnlineCore.Quota;
using BurnlineProviders.Quota;
using BurnlineProviders.Reading;
using Xunit;

namespace BurnlineProvidersTests.Quota;

public sealed class ClaudeQuotaTests : IDisposable
{
    private readonly TestDirectory scratch = new();

    public void Dispose() => scratch.Dispose();

    private const long T0 = 1_795_000_000;

    private static ClaudeLimits Limits(string json) =>
        JsonSerializer.Deserialize(json, ClaudeQuotaJsonContext.Default.ClaudeLimits)!;

    [Fact(DisplayName = "Claude's windows read from the usage answer, named and model-scoped")]
    public void claudes_windows_read_from_the_usage_answer_named_and_model_scoped()
    {
        var limits = Limits("""
            {
              "five_hour": { "utilization": 42.5, "resets_at": "2026-11-22T05:00:00Z" },
              "seven_day": { "utilization": 61.0, "resets_at": "2026-11-25T00:00:00Z" },
              "seven_day_opus": { "utilization": 10 },
              "model_scoped": [ { "display_name": "My Model!", "utilization": 3 } ],
              "extra_usage": { "is_enabled": true, "monthly_limit": 100, "used_credits": 40 }
            }
            """);
        var windows = limits.Windows();

        Assert.Equal(5, windows.Count);
        Assert.Equal("five_hour", windows[0].Key);
        Assert.Equal(42.5, windows[0].PercentUsed);
        Assert.Equal(JsonLines.Timestamp("2026-11-22T05:00:00Z"), windows[0].ResetAtSeconds);
        Assert.Equal(ClaudeLimits.FiveHourSeconds, windows[0].WindowSeconds);
        Assert.Equal("seven_day", windows[1].Key);
        Assert.Equal("Weekly · Opus", windows[2].Name);
        // A display name becomes a key of letters and digits.
        Assert.Equal("seven_day_my_model", windows[3].Key);
        Assert.Equal("Weekly · My Model!", windows[3].Name);
        // Extra usage is credits over the monthly limit.
        Assert.Equal("extra_usage", windows[4].Key);
        Assert.Equal(40, windows[4].PercentUsed);
    }

    [Fact(DisplayName = "A model's window that repeats a named one loses to the named one")]
    public void a_models_window_that_repeats_a_named_one_loses_to_the_named_one()
    {
        var limits = Limits("""
            {
              "seven_day_sonnet": { "utilization": 12 },
              "model_scoped": [ { "display_name": "Sonnet", "utilization": 15 } ]
            }
            """);
        var only = Assert.Single(limits.Windows());
        Assert.Equal("seven_day_sonnet", only.Key);
        Assert.Equal(12, only.PercentUsed);
    }

    [Fact(DisplayName = "Extra usage turned off, or without figures, is no window")]
    public void extra_usage_turned_off_or_without_figures_is_no_window()
    {
        var disabled = Limits("""{ "extra_usage": { "is_enabled": false, "monthly_limit": 100, "used_credits": 40 } }""");
        Assert.Empty(disabled.Windows());

        var withoutFigures = Limits("""{ "extra_usage": { "is_enabled": true, "monthly_limit": 0, "used_credits": 40 } }""");
        Assert.Empty(withoutFigures.Windows());
    }

    [Fact(DisplayName = "EC-Q6 a grant's resets are numbered within it, and only while eligible")]
    public void a_grants_resets_are_numbered_within_it_and_only_while_eligible()
    {
        var grants = JsonSerializer.Deserialize(
            """{ "eligible": true, "grants": [ { "id": "grant-9", "resets_left": 3, "ends_at": "2026-12-01T00:00:00Z" } ] }""",
            ClaudeQuotaJsonContext.Default.ClaudeResetGrants)!;
        var resets = grants.Resets(T0);

        Assert.Equal(3, resets.Count);
        Assert.All(resets, reset =>
        {
            Assert.Equal(ProviderKeys.ClaudeCode, reset.Provider);
            Assert.Equal(BankedResetStatus.Held, reset.Status);
            Assert.Equal("claude", reset.AppliesToQuotaKey);
            Assert.Equal(JsonLines.Timestamp("2026-12-01T00:00:00Z"), reset.ExpiresAtSeconds);
        });
        Assert.Equal(["grant-9#1", "grant-9#2", "grant-9#3"], resets.Select(reset => reset.SourceResetId).ToList());

        var ineligible = JsonSerializer.Deserialize("""{ "eligible": false, "grants": [ { "id": "g", "resets_left": 2 } ] }""",
            ClaudeQuotaJsonContext.Default.ClaudeResetGrants)!;
        Assert.Empty(ineligible.Resets(T0));
    }

    // MARK: The usage endpoint

    private sealed class FakeTransport : IHttpTransport
    {
        public List<(Uri Url, IReadOnlyDictionary<string, string> Headers)> Requests { get; } = new();
        public Func<(byte[] Body, int Status)> Respond { get; set; } =
            () => (Array.Empty<byte>(), 200);

        public Task<(byte[], int)> SendAsync(Uri url, IReadOnlyDictionary<string, string> headers)
        {
            Requests.Add((url, headers));
            return Task.FromResult(Respond());
        }
    }

    private sealed class FakeCredentials(string token = "token-1", string? plan = null)
        : IClaudeCredentialSource
    {
        public ClaudeLogin Login(long at) => new(new SecretString(token), plan);
    }

    private static ClaudeUsageEndpointReader Reader(
        IClaudeCredentialSource credentials, IHttpTransport transport) =>
        new(credentials, transport, new FixedClock(T0));

    private sealed class FixedClock(long at) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => DateTimeOffset.FromUnixTimeSeconds(at);
    }

    [Fact(DisplayName = "The endpoint is asked with the login's token, and its answer carries the windows")]
    public async Task the_endpoint_is_asked_with_the_logins_token_and_its_answer_carries_the_windows()
    {
        byte[] answer = Encoding.UTF8.GetBytes("""
            {
              "five_hour": { "utilization": 80 },
              "cedar_ember": { "eligible": true, "grants": [ { "id": "grant-1", "resets_left": 1, "ends_at": "2026-12-01T00:00:00Z" } ] }
            }
            """);
        var transport = new FakeTransport { Respond = () => (answer, 200) };
        var reader = Reader(new FakeCredentials(token: "token-1", plan: "max"), transport);

        var reading = await reader.ReadAsync();

        var (url, headers) = Assert.Single(transport.Requests);
        Assert.Equal(ClaudeUsageEndpointReader.Endpoint, url);
        Assert.Equal("Bearer token-1", headers["Authorization"]);
        Assert.Equal("oauth-2025-04-20", headers["anthropic-beta"]);
        Assert.Equal(ClaudeUsageEndpointReader.UserAgent, headers["User-Agent"]);

        Assert.Equal(ProviderKeys.ClaudeCode, reading.Provider);
        Assert.Equal(ClaudeUsageEndpointReader.Source, reading.Source);
        Assert.Equal("max", reading.Plan); // the endpoint does not report the plan; the login names it
        var only = Assert.Single(reading.Windows);
        Assert.Equal("five_hour", only.Key);
        Assert.Equal(80, only.PercentUsed);
        Assert.Equal(QuotaStatus.Warning, QuotaColumns.ForPercent(only.PercentUsed));
        var reset = Assert.Single(reading.BankedResets!);
        Assert.Equal("grant-1#1", reset.SourceResetId);
    }

    [Fact(DisplayName = "A missing cedar_ember block means none were reported, not none are held")]
    public async Task a_missing_cedar_ember_block_means_none_were_reported_not_none_are_held()
    {
        byte[] answer = Encoding.UTF8.GetBytes("""{ "five_hour": { "utilization": 5 } }""");
        var transport = new FakeTransport { Respond = () => (answer, 200) };
        var reading = await Reader(new FakeCredentials(), transport).ReadAsync();
        Assert.Null(reading.BankedResets);
    }

    [Fact(DisplayName = "EC-Q4 an expired login is reported as expired, an unreachable service as unreachable")]
    public async Task an_expired_login_is_reported_as_expired_an_unreachable_service_as_unreachable()
    {
        var expired = new FakeTransport { Respond = () => (Array.Empty<byte>(), 401) };
        var failure = await Assert.ThrowsAsync<QuotaReadException>(
            () => Reader(new FakeCredentials(), expired).ReadAsync());
        Assert.Equal(QuotaReadErrorKind.CredentialExpired, failure.Error.Kind);

        var throttled = new FakeTransport { Respond = () => (Array.Empty<byte>(), 429) };
        var throttledFailure = await Assert.ThrowsAsync<QuotaReadException>(
            () => Reader(new FakeCredentials(), throttled).ReadAsync());
        Assert.Equal(QuotaReadErrorKind.RateLimited, throttledFailure.Error.Kind);

        var failed = new FakeTransport { Respond = () => (Array.Empty<byte>(), 503) };
        var failedFailure = await Assert.ThrowsAsync<QuotaReadException>(
            () => Reader(new FakeCredentials(), failed).ReadAsync());
        Assert.Equal("Could not reach the provider: claude.ai answered 503.", failedFailure.Error.Reason);
    }

    [Fact(DisplayName = "An answer that is not the shape Burnline knows is malformed, and no limits is unsupported")]
    public async Task an_answer_that_is_not_the_shape_burnline_knows_is_malformed_and_no_limits_is_unsupported()
    {
        var broken = new FakeTransport { Respond = () => ("not json"u8.ToArray(), 200) };
        var malformed = await Assert.ThrowsAsync<QuotaReadException>(
            () => Reader(new FakeCredentials(), broken).ReadAsync());
        Assert.Equal("The provider's answer was not understood: usage.", malformed.Error.Reason);

        var empty = new FakeTransport { Respond = () => ("{}"u8.ToArray(), 200) };
        var unsupported = await Assert.ThrowsAsync<QuotaReadException>(
            () => Reader(new FakeCredentials(), empty).ReadAsync());
        Assert.Equal(QuotaReadErrorKind.Unsupported, unsupported.Error.Kind);
    }

    // MARK: The stored login

    private string WriteCredentials(string json)
    {
        var home = Path.Combine(scratch.Root, "claude-home");
        Directory.CreateDirectory(home);
        var path = Path.Combine(home, ".credentials.json");
        File.WriteAllText(path, json);
        return path;
    }

    private FileClaudeCredentials CredentialsAt(string home) =>
        new([Path.Combine(home, ".credentials.json")]);

    [Fact(DisplayName = "The login file is read at the moment of use, and says which plan it belongs to")]
    public async Task the_login_file_is_read_at_the_moment_of_use_and_says_which_plan_it_belongs_to()
    {
        WriteCredentials("""
            { "claudeAiOauth": { "accessToken": "token-9", "expiresAt": 99999999999999, "subscriptionType": "max" } }
            """);
        var credentials = CredentialsAt(Path.Combine(scratch.Root, "claude-home"));

        var login = credentials.Login(T0);
        Assert.Equal("token-9", login.Token.Value);
        Assert.Equal("max", login.Plan);
        Assert.Equal("«not shown»", login.Token.ToString());
    }

    [Fact(DisplayName = "EC-Q4 an expired stored login says so, and a missing or empty one is not signed in")]
    public async Task an_expired_stored_login_says_so_and_a_missing_or_empty_one_is_not_signed_in()
    {
        WriteCredentials("""
            { "claudeAiOauth": { "accessToken": "token-9", "expiresAt": 1795000000000, "subscriptionType": "max" } }
            """);
        var credentials = CredentialsAt(Path.Combine(scratch.Root, "claude-home"));
        var expired = Assert.Throws<QuotaReadException>(() => credentials.Login(T0 + 1));
        Assert.Equal(QuotaReadErrorKind.CredentialExpired, expired.Error.Kind);
        Assert.Equal("The login has expired. Using the tool again renews it.", expired.Error.Reason);

        WriteCredentials("""{ "claudeAiOauth": {} }""");
        var empty = Assert.Throws<QuotaReadException>(() => credentials.Login(T0));
        Assert.Equal("Claude Code is not signed in with a Claude account.", empty.Error.Reason);

        var missing = new FileClaudeCredentials([Path.Combine(scratch.Root, "nowhere", ".credentials.json")]);
        var absent = Assert.Throws<QuotaReadException>(() => missing.Login(T0));
        Assert.Equal("Claude Code is not signed in.", absent.Error.Reason);

        WriteCredentials("not json");
        var unreadable = Assert.Throws<QuotaReadException>(() => credentials.Login(T0));
        Assert.Equal("The provider's answer was not understood: Claude Code's stored login.", unreadable.Error.Reason);
    }

    // MARK: Claude Code's get_usage

    private sealed class ScriptedProcess : ILineProcess
    {
        private readonly Queue<string?> output;
        public List<string> Sent { get; } = new();

        public ScriptedProcess(params string?[] output) => this.output = new Queue<string?>(output);

        public void Send(string line) => Sent.Add(line);

        public Task<string?> ReadLineAsync(TimeSpan timeout) =>
            Task.FromResult(output.Count > 0 ? output.Dequeue() : null);

        public void Terminate() { }
        public void Dispose() { }
    }

    private sealed class FakeLauncher : IProcessLauncher
    {
        public Func<string, ILineProcess> Respond { get; set; } =
            _ => throw new InvalidOperationException("no script for this launch");

        public ILineProcess Launch(string executablePath, string arguments, string workingDirectory) =>
            Respond(arguments);
    }

    private ClaudeCodeUsageReader UsageReaderFor(ILineProcess process)
    {
        File.WriteAllText(Path.Combine(scratch.Root, "claude.exe"), "");
        var launcher = new FakeLauncher { Respond = _ => process };
        return new ClaudeCodeUsageReader(launcher,
            new ExecutableLocator(new Dictionary<string, string?>(), [],
                extraCandidates: [Path.Combine(scratch.Root, "claude.exe")]),
            new FixedClock(T0), Path.GetTempPath(), timeoutSeconds: 20);
    }

    private static string ControlResponse(string id, string inner) =>
        "{\"type\":\"control_response\",\"request_id\":\"" + id + "\"" +
        ",\"response\":{\"subtype\":\"success\",\"response\":" + inner + "}}";

    [Fact(DisplayName = "Claude Code is asked one control request, and its answer reads as windows")]
    public async Task claude_code_is_asked_one_control_request_and_its_answer_reads_as_windows()
    {
        var usage = ControlResponse("burnline-usage",
            """{ "rate_limits_available": true, "subscription_type": "pro", "rate_limits": { "five_hour": { "utilization": 66 } } }""");
        var initialize = ControlResponse("burnline-init", "{}");
        var process = new ScriptedProcess(initialize, usage);
        var reader = UsageReaderFor(process);

        var reading = await reader.ReadAsync();

        Assert.Equal(2, process.Sent.Count);
        using var request = JsonDocument.Parse(process.Sent[1]);
        Assert.Equal("control_request", request.RootElement.GetProperty("type").GetString());
        Assert.Equal("get_usage", request.RootElement.GetProperty("request").GetProperty("subtype").GetString());

        Assert.Equal(ClaudeCodeUsageReader.Source, reading.Source);
        Assert.Equal("pro", reading.Plan);
        var only = Assert.Single(reading.Windows);
        Assert.Equal("five_hour", only.Key);
        Assert.Equal(66, only.PercentUsed);
        // get_usage cannot see banked resets.
        Assert.Null(reading.BankedResets);
    }

    [Fact(DisplayName = "A login with no plan limits says so, and a failed answer is unreachable")]
    public async Task a_login_with_no_plan_limits_says_so_and_a_failed_answer_is_unreachable()
    {
        var withoutLimits = new ScriptedProcess(
            ControlResponse("burnline-init", "{}"),
            ControlResponse("burnline-usage", """{ "rate_limits_available": false }"""));
        var failure = await Assert.ThrowsAsync<QuotaReadException>(async () => await UsageReaderFor(withoutLimits).ReadAsync());
        Assert.Equal(QuotaReadErrorKind.Unsupported, failure.Error.Kind);
        Assert.Equal("This Claude Code login has no plan limits, as with an API key.", failure.Error.Reason);

        var failed = new ScriptedProcess(
            ControlResponse("burnline-init", "{}"),
            "{\"type\":\"control_response\",\"subtype\":\"error\",\"request_id\":\"burnline-usage\",\"response\":{}}");
        var unreachable = await Assert.ThrowsAsync<QuotaReadException>(async () => await UsageReaderFor(failed).ReadAsync());
        Assert.Equal("Could not reach the provider: Claude Code could not read usage.", unreachable.Error.Reason);

        var closing = new ScriptedProcess();
        var closed = await Assert.ThrowsAsync<QuotaReadException>(async () => await UsageReaderFor(closing).ReadAsync());
        Assert.Equal("Could not reach the provider: Claude Code closed before answering.", closed.Error.Reason);
    }

    [Fact(DisplayName = "The tool missing is not-installed")]
    public async Task the_tool_missing_is_not_installed()
    {
        var reader = new ClaudeCodeUsageReader(new FakeLauncher(),
            new ExecutableLocator(new Dictionary<string, string?>(), []),
            new FixedClock(T0), Path.GetTempPath(), 20);
        var failure = await Assert.ThrowsAsync<QuotaReadException>(() => reader.ReadAsync());
        Assert.Equal(QuotaReadErrorKind.NotInstalled, failure.Error.Kind);
        Assert.Equal("Claude Code is not installed.", failure.Error.Reason);
    }
}
