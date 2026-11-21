//
//  CodexQuotaTests.cs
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
using Xunit;

namespace BurnlineProvidersTests.Quota;

public sealed class CodexQuotaTests : IDisposable
{
    private readonly TestDirectory scratch = new();

    public void Dispose() => scratch.Dispose();

    private const long T0 = 1_795_000_000;

    // MARK: Window classification

    [Fact(DisplayName = "A free plan's primary window is the monthly one")]
    public void a_free_plans_primary_window_is_the_monthly_one()
    {
        var limits = new CodexLimits("codex", null, "free",
            new CodexLimitWindow(42.5, T0 + 100_000, WindowMinutes: null), null, null, null);
        var windows = limits.Windows(T0);

        var only = Assert.Single(windows);
        Assert.Equal("monthly", only.Key);
        Assert.Equal("Monthly", only.Name);
        Assert.Equal(42.5, only.PercentUsed);
        Assert.Equal(T0 + 100_000, only.ResetAtSeconds);
        Assert.Equal(CodexLimits.MonthMinutes * 60, only.WindowSeconds);
    }

    [Fact(DisplayName = "A paid primary with no stated length that resets beyond five hours is the weekly window")]
    public void a_paid_primary_with_no_stated_length_that_resets_beyond_five_hours_is_weekly()
    {
        var limits = new CodexLimits("codex", null, "pro",
            new CodexLimitWindow(10, T0 + CodexLimits.FiveHourMinutes * 60 + 60, WindowMinutes: null),
            new CodexLimitWindow(30, T0 + CodexLimits.WeekMinutes * 60, WindowMinutes: null),
            null, null);
        var windows = limits.Windows(T0);

        // Promoted to weekly, the primary reads as the same kind as the
        // secondary: the first stands and one weekly window remains.
        var only = Assert.Single(windows);
        Assert.Equal("weekly", only.Key);
        Assert.Equal(10, only.PercentUsed);
    }

    [Fact(DisplayName = "A window that states five hours is the 5-hour window whatever the reset says")]
    public void a_window_that_states_five_hours_is_the_five_hour_window_whatever_the_reset_says()
    {
        var limits = new CodexLimits("codex", null, "pro",
            new CodexLimitWindow(10, T0 + CodexLimits.FiveHourMinutes * 60 + 60, WindowMinutes: 300),
            new CodexLimitWindow(30, T0 + CodexLimits.WeekMinutes * 60, WindowMinutes: 10_080),
            null, null);
        var windows = limits.Windows(T0);

        Assert.Equal(["five_hour", "weekly"], windows.Select(window => window.Key).ToList());
    }

    [Fact(DisplayName = "A limit other than the main one is kept apart under its id")]
    public void a_limit_other_than_the_main_one_is_kept_apart_under_its_id()
    {
        var limits = new CodexLimits("gpt-5.2", "GPT-5.2", "pro",
            new CodexLimitWindow(50, T0 + 18_000, WindowMinutes: 300), null, null, null);
        var only = Assert.Single(limits.Windows(T0));

        Assert.Equal("gpt-5.2.five_hour", only.Key);
        Assert.Equal("5-hour · GPT-5.2", only.Name);
    }

    [Fact(DisplayName = "An individual spend limit reports what remains as used")]
    public void an_individual_spend_limit_reports_what_remains_as_used()
    {
        var limits = new CodexLimits("codex", null, "pro", null, null, 25.0, T0 + 500_000);
        var only = Assert.Single(limits.Windows(T0));

        Assert.Equal("monthly_credit", only.Key);
        Assert.Equal(75, only.PercentUsed); // 100 − 25 remaining
        Assert.Equal(T0 + 500_000, only.ResetAtSeconds);
        Assert.Null(only.WindowSeconds);
    }

    [Fact(DisplayName = "Percentages beyond the scale are clamped, and unusable windows are dropped")]
    public void percentages_beyond_the_scale_are_clamped_and_unusable_windows_are_dropped()
    {
        var limits = new CodexLimits("codex", null, "free",
            new CodexLimitWindow(150, T0 + 100_000, WindowMinutes: 43_200), null, null, null);
        var only = Assert.Single(limits.Windows(T0));
        Assert.Equal(100, only.PercentUsed);

        var empty = new CodexLimits("codex", null, "free", null, null, null, null);
        Assert.Empty(empty.Windows(T0));
    }

