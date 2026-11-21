//
//  ClaudeQuota.cs
//  Burnline (Windows port)
//
//  Copyright (C) 2026 Challapalli Harshavardhan Reddy
//  Licensed under the GNU Affero General Public License v3. See LICENSE and NOTICE.
//

using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using BurnlineCore.Providers;
using BurnlineCore.Quota;
using BurnlineProviders.Reading;

namespace BurnlineProviders.Quota;

/// <summary>
/// Claude's plan limits as both of its sources describe them: the claude.ai
/// usage endpoint, and Claude Code's get_usage, which relays the same
/// endpoint. Percentages are 0 to 100; reset times ISO 8601.
/// </summary>
internal sealed class ClaudeLimits
{
    [JsonPropertyName("five_hour")]
    public ClaudeWindow? FiveHour { get; set; }

    [JsonPropertyName("seven_day")]
    public ClaudeWindow? SevenDay { get; set; }

    [JsonPropertyName("seven_day_opus")]
    public ClaudeWindow? SevenDayOpus { get; set; }

    [JsonPropertyName("seven_day_sonnet")]
    public ClaudeWindow? SevenDaySonnet { get; set; }

    [JsonPropertyName("seven_day_oauth_apps")]
    public ClaudeWindow? SevenDayOAuthApps { get; set; }

    [JsonPropertyName("model_scoped")]
    public List<ClaudeScopedWindow>? ModelScoped { get; set; }

    [JsonPropertyName("extra_usage")]
    public ClaudeExtraUsage? ExtraUsage { get; set; }

    public const long FiveHourSeconds = 5 * 3_600;
    public const long WeekSeconds = 7 * 86_400;

    public IReadOnlyList<QuotaWindowReading> Windows()
    {
        var windows = new List<QuotaWindowReading>();
        void Add(ClaudeWindow? window, string key, string name, long? seconds)
        {
            if (window?.Utilization is not double percent || !double.IsFinite(percent)) return;
            windows.Add(new QuotaWindowReading(
                key, name, Clamped(percent),
                JsonLines.Timestamp(window.ResetsAt), seconds));
        }
        Add(FiveHour, "five_hour", "5-hour", FiveHourSeconds);
        Add(SevenDay, "seven_day", "Weekly", WeekSeconds);
        Add(SevenDayOpus, "seven_day_opus", "Weekly · Opus", WeekSeconds);
        Add(SevenDaySonnet, "seven_day_sonnet", "Weekly · Sonnet", WeekSeconds);
        Add(SevenDayOAuthApps, "seven_day_oauth_apps", "Weekly · connected apps", WeekSeconds);
        foreach (var scoped in ModelScoped ?? [])
        {
            Add(new ClaudeWindow { Utilization = scoped.Utilization, ResetsAt = scoped.ResetsAt },
                "seven_day_" + ScopedKey(scoped.DisplayName), $"Weekly · {scoped.DisplayName}", WeekSeconds);
        }
        if (ExtraUsage is { IsEnabled: true } extra)
        {
            double? percent =
                extra.UsedCredits is double used && extra.MonthlyLimit is double limit && limit > 0
                    ? used / limit * 100
                    : extra.Utilization;
            if (percent is double value && double.IsFinite(value))
                windows.Add(new QuotaWindowReading("extra_usage", "Extra usage", Clamped(value), null, null));
        }
        // A model's weekly window can repeat a named one; the named one wins.
        var seen = new HashSet<string>();
        return windows.Where(window => seen.Add(window.Key)).ToList();
    }

    /// <summary>A display name as a key: letters and digits, runs joined by underscores.</summary>
    internal static string ScopedKey(string displayName)
    {
        var key = new StringBuilder();
        bool run = false;
        foreach (var character in displayName.ToLowerInvariant())
        {
            if (char.IsLetterOrDigit(character))
            {
                key.Append(character);
                run = true;
            }
            else if (run)
            {
                key.Append('_');
                run = false;
            }
        }
        if (run) return key.ToString();
        return key.Length > 0 ? key.ToString(0, key.Length - 1) : "";
    }

    internal static double Clamped(double percent) => Math.Min(Math.Max(percent, 0), 100);
}

internal sealed class ClaudeWindow
{
    public double? Utilization { get; set; }

    [JsonPropertyName("resets_at")]
    public string? ResetsAt { get; set; }
}

internal sealed class ClaudeScopedWindow
{
    [JsonPropertyName("display_name")]
    public string DisplayName { get; set; } = "";

    public double? Utilization { get; set; }

    [JsonPropertyName("resets_at")]
    public string? ResetsAt { get; set; }
}

