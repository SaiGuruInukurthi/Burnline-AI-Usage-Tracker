//
//  WslQuotaTests.cs
//  Burnline (Windows port)
//
//  Copyright (C) 2026 Challapalli Harshavardhan Reddy
//  Licensed under the GNU Affero General Public License v3. See LICENSE and NOTICE.
//

using System.Text;
using BurnlineCore.Quota;
using BurnlineProviders.Quota;
using BurnlineProviders.Wsl;
using Xunit;

namespace BurnlineProvidersTests.Wsl;

public sealed class WslQuotaTests
{
    private const long T0 = 1_795_000_000;

    [Fact(DisplayName = "The app-server is asked through wsl.exe, for the chosen distribution")]
    public async Task the_app_server_is_asked_through_wsl_exe_for_the_chosen_distribution()
    {
        string limits = """
            "rateLimits": { "limitId": "codex", "planType": "paid",
              "primary": { "usedPercent": 40, "windowDurationMins": 300, "resetsAt": 1795012300 },
              "secondary": { "usedPercent": 60, "windowDurationMins": 10080, "resetsAt": 1795500000 } }
            """;
        var process = new ScriptedProcess(
            Encoding.UTF8.GetString(ResultJson(1, "")),
            """{"method":"account/updated","params":{"planType":"paid"}}""",
            Encoding.UTF8.GetString(ResultJson(2, limits)));
        var launcher = new FakeLauncher { Respond = _ => process };
        var reader = WslQuota.CodexAppServer("Ubuntu", launcher, new FixedClock(T0), timeoutSeconds: 15);

        var reading = await reader.ReadAsync();

        Assert.Equal([$@"{WslExeDistroSource.WslExecutable} -d Ubuntu codex app-server"], launcher.Launched);
        Assert.Equal(["five_hour", "weekly"], reading.Windows.Select(window => window.Key).ToList());
        Assert.Equal(40, reading.Windows[0].PercentUsed);
    }

    [Fact(DisplayName = "A distribution name with a space is quoted once")]
    public async Task a_distribution_name_with_a_space_is_quoted_once()
    {
        // A name with a space must be quoted for wsl.exe's command line, and
        // a launch that fails names the distribution, not plain Codex.
        var launcher = new FakeLauncher();
        var reader = WslQuota.CodexAppServer("My Distro", launcher, new FixedClock(T0), timeoutSeconds: 15);

        var failure = await Assert.ThrowsAsync<QuotaReadException>(() => reader.ReadAsync());

        Assert.Equal([$@"{WslExeDistroSource.WslExecutable} -d ""My Distro"" codex app-server"], launcher.Launched);
        Assert.Equal(QuotaReadErrorKind.NotInstalled, failure.Error.Kind);
        Assert.Equal("Codex in My Distro is not installed.", failure.Error.Reason);
    }

    [Fact(DisplayName = "Claude's login inside a distribution is spelled where that distribution keeps it")]
    public void claudes_login_inside_a_distribution_is_spelled_where_that_distribution_keeps_it()
    {
        Assert.Equal(@"\\wsl.localhost\Ubuntu\home\alice\.claude\.credentials.json",
                     WslQuota.ClaudeCredentialsFile("Ubuntu", "/home/alice"));
        Assert.Equal(@"\\wsl.localhost\Ubuntu\root\.claude\.credentials.json",
                     WslQuota.ClaudeCredentialsFile("Ubuntu", "/root"));
    }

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
}