    // MARK: The app-server response

    [Fact(DisplayName = "The app-server answer reads back as windows and banked resets, the codex limit first")]
    public void the_app_server_answer_reads_back_as_windows_and_banked_resets_the_codex_limit_first()
    {
        // The shape the account/rateLimits/read result carries, with
        // invented figures: the multi-limit view plus reset credits.
        byte[] response = Encoding.UTF8.GetBytes("""
            {
              "rateLimits": {
                "limitId": "codex", "limitName": null, "planType": "free",
                "primary": { "usedPercent": 7, "windowDurationMins": 43200, "resetsAt": 1797877030 },
                "secondary": null, "individualLimit": null
              },
              "rateLimitsByLimitId": {
                "codex": {
                  "limitId": "codex", "planType": "free",
                  "primary": { "usedPercent": 7, "windowDurationMins": 43200, "resetsAt": 1797877030 },
                  "secondary": null, "individualLimit": null
                },
                "gpt-5.5": {
                  "limitId": "gpt-5.5", "limitName": "GPT-5.5", "planType": "free",
                  "primary": { "usedPercent": 12, "windowDurationMins": 300, "resetsAt": 1795012300 },
                  "secondary": null, "individualLimit": null
                }
              },
              "rateLimitResetCredits": {
                "availableCount": 3,
                "credits": [
                  { "id": "credit-a", "resetType": "codexRateLimits", "status": "available",
                    "grantedAt": 1793471253, "expiresAt": 1796063253 },
                  { "id": "credit-b", "resetType": "codexRateLimits", "status": "redeemed",
                    "grantedAt": 1793471253, "expiresAt": 1796063253 },
                  { "id": "credit-c", "resetType": "somethingElse", "status": "available",
                    "grantedAt": 1793471253, "expiresAt": 1796063253 }
                ]
              }
            }
            """);
        var reading = CodexAppServerReader.Reading(response, T0);

        Assert.Equal(ProviderKeys.Codex, reading.Provider);
        Assert.Equal(CodexAppServerReader.Source, reading.Source);
        Assert.Equal(QuotaScope.Account, reading.Scope);
        Assert.Equal("free", reading.Plan);
        // The codex limit sorts first, so its windows lead.
        Assert.Equal(["monthly", "gpt-5.5.five_hour"], reading.Windows.Select(window => window.Key).ToList());
        Assert.Equal(7, reading.Windows[0].PercentUsed);
        Assert.Equal("5-hour · GPT-5.5", reading.Windows[1].Name);

        Assert.NotNull(reading.BankedResets);
        var resets = reading.BankedResets!.ToList();
        Assert.Equal(3, resets.Count);
        Assert.All(resets, reset => Assert.Equal(ProviderKeys.Codex, reset.Provider));
        Assert.Equal(BankedResetStatus.Held, resets[0].Status); // available
        Assert.Equal(BankedResetStatus.Consumed, resets[1].Status); // redeemed
        Assert.Equal("codex", resets[0].AppliesToQuotaKey);
        Assert.Null(resets[2].AppliesToQuotaKey); // a type Burnline does not know
        Assert.Equal(T0, resets[0].ObservedAtSeconds);
    }

    [Fact(DisplayName = "The single-limit view still reads, and an account with no limits says so")]
    public void the_single_limit_view_still_reads_and_an_account_with_no_limits_says_so()
    {
        byte[] single = Encoding.UTF8.GetBytes("""
            { "rateLimits": { "limitId": "codex", "planType": "go",
                "primary": { "usedPercent": 0, "windowDurationMins": 43200, "resetsAt": 1797877030 } } }
            """);
        var reading = CodexAppServerReader.Reading(single, T0);
        Assert.Equal("monthly", Assert.Single(reading.Windows).Key);
        Assert.Equal("go", reading.Plan);
        // The single view says nothing about banked resets.
        Assert.Null(reading.BankedResets);

        byte[] empty = Encoding.UTF8.GetBytes("""{ "rateLimits": null }""");
        var failure = Assert.Throws<QuotaReadException>(() => CodexAppServerReader.Reading(empty, T0));
        Assert.Equal("This Codex account reports no usage limits.", failure.Error.Reason);
    }