internal sealed class ClaudeExtraUsage
{
    [JsonPropertyName("is_enabled")]
    public bool? IsEnabled { get; set; }

    [JsonPropertyName("monthly_limit")]
    public double? MonthlyLimit { get; set; }

    [JsonPropertyName("used_credits")]
    public double? UsedCredits { get; set; }

    public double? Utilization { get; set; }
}

/// <summary>
/// Claude's banked resets: grants, each holding some number of resets to
/// use before it ends.
/// </summary>
internal sealed class ClaudeResetGrants
{
    public bool Eligible { get; set; }
    public List<ClaudeResetGrant>? Grants { get; set; }

    /// <summary>
    /// One BankedReset per reset a grant holds, numbered within it, so a
    /// count that falls leaves the missing ones to the ledger's rules. A
    /// grant clears Claude's windows rather than one of them, recorded as
    /// claude.
    /// </summary>
    public IReadOnlyList<BankedReset> Resets(long observedAt)
    {
        if (!Eligible) return [];
        var resets = new List<BankedReset>();
        foreach (var grant in Grants ?? [])
        {
            for (int index = 1; index <= grant.ResetsLeft; index++)
            {
                resets.Add(new BankedReset(
                    ProviderKeys.ClaudeCode, $"{grant.Id}#{index}", AppliesToQuotaKey: "claude",
                    GrantedAtSeconds: null, JsonLines.Timestamp(grant.EndsAt), ConsumedAtSeconds: null,
                    BankedResetStatus.Held, ClaudeUsageEndpointReader.Source, observedAt));
            }
        }
        return resets;
    }
}

internal sealed class ClaudeResetGrant
{
    public string Id { get; set; } = "";

    [JsonPropertyName("resets_left")]
    public int ResetsLeft { get; set; }

    [JsonPropertyName("ends_at")]
    public string? EndsAt { get; set; }
}

internal sealed class ClaudeUsageGrants
{
    [JsonPropertyName("cedar_ember")]
    public ClaudeResetGrants? CedarEmber { get; set; }
}

internal sealed class ClaudeStoredLoginDto
{
    [JsonPropertyName("claudeAiOauth")]
    public ClaudeStoredOAuth? ClaudeAiOauth { get; set; }
}

internal sealed class ClaudeStoredOAuth
{
    [JsonPropertyName("accessToken")]
    public string? AccessToken { get; set; }

    /// <summary>Epoch milliseconds.</summary>
    [JsonPropertyName("expiresAt")]
    public long? ExpiresAt { get; set; }

    [JsonPropertyName("subscriptionType")]
    public string? SubscriptionType { get; set; }
}

[JsonSourceGenerationOptions(PropertyNameCaseInsensitive = true)]
[JsonSerializable(typeof(ClaudeLimits))]
[JsonSerializable(typeof(ClaudeUsageGrants))]
[JsonSerializable(typeof(ClaudeStoredLoginDto))]
[JsonSerializable(typeof(ClaudeCodeUsageResponse))]
internal sealed partial class ClaudeQuotaJsonContext : JsonSerializerContext;

/// <summary>Sends one HTTPS request, so tests can answer without a network.</summary>
public interface IHttpTransport
{
    Task<(byte[] Body, int StatusCode)> SendAsync(Uri url, IReadOnlyDictionary<string, string> headers);
}

/// <summary>
/// A client that keeps nothing: no cookies, no credential store, so a
/// request's Authorization header lives only as long as the request.
/// </summary>
public sealed class EphemeralHttpTransport : IHttpTransport
{
    private static readonly HttpClient Client = new(new HttpClientHandler
    {
        UseCookies = false,
        UseDefaultCredentials = false,
        Credentials = null,
    })
    { Timeout = TimeSpan.FromSeconds(15) };

    public async Task<(byte[], int)> SendAsync(Uri url, IReadOnlyDictionary<string, string> headers)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        foreach (var (name, value) in headers)
            request.Headers.TryAddWithoutValidation(name, value);
        using var response = await Client.SendAsync(request);
        byte[] body = await response.Content.ReadAsByteArrayAsync();
        return (body, (int)response.StatusCode);
    }
}

/// <summary>
/// Reads Claude's limits and banked resets from the claude.ai usage endpoint
/// Claude Code itself uses, with Claude Code's login read at the moment of
/// the request. The only source of Claude's banked resets.
/// </summary>
public sealed class ClaudeUsageEndpointReader : IQuotaReader
{
    public string Provider => ProviderKeys.ClaudeCode;
    public const string Source = "claude_usage_endpoint";
    public static readonly Uri Endpoint =
        new("https://api.anthropic.com/api/oauth/usage?cedar_ember=1&skip_spend=1");
    /// <summary>Burnline names itself rather than posing as Claude Code.</summary>
    public const string UserAgent = "Burnline (+https://github.com/igharsha7/Burnline-AI-Usage-Tracker)";

