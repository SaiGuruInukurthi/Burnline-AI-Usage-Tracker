//
//  CodexQuota.cs
//  Burnline (Windows port)
//
//  Copyright (C) 2026 Challapalli Harshavardhan Reddy
//  Licensed under the GNU Affero General Public License v3. See LICENSE and NOTICE.
//

using System.Text.Json;
using System.Text.Json.Serialization;
using BurnlineCore.Providers;
using BurnlineCore.Quota;
using BurnlineProviders.Reading;

namespace BurnlineProviders.Quota;

/// <summary>
/// Codex's rate limits as both of its sources describe them: the app-server
/// in camel case, rollout files in snake case.
/// </summary>
internal sealed record CodexLimits(
    string? LimitId,
    string? LimitName,
    string? Plan,
    CodexLimitWindow? Primary,
    CodexLimitWindow? Secondary,
    double? IndividualRemainingPercent,
    long? IndividualResetsAt)
{
    public const long FiveHourMinutes = 5 * 60;
    public const long WeekMinutes = 7 * 24 * 60;
    public const long MonthMinutes = 30 * 24 * 60;

    /// <summary>
    /// The windows, keyed by what they measure. Primary and secondary are
    /// positions, not meanings, so a window's duration decides what it is.
    /// Without one, paid plans use 5-hour and weekly windows and the free
    /// plans a monthly one, but not every paid plan has a 5-hour window:
    /// Pro has only the weekly one, so a primary window that resets more
    /// than five hours after now is taken as weekly. A limit other than the
    /// main codex one, such as a model's own, is kept apart under its id.
    /// </summary>
    public IReadOnlyList<QuotaWindowReading> Windows(long now)
    {
        bool monthlyPlan = Plan == "free" || Plan == "go";
        var positions = new (CodexLimitWindow? Window, long Fallback)[]
        {
            (Primary, monthlyPlan ? MonthMinutes : FiveHourMinutes),
            (Secondary, WeekMinutes),
        };
        string? prefix = LimitId is string id && id != "codex" ? id : null;
        var windows = new List<QuotaWindowReading>();
        foreach (var (window, fallback) in positions)
        {
            if (window is null || !double.IsFinite(window.UsedPercent)) continue;
            long minutes = window.WindowMinutes ?? fallback;
            if (window.WindowMinutes is null && minutes == FiveHourMinutes
                && window.ResetsAt is long resetsAt && resetsAt - now > FiveHourMinutes * 60)
                minutes = WeekMinutes;
            if (minutes <= 0 || minutes > long.MaxValue / 60) continue;
            var (key, name) = Kind(minutes);
            string fullKey = prefix is null ? key : $"{prefix}.{key}";
            // Two windows read as one kind: the first stands.
            if (windows.Any(existing => existing.Key == fullKey)) continue;
            windows.Add(new QuotaWindowReading(
                fullKey,
                LimitName is string limitName ? $"{name} · {limitName}" : prefix is string p ? $"{name} · {p}" : name,
                Clamped(window.UsedPercent),
                window.ResetsAt is long resets && resets > 0 ? resets : null,
                minutes * 60));
        }
        if (IndividualRemainingPercent is double remaining && double.IsFinite(remaining))
        {
            windows.Add(new QuotaWindowReading(
                "monthly_credit", "Monthly credit limit", Clamped(100 - remaining),
                IndividualResetsAt, WindowSeconds: null));
        }
        return windows;
    }

    internal static (string Key, string Name) Kind(long minutes) => minutes switch
    {
        >= MonthMinutes => ("monthly", "Monthly"),
        >= WeekMinutes => ("weekly", "Weekly"),
        FiveHourMinutes => ("five_hour", "5-hour"),
        _ => ($"window_{minutes}m", $"{minutes}-minute"),
    };

    internal static double Clamped(double percent) => Math.Min(Math.Max(percent, 0), 100);
}

/// <summary>
/// How to reach the app-server when the command is not "codex" on this
/// machine: the executable and its whole argument line. WSL uses this to
/// ask the app-server inside a distribution through wsl.exe.
/// </summary>
public sealed record CodexCommand(string Exe, string Args);

/// <summary>
/// Reads Codex's quota by asking its own app-server, which makes the
/// authenticated request with the login Codex keeps. Burnline never sees
/// that login. This is also the only source that reports banked resets.
/// </summary>
public sealed class CodexAppServerReader : IQuotaReader
{
    public string Provider => ProviderKeys.Codex;
    public const string Source = "codex_app_server";

    private readonly IProcessLauncher launcher;
    private readonly ExecutableLocator? locator;
    private readonly Func<CodexCommand>? command;
    private readonly string notInstalledLabel;
    private readonly TimeProvider clock;
    private readonly string workingDirectory;
    private readonly double timeoutSeconds;