    [Fact(DisplayName = "An answer in a shape Burnline does not know is refused as malformed")]
    public void an_answer_in_a_shape_burnline_does_not_know_is_refused_as_malformed()
    {
        byte[] broken = "not json at all"u8.ToArray();
        var failure = Assert.Throws<QuotaReadException>(() => CodexAppServerReader.Reading(broken, T0));
        Assert.Equal(QuotaReadErrorKind.Malformed, failure.Error.Kind);
        Assert.Equal("The provider's answer was not understood: rate limits.", failure.Error.Reason);
    }

    [Fact(DisplayName = "An app-server error is matched, never echoed")]
    public void an_app_server_error_is_matched_never_echoed()
    {
        Assert.Equal(QuotaReadErrorKind.CredentialExpired,
            CodexAppServerReader.MapError("request failed: 401 Unauthorized").Kind);
        Assert.Equal(QuotaReadErrorKind.RateLimited, CodexAppServerReader.MapError("HTTP 429").Kind);
        var signedOut = CodexAppServerReader.MapError("user is not logged in");
        Assert.Equal(QuotaReadErrorKind.NotSignedIn, signedOut.Kind);
        Assert.Equal("Codex is not signed in with ChatGPT.", signedOut.Reason);
        Assert.Equal(QuotaReadErrorKind.Unreachable, CodexAppServerReader.MapError("kaboom").Kind);
    }

    // MARK: The app-server conversation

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
        public List<string> Launched { get; } = new();
        public Func<string, ILineProcess> Respond { get; set; } =
            _ => throw new InvalidOperationException("no script for this launch");