    private readonly IClaudeCredentialSource credentials;
    private readonly IHttpTransport transport;
    private readonly TimeProvider clock;

    public ClaudeUsageEndpointReader(IClaudeCredentialSource credentials,
                                     IHttpTransport? transport = null, TimeProvider? clock = null)
    {
        this.credentials = credentials;
        this.transport = transport ?? new EphemeralHttpTransport();
        this.clock = clock ?? TimeProvider.System;
    }

    public async Task<QuotaReading> ReadAsync()
    {
        long now = clock.GetUtcNow().ToUnixTimeSeconds();
        (byte[] data, string? plan) = await RawResponseAsync(now);
        return Reading(data, plan, now);
    }

    /// <summary>The response, and the plan named by the login it was read with.</summary>
    private async Task<(byte[] Data, string? Plan)> RawResponseAsync(long now)
    {
        ClaudeLogin login = credentials.Login(now);
        var headers = new Dictionary<string, string>
        {
            ["Authorization"] = $"Bearer {login.Token.Value}",
            ["anthropic-beta"] = "oauth-2025-04-20",
            ["User-Agent"] = UserAgent,
        };
        byte[] data;
        int status;
        try
        {
            (data, status) = await transport.SendAsync(Endpoint, headers);
        }
        catch
        {
            throw new QuotaReadException(QuotaReadError.Unreachable("claude.ai did not answer"));
        }
        return status switch
        {
            200 => (data, login.Plan),
            401 or 403 => throw new QuotaReadException(QuotaReadError.CredentialExpired()),
            429 => throw new QuotaReadException(QuotaReadError.RateLimited()),
            _ => throw new QuotaReadException(QuotaReadError.Unreachable($"claude.ai answered {status}")),
        };
    }

    internal static QuotaReading Reading(byte[] data, string? plan, long observedAt)
    {
        ClaudeLimits? limits;
        ClaudeUsageGrants? extra;
        try
        {
            limits = JsonSerializer.Deserialize(data, ClaudeQuotaJsonContext.Default.ClaudeLimits);
            extra = JsonSerializer.Deserialize(data, ClaudeQuotaJsonContext.Default.ClaudeUsageGrants);
        }
        catch (JsonException)
        {
            throw new QuotaReadException(QuotaReadError.Malformed("usage"));
        }
        if (limits is null) throw new QuotaReadException(QuotaReadError.Malformed("usage"));
        var windows = limits.Windows();
        if (windows.Count == 0)
            throw new QuotaReadException(QuotaReadError.Unsupported("This Claude account reports no plan limits."));
        // A missing block means none were reported, not that none are held.
        IReadOnlyList<BankedReset>? bankedResets = extra?.CedarEmber is { } grants
            ? grants.Resets(observedAt)
            : null;
        return new QuotaReading(ProviderKeys.ClaudeCode, observedAt, Source, QuotaScope.Account,
            plan, windows, bankedResets);
    }
}

/// <summary>
/// Reads Claude's limits by asking Claude Code itself, which uses its own
/// login and renews it when it has expired. The fallback when the login
/// file cannot be read or the token has expired; it cannot see banked
/// resets.
///
/// Claude Code is started in its stream-json mode with no prompt, tools,
/// hooks, MCP servers or saved session, asked one control request, and
/// stopped. No model turn runs. Anthropic marks get_usage experimental, so
/// this may break with a Claude Code release, and is isolated here for
/// that.
/// </summary>
public sealed class ClaudeCodeUsageReader : IQuotaReader
{
    public string Provider => ProviderKeys.ClaudeCode;
    public const string Source = "claude_code_get_usage";

    public static readonly string[] Arguments =
    [
        "-p", "--input-format", "stream-json", "--output-format", "stream-json", "--verbose",
        "--no-session-persistence", "--setting-sources", "user", "--settings", "{\"disableAllHooks\":true}",
        "--strict-mcp-config", "--mcp-config", "{\"mcpServers\":{}}", "--tools", "",
    ];

    private readonly IProcessLauncher launcher;
    private readonly ExecutableLocator locator;
    private readonly TimeProvider clock;
    private readonly string workingDirectory;
    private readonly double timeoutSeconds;

    public ClaudeCodeUsageReader()
        : this(new SystemProcessLauncher(), new ExecutableLocator(), TimeProvider.System,
              Path.GetTempPath(), timeoutSeconds: 20)
    {
    }