    public CodexAppServerReader()
        : this(new SystemProcessLauncher(),
              new ExecutableLocator(extraCandidates: NpmVendorCandidates()),
              TimeProvider.System, Path.GetTempPath(), timeoutSeconds: 15)
    {
    }

    internal CodexAppServerReader(IProcessLauncher launcher, ExecutableLocator? locator,
                                   TimeProvider clock, string workingDirectory, double timeoutSeconds,
                                   Func<CodexCommand>? command = null, string? notInstalledLabel = null)
    {
        this.launcher = launcher;
        this.locator = locator;
        this.command = command;
        this.notInstalledLabel = notInstalledLabel ?? "Codex";
        this.clock = clock;
        this.workingDirectory = workingDirectory;
        this.timeoutSeconds = timeoutSeconds;
    }

    /// <summary>
    /// Where the npm package's platform wrapper keeps the real executable.
    /// The command on PATH is a script shim a child process cannot start
    /// directly, so the vendored binary is the candidate that works.
    /// </summary>
    public static IReadOnlyList<string> NpmVendorCandidates()
    {
        var npm = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "npm");
        var vendor = Path.Combine(npm, "node_modules", "@openai", "codex",
            "node_modules", "@openai", "codex-win32-x64", "vendor");
        if (!Directory.Exists(vendor)) return [];
        var candidates = new List<string>();
        foreach (var triple in Directory.EnumerateDirectories(vendor))
        {
            var binary = Path.Combine(triple, "bin", "codex.exe");
            if (File.Exists(binary)) candidates.Add(binary);
        }
        return candidates;
    }

    public async Task<QuotaReading> ReadAsync()
    {
        byte[] response = await RawResponseAsync();
        return Reading(response, clock.GetUtcNow().ToUnixTimeSeconds());
    }

    /// <summary>The account/rateLimits/read result, undecoded, for the
    /// opt-in probe that prints its shape.</summary>
    internal async Task<byte[]> RawResponseAsync()
    {
        string executablePath;
        string arguments;
        if (command is { } how)
        {
            var plan = how();
            executablePath = plan.Exe;
            arguments = plan.Args;
        }
        else
        {
            string? codex = locator?.Find("codex");
            if (codex is null) throw new QuotaReadException(QuotaReadError.NotInstalled(notInstalledLabel));
            executablePath = codex;
            arguments = "app-server";
        }
        ILineProcess process;
        try
        {
            process = launcher.Launch(executablePath, arguments, workingDirectory);
        }
        catch
        {
            throw new QuotaReadException(QuotaReadError.NotInstalled(notInstalledLabel));
        }
        using (process)
        {
            try
            {
                process.Send(Message(new { id = 1, method = "initialize", @params = new { clientInfo = new { name = "burnline", title = "Burnline", version = "1" } } }));
                _ = await ResponseAsync(1, process);
                process.Send(Message(new { method = "initialized" }));
                process.Send(Message(new { id = 2, method = "account/rateLimits/read" }));
            }
            catch (QuotaReadException) { throw; }
            catch (TimeoutException)
            {
                throw new QuotaReadException(QuotaReadError.Unreachable($"no answer within {(int)timeoutSeconds} seconds"));
            }
            catch
            {
                throw new QuotaReadException(QuotaReadError.Unreachable("Codex stopped answering"));
            }
            return await ResponseAsync(2, process);
        }
    }

    /// <summary>The result of the response to request <paramref name="id"/>.
    /// Notifications, which carry no id, are skipped.</summary>
    private async Task<byte[]> ResponseAsync(int id, ILineProcess process)
    {
        string? line;
        try
        {
            line = await LineProcessSeam.FirstLineAsync(process, timeoutSeconds,
                candidate => EnvelopeId(candidate) == id);
        }
        catch (TimeoutException)
        {
            throw new QuotaReadException(QuotaReadError.Unreachable($"no answer within {(int)timeoutSeconds} seconds"));
        }
        if (line is null) throw new QuotaReadException(QuotaReadError.Unreachable("Codex closed before answering"));

        var envelope = Decode(CodexEnvelopeJsonContext.Default.CodexResponseEnvelope, line);
        if (envelope.Error is { } failure) throw new QuotaReadException(MapError(failure.Message ?? ""));
        using var document = Parse(line);
        if (document.RootElement.TryGetProperty("result", out var result) && result.ValueKind != JsonValueKind.Null)
            return JsonSerializer.SerializeToUtf8Bytes(result);
        throw new QuotaReadException(QuotaReadError.Malformed("no result"));
    }

    /// <summary>An error from the app-server, in Burnline's terms. Its text
    /// is only matched, never passed on: it may echo a request URL or
    /// response.</summary>
    internal static QuotaReadError MapError(string message)
    {
        string text = message.ToLowerInvariant();
        if (text.Contains("401") || text.Contains("unauthorized")) return QuotaReadError.CredentialExpired();
        if (text.Contains("429")) return QuotaReadError.RateLimited();
        if (text.Contains("not logged in") || text.Contains("login") || text.Contains("auth"))
            return QuotaReadError.NotSignedIn("Codex is not signed in with ChatGPT.");
        return QuotaReadError.Unreachable("Codex could not read usage");
    }

    internal static long? EnvelopeId(string line)
    {
        try
        {
            return Decode(CodexEnvelopeJsonContext.Default.CodexResponseEnvelope, line).Id;
        }
        catch
        {
            return null;
        }
    }

    private static string Message(object payload) => JsonSerializer.Serialize(payload);

    private static T Decode<T>(System.Text.Json.Serialization.Metadata.JsonTypeInfo<T> info, string line)
    {
        try
        {
            return JsonSerializer.Deserialize(line, info)
                ?? throw new JsonException("the answer was null");
        }
        catch (JsonException)
        {
            throw new QuotaReadException(QuotaReadError.Malformed("rate limits"));
        }
    }

    private static JsonDocument Parse(string line)
    {
        try
        {
            return JsonDocument.Parse(line);
        }
        catch (JsonException)
        {
            throw new QuotaReadException(QuotaReadError.Unreachable("Codex stopped answering"));
        }
    }

    internal static QuotaReading Reading(byte[] data, long observedAt)
    {
        CodexRateLimitsResponse? response;
        try
        {
            response = JsonSerializer.Deserialize(data, CodexEnvelopeJsonContext.Default.CodexRateLimitsResponse);
        }
        catch (JsonException)
        {
            throw new QuotaReadException(QuotaReadError.Malformed("rate limits"));
        }

        // The multi-limit view, when given, is the newer and fuller one.
        var snapshots = new List<CodexLimitSnapshot>();
        if (response?.RateLimitsByLimitId is { Count: > 0 } limits)
        {
            foreach (var (key, snapshot) in limits)
            {
                snapshot.LimitId ??= key;
                snapshots.Add(snapshot);
            }
        }
        else if (response?.RateLimits is { } single)
        {
            snapshots.Add(single);
        }
        snapshots.Sort((left, right) =>
            (Rank(left), left.LimitId ?? "").CompareTo((Rank(right), right.LimitId ?? "")));
        static int Rank(CodexLimitSnapshot snapshot) => snapshot.LimitId == "codex" ? 0 : 1;

        var windows = new List<QuotaWindowReading>();
        foreach (var snapshot in snapshots)
        {
            var snapshotLimits = new CodexLimits(
                snapshot.LimitId, snapshot.LimitName, snapshot.PlanType,
                WindowOf(snapshot.Primary), WindowOf(snapshot.Secondary),
                snapshot.IndividualLimit?.RemainingPercent, snapshot.IndividualLimit?.ResetsAt);
            windows.AddRange(snapshotLimits.Windows(observedAt));
        }
        if (windows.Count == 0)
            throw new QuotaReadException(QuotaReadError.Unsupported("This Codex account reports no usage limits."));

        string? plan = snapshots.FirstOrDefault(s => s.LimitId == "codex" || s.LimitId is null)?.PlanType
            ?? snapshots.FirstOrDefault()?.PlanType;
        IReadOnlyList<BankedReset>? bankedResets = response?.RateLimitResetCredits is { } credits
            ? Resets(credits, observedAt)
            : null;
        return new QuotaReading(ProviderKeys.Codex, observedAt, Source, QuotaScope.Account, plan, windows, bankedResets);

        static CodexLimitWindow? WindowOf(CodexLimitWindowDto? window) =>
            window is null ? null
            : new CodexLimitWindow(window.UsedPercent, window.ResetsAt, window.WindowDurationMins);
    }

    /// <summary>
    /// One BankedReset per credit. A credit of type codexRateLimits clears
    /// the main Codex limit's windows, recorded as codex; any other type is
    /// recorded as not known.
    /// </summary>
    internal static IReadOnlyList<BankedReset> Resets(CodexResetCredits credits, long observedAt) =>
        (credits.Credits ?? []).Select(credit => new BankedReset(
            ProviderKeys.Codex, credit.Id,
            credit.ResetType == "codexRateLimits" ? "codex" : null,
            credit.GrantedAt, credit.ExpiresAt, ConsumedAtSeconds: null,
            MapResetStatus(credit.Status), Source, observedAt)).ToList();

    /// <summary>Redeeming is still held: it is spent only once the
    /// provider says so.</summary>
    internal static BankedResetStatus MapResetStatus(string? status) => status switch
    {
        "available" or "redeeming" => BankedResetStatus.Held,
        "redeemed" => BankedResetStatus.Consumed,
        _ => BankedResetStatus.Unknown,
    };
}