        public ILineProcess Launch(string executablePath, string arguments, string workingDirectory)
        {
            Launched.Add($"{executablePath} {arguments}");
            return Respond(arguments);
        }
    }

    private sealed class FixedClock(long at) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => DateTimeOffset.FromUnixTimeSeconds(at);
    }

    private static byte[] ResultJson(int id, string result) =>
        Encoding.UTF8.GetBytes("{\"id\":" + id + ",\"result\":{" + result + "}}");

    private CodexAppServerReader ReaderFor(ILineProcess process)
    {
        // The locator must find codex, so the candidate exists.
        File.WriteAllText(Path.Combine(scratch.Root, "codex.exe"), "");
        var launcher = new FakeLauncher { Respond = _ => process };
        return new CodexAppServerReader(launcher,
            new ExecutableLocator(new Dictionary<string, string?>(), [],
                extraCandidates: [Path.Combine(scratch.Root, "codex.exe")]),
            new FixedClock(T0), Path.GetTempPath(), timeoutSeconds: 15);
    }

    [Fact(DisplayName = "The app-server is asked its limits over the JSON-RPC handshake, notifications skipped")]
    public async Task the_app_server_is_asked_its_limits_over_the_jsonrpc_handshake_notifications_skipped()
    {
        File.WriteAllText(Path.Combine(scratch.Root, "codex.exe"), "");
        string limits = """
            "rateLimits": { "limitId": "codex", "planType": "paid",
              "primary": { "usedPercent": 40, "windowDurationMins": 300, "resetsAt": 1795012300 },
              "secondary": { "usedPercent": 60, "windowDurationMins": 10080, "resetsAt": 1795500000 } }
            """;
        var process = new ScriptedProcess(
            /* answered in order; the notification between them carries no id */
            Encoding.UTF8.GetString(ResultJson(1, "")),
            """{"method":"account/updated","params":{"planType":"paid"}}""",
            Encoding.UTF8.GetString(ResultJson(2, limits)));
        var reader = ReaderFor(process);

        var reading = await reader.ReadAsync();

        // The conversation: initialize, the initialized notice, then the read.
        Assert.Equal(3, process.Sent.Count);
        using var initialize = JsonDocument.Parse(process.Sent[0]);
        Assert.Equal("initialize", initialize.RootElement.GetProperty("method").GetString());
        Assert.Equal("burnline",
            initialize.RootElement.GetProperty("params").GetProperty("clientInfo").GetProperty("name").GetString());
        Assert.Equal("""{"method":"initialized"}""", process.Sent[1]);
        using var read = JsonDocument.Parse(process.Sent[2]);
        Assert.Equal("account/rateLimits/read", read.RootElement.GetProperty("method").GetString());

        Assert.Equal(["five_hour", "weekly"], reading.Windows.Select(window => window.Key).ToList());
        Assert.Equal(40, reading.Windows[0].PercentUsed);
    }

    [Fact(DisplayName = "The tool missing is not-installed; closing early is unreachable")]
    public async Task the_tool_missing_is_not_installed_and_closing_early_is_unreachable()
    {
        var reader = new CodexAppServerReader(new FakeLauncher(),
            new ExecutableLocator(new Dictionary<string, string?>(), []),
            new FixedClock(T0), Path.GetTempPath(), 15);
        var failure = await Assert.ThrowsAsync<QuotaReadException>(() => reader.ReadAsync());
        Assert.Equal(QuotaReadErrorKind.NotInstalled, failure.Error.Kind);
        Assert.Equal("Codex is not installed.", failure.Error.Reason);

        var dying = new ScriptedProcess(); // closes before answering anything
        var closing = ReaderFor(dying);
        var closedFailure = await Assert.ThrowsAsync<QuotaReadException>(() => closing.ReadAsync());
        Assert.Equal("Could not reach the provider: Codex closed before answering.", closedFailure.Error.Reason);
    }

    [Fact(DisplayName = "The app-server's own error is carried as the read's error")]
    public async Task the_app_servers_own_error_is_carried_as_the_reads_error()
    {
        File.WriteAllText(Path.Combine(scratch.Root, "codex.exe"), "");
        var process = new ScriptedProcess(
            Encoding.UTF8.GetString(ResultJson(1, "")),
            """{"id":2,"error":{"message":"401 Unauthorized: login expired"}}""");
        var reader = ReaderFor(process);

        var failure = await Assert.ThrowsAsync<QuotaReadException>(() => reader.ReadAsync());
        Assert.Equal(QuotaReadErrorKind.CredentialExpired, failure.Error.Kind);
    }

    // MARK: Rollout files

    private static string RolloutLine(long at, string plan, double used, long resetsAt, long minutes, string? limitId = null)
    {
        string stamp = DateTimeOffset.UnixEpoch.AddSeconds(at).UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ssZ");
        string id = limitId is null ? "null" : $"\"{limitId}\"";
        string percent = used.ToString(System.Globalization.CultureInfo.InvariantCulture);
        return "{\"timestamp\":\"" + stamp + "\"" +
            ",\"payload\":{\"type\":\"token_count\",\"rate_limits\":{\"limit_id\":" + id +
            ",\"plan_type\":\"" + plan + "\"" +
            ",\"primary\":{\"used_percent\":" + percent +
            ",\"resets_at\":" + resetsAt.ToString(System.Globalization.CultureInfo.InvariantCulture) +
            ",\"window_minutes\":" + minutes.ToString(System.Globalization.CultureInfo.InvariantCulture) + "}}}}";
    }
    private string WriteRollout(string name, params string[] lines)
    {
        var day = Path.Combine(scratch.Root, "sessions", "2026", "11", "21");
        Directory.CreateDirectory(day);
        var file = Path.Combine(day, name);
        File.WriteAllLines(file, lines);
        return file;
    }

    [Fact(DisplayName = "The newest rollout's last token count carries the limits, snake case and all")]
    public void the_newest_rollouts_last_token_count_carries_the_limits_snake_case_and_all()
    {
        var file = WriteRollout("rollout-a.jsonl",
            RolloutLine(T0 - 600, "paid", 30, T0 + 17_400, 300),
            RolloutLine(T0 - 60, "paid", 45, T0 + 17_940, 300));

        var reading = CodexRolloutQuotaReader.LatestReading(file);
        Assert.NotNull(reading);
        Assert.Equal(CodexRolloutQuotaReader.Source, reading!.Source);
        Assert.Equal("paid", reading.Plan);
        var only = Assert.Single(reading.Windows);
        Assert.Equal("five_hour", only.Key);
        Assert.Equal(45, only.PercentUsed);
        Assert.Equal(T0 + 17_940, only.ResetAtSeconds);
        Assert.Equal(300 * 60, only.WindowSeconds);
        // The fallback cannot see banked resets.
        Assert.Null(reading.BankedResets);
    }

    [Fact(DisplayName = "A rollout's limits for another limit id are not the main window")]
    public void a_rollouts_limits_for_another_limit_id_are_not_the_main_window()
    {
        var file = WriteRollout("rollout-a.jsonl", RolloutLine(T0, "paid", 30, T0 + 18_000, 300, limitId: "gpt-5.5"));
        Assert.Null(CodexRolloutQuotaReader.LatestReading(file));
    }

    [Fact(DisplayName = "EC-I12 a compressed rollout is searched like a plain one")]
    public void a_compressed_rollout_is_searched_like_a_plain_one()
    {
        var day = Path.Combine(scratch.Root, "sessions", "2026", "11", "21");
        Directory.CreateDirectory(day);
        var plain = Path.Combine(day, "rollout-a.jsonl.zst");
        using (var output = File.Create(plain))
        using (var compressor = new ZstdSharp.CompressionStream(output))
            compressor.Write(Encoding.UTF8.GetBytes(RolloutLine(T0, "paid", 55, T0 + 18_000, 300) + "\n"));

        var files = CodexRolloutQuotaReader.NewestRollouts([Path.Combine(scratch.Root, "sessions")]);
        Assert.Equal(plain, Assert.Single(files));
        var reading = CodexRolloutQuotaReader.LatestReading(plain);
        Assert.NotNull(reading);
        Assert.Equal(55, Assert.Single(reading!.Windows).PercentUsed);
    }

    [Fact(DisplayName = "Rollouts are searched newest first, and none found says not-installed")]
    public async Task rollouts_are_searched_newest_first_and_none_found_says_not_installed()
    {
        var first = WriteRollout("rollout-first.jsonl", RolloutLine(T0 - 90, "paid", 10, T0 + 18_000, 300));
        var second = WriteRollout("rollout-second.jsonl", RolloutLine(T0 - 30, "paid", 20, T0 + 18_000, 300));
        File.SetLastWriteTimeUtc(first, DateTime.UtcNow.AddHours(-1));

        var reader = new CodexRolloutQuotaReader([Path.Combine(scratch.Root, "sessions")]);
        var reading = await reader.ReadAsync();
        Assert.Equal(20, Assert.Single(reading.Windows).PercentUsed);

        var empty = new CodexRolloutQuotaReader([Path.Combine(scratch.Root, "nowhere")]);
        var failure = await Assert.ThrowsAsync<QuotaReadException>(() => empty.ReadAsync());
        Assert.Equal(QuotaReadErrorKind.NotInstalled, failure.Error.Kind);
    }

    [Fact(DisplayName = "Rollouts without any limits say so as unreachable, not as no limits")]
    public async Task rollouts_without_any_limits_say_so_as_unreachable_not_as_no_limits()
    {
        var file = WriteRollout("rollout-empty.jsonl", """{"timestamp":"2026-11-21T10:00:00Z","payload":{"type":"turn_context"}}""");
        var reader = new CodexRolloutQuotaReader([Path.GetDirectoryName(Path.GetDirectoryName(Path.GetDirectoryName(file)))!]);

        var failure = await Assert.ThrowsAsync<QuotaReadException>(() => reader.ReadAsync());
        Assert.Equal(QuotaReadErrorKind.Unreachable, failure.Error.Kind);
        Assert.Equal("Could not reach the provider: no recent Codex session reports its limits.",
            failure.Error.Reason);
    }
}