    internal ClaudeCodeUsageReader(IProcessLauncher launcher, ExecutableLocator locator,
                                    TimeProvider clock, string workingDirectory, double timeoutSeconds)
    {
        this.launcher = launcher;
        this.locator = locator;
        this.clock = clock;
        this.workingDirectory = workingDirectory;
        this.timeoutSeconds = timeoutSeconds;
    }

    public async Task<QuotaReading> ReadAsync()
    {
        byte[] response = await RawResponseAsync();
        return Reading(response, clock.GetUtcNow().ToUnixTimeSeconds());
    }

    internal async Task<byte[]> RawResponseAsync()
    {
        string? claude = locator.Find("claude");
        if (claude is null) throw new QuotaReadException(QuotaReadError.NotInstalled("Claude Code"));
        ILineProcess process;
        try
        {
            process = launcher.Launch(claude, string.Join(' ', Arguments), workingDirectory);
        }
        catch
        {
            throw new QuotaReadException(QuotaReadError.NotInstalled("Claude Code"));
        }
        using (process)
        {
            await RequestAsync(new Dictionary<string, object?> { ["subtype"] = "initialize" }, "burnline-init", process);
            return await RequestAsync(
                new Dictionary<string, object?> { ["subtype"] = "get_usage", ["skip_behaviors"] = true },
                "burnline-usage", process);
        }
    }

    /// <summary>Sends one control request and returns the response of its answer.</summary>
    private async Task<byte[]> RequestAsync(IReadOnlyDictionary<string, object?> body, string id, ILineProcess process)
    {
        try
        {
            string message = JsonSerializer.Serialize(new
            {
                type = "control_request",
                request_id = id,
                request = body,
            });
            process.Send(message);
        }
        catch
        {
            throw new QuotaReadException(QuotaReadError.Unreachable("Claude Code stopped answering"));
        }
        string? line;
        try
        {
            line = await LineProcessSeam.FirstLineAsync(process, timeoutSeconds,
                candidate => candidate.Contains("\"control_response\"") && candidate.Contains(id));
        }
        catch (TimeoutException)
        {
            throw new QuotaReadException(QuotaReadError.Unreachable($"no answer within {(int)timeoutSeconds} seconds"));
        }
        if (line is null)
            throw new QuotaReadException(QuotaReadError.Unreachable("Claude Code closed before answering"));

        using var document = JsonDocument.Parse(line);
        if (!document.RootElement.TryGetProperty("response", out var answer) || answer.ValueKind != JsonValueKind.Object)
            throw new QuotaReadException(QuotaReadError.Unreachable("Claude Code closed before answering"));
        if ((answer.TryGetProperty("subtype", out var subtype) && subtype.ValueKind == JsonValueKind.String
                ? subtype.GetString() : null) != "success")
            throw new QuotaReadException(QuotaReadError.Unreachable("Claude Code could not read usage"));
        JsonElement? inner = answer.TryGetProperty("response", out var payload) && payload.ValueKind == JsonValueKind.Object
            ? payload
            : null;
        if (inner is null) throw new QuotaReadException(QuotaReadError.Malformed("get_usage"));
        return JsonSerializer.SerializeToUtf8Bytes(inner);
    }

    internal static QuotaReading Reading(byte[] data, long observedAt)
    {
        ClaudeCodeUsageResponse? response;
        try
        {
            response = JsonSerializer.Deserialize(data, ClaudeQuotaJsonContext.Default.ClaudeCodeUsageResponse);
        }
        catch (JsonException)
        {
            throw new QuotaReadException(QuotaReadError.Malformed("get_usage"));
        }
        if (response?.RateLimitsAvailable != true || response.RateLimits is null)
            throw new QuotaReadException(
                QuotaReadError.Unsupported("This Claude Code login has no plan limits, as with an API key."));
        var windows = response.RateLimits.Windows();
        if (windows.Count == 0)
            throw new QuotaReadException(QuotaReadError.Unsupported("This Claude account reports no plan limits."));
        return new QuotaReading(ProviderKeys.ClaudeCode, observedAt, Source, QuotaScope.Account,
            response.SubscriptionType, windows, BankedResets: null);
    }
}

internal sealed class ClaudeCodeUsageResponse
{
    [JsonPropertyName("rate_limits_available")]
    public bool? RateLimitsAvailable { get; set; }

    [JsonPropertyName("rate_limits")]
    public ClaudeLimits? RateLimits { get; set; }

    [JsonPropertyName("subscription_type")]
    public string? SubscriptionType { get; set; }
}