/// <summary>
/// Reads the rate limits Codex writes into its session files with each token
/// count. Free and offline, but only as current as the last Codex session,
/// and blind to banked resets; the fallback when the app-server cannot
/// answer. Compressed rollouts are searched too, because on Windows every
/// rollout is written compressed.
/// </summary>
public sealed class CodexRolloutQuotaReader : IQuotaReader
{
    public string Provider => ProviderKeys.Codex;
    public const string Source = "codex_rollout";
    /// <summary>Files to look through, newest first, before giving up.</summary>
    public const int FilesToSearch = 5;

    private readonly IReadOnlyList<string> sessionDirectories;

    public CodexRolloutQuotaReader()
        : this(Adapter.ProviderHomes.Existing(Adapter.ProviderHomes.Codex(Adapter.ProcessEnvironment.Variables()))
            .Select(home => Path.Combine(home, "sessions")).ToList())
    {
    }

    internal CodexRolloutQuotaReader(IReadOnlyList<string> sessionDirectories) =>
        this.sessionDirectories = sessionDirectories;

    public Task<QuotaReading> ReadAsync()
    {
        var files = NewestRollouts(sessionDirectories);
        if (files.Count == 0) throw new QuotaReadException(QuotaReadError.NotInstalled("Codex"));
        QuotaReading? latest = null;
        foreach (var file in files.Take(FilesToSearch))
        {
            var reading = LatestReading(file);
            if (reading is not null && (latest is null || reading.ObservedAtSeconds > latest.ObservedAtSeconds))
                latest = reading;
        }
        if (latest is null)
            throw new QuotaReadException(QuotaReadError.Unreachable("no recent Codex session reports its limits"));
        return Task.FromResult(latest);
    }

    internal static IReadOnlyList<string> NewestRollouts(IReadOnlyList<string> directories)
    {
        var files = new List<(string Path, DateTime Modified)>();
        foreach (var directory in directories)
        {
            string[] found;
            try
            {
                found = Directory.EnumerateFiles(directory, "rollout-*", SearchOption.AllDirectories).ToArray();
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                continue;
            }
            foreach (var file in found)
            {
                string name = Path.GetFileName(file);
                if (!name.EndsWith(".jsonl", StringComparison.OrdinalIgnoreCase)
                    && !name.EndsWith(".jsonl.zst", StringComparison.OrdinalIgnoreCase))
                    continue;
                DateTime modified;
                try { modified = File.GetLastWriteTimeUtc(file); }
                catch (IOException) { continue; }
                files.Add((file, modified));
            }
        }
        return files.OrderByDescending(entry => entry.Modified).Select(entry => entry.Path).ToList();
    }

    /// <summary>The last token count in <paramref name="file"/> that carries
    /// the main limit's windows.</summary>
    internal static QuotaReading? LatestReading(string file)
    {
        QuotaReading? latest = null;
        void Read(LineReader.Line line)
        {
            try
            {
                var reading = ReadingOf(line.Bytes);
                if (reading is not null && (latest is null || reading.ObservedAtSeconds >= latest.ObservedAtSeconds))
                    latest = reading;
            }
            catch (JsonException) { }
        }
        if (file.EndsWith(".zst", StringComparison.OrdinalIgnoreCase))
            LineReader.ReadCompressed(file, MentionsRateLimits, Read);
        else
            LineReader.Read(file, 0, MentionsRateLimits, Read);
        return latest;
    }

    private static bool MentionsRateLimits(ReadOnlySpan<byte> line) => LineReader.Contains(line, "rate_limits"u8);

    private static QuotaReading? ReadingOf(byte[] line)
    {
        var record = JsonSerializer.Deserialize(line, CodexEnvelopeJsonContext.Default.CodexRolloutEvent);
        if (record?.Payload is not { Type: "token_count" } payload || payload.RateLimits is not { } limits)
            return null;
        if (limits.LimitId is not null && limits.LimitId != "codex") return null;
        long? observed = JsonLines.Timestamp(record.Timestamp);
        if (observed is not long observedSeconds) return null;

        var codexLimits = new CodexLimits(
            limits.LimitId, LimitName: null, limits.PlanType,
            WindowOf(limits.Primary), WindowOf(limits.Secondary),
            IndividualRemainingPercent: null, IndividualResetsAt: null);
        var windows = codexLimits.Windows(observedSeconds);
        if (windows.Count == 0) return null;
        return new QuotaReading(ProviderKeys.Codex, observedSeconds, Source, QuotaScope.Account,
            limits.PlanType, windows, BankedResets: null);

        static CodexLimitWindow? WindowOf(CodexRolloutWindow? window) =>
            window is null ? null
            : new CodexLimitWindow(window.UsedPercent, window.ResetsAt, window.WindowMinutes);
    }
}
