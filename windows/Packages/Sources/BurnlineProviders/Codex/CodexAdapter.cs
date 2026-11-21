//
//  CodexAdapter.cs
//  Burnline (Windows port)
//
//  Copyright (C) 2026 Challapalli Harshavardhan Reddy
//  Licensed under the GNU Affero General Public License v3. See LICENSE and NOTICE.
//

using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using BurnlineCore.Models;
using BurnlineCore.Providers;
using BurnlineProviders.Adapter;
using BurnlineProviders.Identity;
using BurnlineProviders.Reading;
using BurnlineStore.Ingestion;

namespace BurnlineProviders.Codex;

/// <summary>
/// Codex's history: <c>%USERPROFILE%\.codex\sessions\YYYY\MM\DD\rollout-*.jsonl</c>,
/// one file per thread, plus <c>archived_sessions</c>, where Codex moves old
/// threads and may compress them to <c>.jsonl.zst</c>. A compressed archive
/// cannot be entered midway, so it is always read whole; it does not change,
/// so that happens once.
///
/// What the format looks like, measured on real rollouts:
///
/// - <c>session_meta</c> opens the file with the thread id, its session, and
///   the working directory. A forked subagent's file repeats its parent's
///   meta after its own, so the first one wins.
/// - <c>turn_context</c> starts each turn and names the model. Token lines
///   carry no model, so the latest turn's model applies. Some short threads
///   have no turn context; their meta still names the model its base
///   instructions were chosen for, which stands in until a turn says otherwise.
/// - <c>token_usage_record</c> is written once per model response, keyed by
///   its response id. This is the event.
/// - <c>event_msg</c> / <c>token_count</c> follows most responses with the
///   same usage and a running thread total. It is skipped wherever records
///   exist, or every response would count twice. Compaction responses get a
///   record but no <c>token_count</c>, so records are also the more complete
///   source.
/// - Older Codex versions, and some short threads, write <c>token_count</c>
///   and no records at all. There <c>token_count</c> is the event, with three
///   cautions learned from real files: a line whose running total did not
///   move is a re-emission, not a request; a line with no input and no
///   output reports context size; and a forked thread opens by copying its
///   parent's history in a burst of lines already counted in the parent.
/// - <c>thread_settings_applied</c> names the service tier, which pricing
///   needs.
///
/// Because the model and directory are set once and used many lines later, a
/// pass that resumes mid-file is handed the state the pass before it ended
/// with.
/// </summary>
public sealed class CodexAdapter : IUsageProviderAdapter
{
    public const string SourceType = "codex_rollout_jsonl";
    public const long ForkCopyMaxGapMilliseconds = 1_000;

    public string Provider => ProviderKeys.Codex;

    private readonly IReadOnlyList<string> codexDirectories;
    private readonly ProjectIdentityResolver resolver;

    /// <summary>
    /// Constructor for the app: every known Codex home, from the live
    /// environment.
    /// </summary>
    public CodexAdapter(IReadOnlyList<string>? codexDirectories = null,
                        ProjectIdentityResolver? resolver = null)
        : this(codexDirectories, resolver, ProcessEnvironment.Variables())
    {
    }

    /// <summary>Constructor for tests: the homes come in as a value.</summary>
    internal CodexAdapter(IReadOnlyList<string>? codexDirectories, ProjectIdentityResolver? resolver,
                          IReadOnlyDictionary<string, string?> environment)
    {
        this.codexDirectories = codexDirectories ?? ProviderHomes.Codex(environment);
        this.resolver = resolver ?? new ProjectIdentityResolver();
    }

    /// <summary>Where threads live, live and archived, across every home.</summary>
    private IReadOnlyList<string> HistoryDirectories() =>
        codexDirectories.SelectMany(home => (string[])[Path.Combine(home, "sessions"), Path.Combine(home, "archived_sessions")])
                        .ToList();

    /// <summary>The record types read, as they appear in a line.</summary>
    internal static readonly string[] RecordMarkers =
    [
        "\"session_meta\"", "\"turn_context\"", "\"token_usage_record\"", "\"token_count\"", "\"thread_settings_applied\"",
    ];

    private static readonly byte[][] MarkerBytes = RecordMarkers.Select(Encoding.UTF8.GetBytes).ToArray();
    private static readonly byte[] TypeKeyBytes = Encoding.UTF8.GetBytes("\"type\"");
    private static readonly byte[] EventMsgBytes = Encoding.UTF8.GetBytes("\"event_msg\"");

    /// <summary>
    /// How far into a line its record type is looked for. Codex writes the
    /// line's <c>type</c>, and an event's payload type, among the first keys,
    /// a hundred or so bytes in; the bulk of a rollout is long message and
    /// tool lines that only mention these words further on, if at all.
    /// Searching whole lines made a first import several times slower.
    /// </summary>
    internal static readonly int MarkerWindow = 1_024;

    private static readonly JsonSerializerOptions LineJson = new(JsonSerializerDefaults.Web)
    {
        Converters = { new SourcePointerConverter() },
    };

    public void PrepareForSync() => resolver.ClearCache();

    public ProviderDetection Detect()
    {
        var home = ProviderHomes.Existing(HistoryDirectories()).FirstOrDefault();
        return home is null ? ProviderDetection.NotInstalled() : ProviderDetection.Installed(home);
    }

    /// <summary>Archiving moves a file between these, so both are watched.</summary>
    public IReadOnlyList<string> WatchedDirectories() => ProviderHomes.Existing(HistoryDirectories());

    public IReadOnlyList<string> SourceFiles() =>
        ProviderHomes.Existing(HistoryDirectories())
            .SelectMany(directory => Directory.EnumerateFiles(directory, "*", SearchOption.AllDirectories))
            .Where(file => file.EndsWith(".jsonl", StringComparison.OrdinalIgnoreCase) || IsCompressed(file))
            .OrderBy(static file => file, StringComparer.Ordinal)
            .ToList();

    internal static bool IsCompressed(string file) => file.EndsWith(".jsonl.zst", StringComparison.OrdinalIgnoreCase);

    public ParseOutput Parse(string file, long offset, string? state)
    {
        var compressed = IsCompressed(file);
        var start = compressed ? 0 : offset;
        var context = new CodexResumeState();
        if (start > 0)
        {
            if (CodexResumeState.Decoded(state) is { } decoded)
                context = decoded;
            else
                start = 0;   // Cannot know the model in force mid-file, so start over.
        }

        var output = new ParseOutput();
        void Body(LineReader.Line line)
        {
            CodexLine? record;
            try
            {
                record = JsonSerializer.Deserialize<CodexLine>(line.Bytes, LineJson);
            }
            catch (JsonException error)
            {
                // A line that merely mentions a marker word, such as a message
                // about this very format, is not one of ours and not an error.
                var envelope = TryDecodeEnvelope(line.Bytes);
                if (envelope?.IsRead() ?? true)
                    output.Record($"not a valid record: {JsonLines.Describe(error)}", file, line.Number);
                return;
            }
            if (record?.Payload is not { } payload) return;

            switch (record.Type)
            {
                case "session_meta":
                    if (context.ThreadID is null)
                    {
                        context.ThreadID = payload.Id;
                        context.SessionID = payload.SessionId ?? payload.Id;
                        context.Version = payload.CliVersion;
                        if (payload.ForkedFromId is not null || payload.Source?.ParentThreadId is not null)
                            context.ForkCopyAnchor = JsonLines.Milliseconds(record.Timestamp);
                    }
                    context.Cwd ??= payload.Cwd;
                    context.Model ??= payload.BaseInstructions?.Provenance?.Model;
                    break;

                case "turn_context":
                    context.Model = payload.Model ?? context.Model;
                    context.Cwd = payload.Cwd ?? context.Cwd;
                    break;

                case "token_usage_record":
                    if (payload.Usage is null)
                    {
                        output.Record("usage absent", file, line.Number);
                        return;
                    }
                    var eventID = payload.ResponseId ?? $"{ThreadKey(context, file)}:{line.Offset}";
                    if (Incoming(eventID, payload.SessionId, payload.Usage, record, context, file, line, output) is { } recordEvent)
                    {
                        context.HasRecords = true;
                        output.Records.Add(recordEvent);
                    }
                    break;

                case "event_msg" when payload.Type == "thread_settings_applied":
                    context.ServiceTier = payload.ThreadSettings?.ServiceTier ?? context.ServiceTier;
                    break;

                case "event_msg" when payload.Type == "token_count" && !context.HasRecords:
                    var next = context.Snapshot();
                    var fallbackID = FallbackEventID(payload.Info, record, next, file);
                    if (fallbackID is null)
                    {
                        context = next;
                        return;
                    }
                    if (payload.Info?.LastTokenUsage is not { } lastUsage) return;
                    if (Incoming(fallbackID, null, lastUsage, record, next, file, line, output) is not { } fallbackEvent) return;
                    context = next;
                    output.Records.Add(fallbackEvent);
                    break;
            }
        }

        var pass = compressed
            ? LineReader.ReadCompressed(file, Selects, Body)
            : LineReader.Read(file, start, Selects, Body);
        output.EndOffset = pass.EndOffset;
        output.LinesRead = pass.Lines;
        output.EndState = context.Encoded();
        return output;
    }

    /// <summary>
    /// Whether a line may hold a record. The start of the line must show
    /// where its type is: when it holds no <c>"type"</c> key, or an event's
    /// envelope without the payload's type, a later Codex may have moved the
    /// type further in, and the whole line is searched rather than a record
    /// silently skipped.
    /// </summary>
    internal bool Selects(ReadOnlySpan<byte> line)
    {
        var head = line.Length > MarkerWindow ? line[..MarkerWindow] : line;
        foreach (var marker in MarkerBytes)
            if (head.IndexOf(marker) >= 0) return true;

        var types = LineReader.Occurrences(head, TypeKeyBytes);
        if (types == 0 || (types == 1 && head.IndexOf(EventMsgBytes) >= 0))
        {
            foreach (var marker in MarkerBytes)
                if (line.IndexOf(marker) >= 0) return true;
        }
        return false;
    }

    private static CodexEnvelope? TryDecodeEnvelope(byte[] bytes)
    {
        try
        {
            return JsonSerializer.Deserialize<CodexEnvelope>(bytes, LineJson);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>
    /// The event id for a <c>token_count</c> line in a file without records,
    /// or null when the line is not a request of this thread's own. Advances
    /// the running total and the fork-copy window as a side effect, so a line
    /// is judged against the ones before it, across passes.
    /// </summary>
    private string? FallbackEventID(CodexInfo? info, CodexLine record, CodexResumeState context, string file)
    {
        // A token_count with no info only reports rate limits.
        if (info?.LastTokenUsage is not { } last) return null;
        if (record.Timestamp is not { } rawTimestamp) return null;
        var total = info.TotalTokenUsage;

        if (context.ForkCopyAnchor is { } anchor)
        {
            if (JsonLines.Milliseconds(rawTimestamp) is { } now)
            {
                if (now - anchor < ForkCopyMaxGapMilliseconds)
                {
                    // Copied from the parent, and counted there. It still sets
                    // the baseline the thread's own requests are measured from.
                    context.ForkCopyAnchor = now;
                    context.LastTotal = total ?? context.LastTotal;
                    return null;
                }
                context.ForkCopyAnchor = null;
            }
        }
        // No input and no output: a context-size report, not a request.
        if ((last.InputTokens ?? 0) <= 0 && (last.OutputTokens ?? 0) <= 0)
        {
            // A process or context reset can report a new baseline without a
            // request. Keep it so the next real request can repeat an earlier
            // total.
            context.LastTotal = total ?? context.LastTotal;
            context.LastUsage = null;
            return null;
        }
        if (total is { } runningTotal)
        {
            if (runningTotal.Equals(context.LastTotal)) return null;   // re-emitted
            context.LastTotal = runningTotal;
        }
        else
        {
            // Oldest format: no running total, so a repeat is a repeated line.
            if (last.Equals(context.LastUsage)) return null;
            context.LastUsage = last;
        }
        // The timestamp keeps a session resumed in a new process, whose total
        // restarts, from colliding with its own earlier requests.
        return $"{ThreadKey(context, file)}:{rawTimestamp}:{total?.TotalTokens ?? last.TotalTokens ?? 0}";
    }

    /// <summary>The thread this file records, or the file's name when no meta
    /// said. An archive keeps its name when compressed, so both forms agree.</summary>
    private static string ThreadKey(CodexResumeState context, string file)
    {
        if (context.ThreadID is { } threadID) return threadID;
        var name = Path.GetFileName(file);
        foreach (var suffix in (string[])[".zst", ".jsonl"])
            if (name.EndsWith(suffix, StringComparison.Ordinal))
                name = name[..^suffix.Length];
        return $"file:{name}";
    }

    private IncomingUsage? Incoming(string eventID, string? session, CodexUsage usage, CodexLine record,
                                    CodexResumeState context, string file, LineReader.Line line, ParseOutput output)
    {
        if (record.Timestamp is not { } rawTimestamp || JsonLines.Timestamp(rawTimestamp) is not { } timestamp)
        {
            output.Record("missing or unreadable timestamp", file, line.Number);
            return null;
        }

        // OpenAI reports the whole prompt as input_tokens, with the cached
        // read and cache write as parts of it. Burnline's input is the
        // uncached remainder, so the parts are taken out. Codex has only
        // recently added cache_write_input_tokens and reasoning; their
        // absence is an older format, not a fault, so it is not recorded.
        var prompt = output.Count(usage.InputTokens, "input_tokens", file, line.Number);
        var cached = output.Count(usage.CachedInputTokens, "cached_input_tokens", file, line.Number);
        var cacheWrite = usage.CacheWriteInputTokens is { } write
            ? output.Count(write, "cache_write_input_tokens", file, line.Number) : 0;
        var reasoning = usage.ReasoningOutputTokens is { } reasoningTokens
            ? output.Count(reasoningTokens, "reasoning_output_tokens", file, line.Number) : 0;

        var overflow = false;
        var uncached = 0L;
        try
        {
            checked { uncached = prompt - (cached + cacheWrite); }
        }
        catch (OverflowException)
        {
            overflow = true;
        }
        if (overflow || uncached < 0)
            output.Record("cached parts exceed input_tokens; input counted as zero", file, line.Number);

        TokenCounts tokens;
        try
        {
            tokens = new TokenCounts(
                input: overflow ? 0 : Math.Max(uncached, 0),
                cachedInput: cached, cacheWrite: cacheWrite,
                output: output.Count(usage.OutputTokens, "output_tokens", file, line.Number),
                reasoning: reasoning);
        }
        catch (TokenCountException)
        {
            output.Record("token counts out of range", file, line.Number);
            return null;
        }

        var project = context.Cwd is { Length: > 0 } cwd ? resolver.Candidate(cwd) : null;
        return new IncomingUsage(
            sourceEventID: eventID,
            // A subagent's records name the session it serves; without one, a
            // session is made up from the file.
            sessionSourceID: session ?? context.SessionID ?? ThreadKey(context, file),
            project: project, rawModel: context.Model, timestampUtcSeconds: timestamp, tokens: tokens,
            serviceTier: context.ServiceTier, sourceType: SourceType, file: file,
            schemaVersion: context.Version, offset: line.Offset);
    }
}

/// <summary>
/// What a Codex pass knows at the point it stops, so the next can resume.
/// Stored as JSON in the source state; never holds content, only identifiers.
/// </summary>
internal sealed record CodexResumeState
{
    public string? ThreadID { get; set; }
    public string? SessionID { get; set; }
    public string? Cwd { get; set; }
    public string? Model { get; set; }
    public string? Version { get; set; }
    /// <summary>Once a file has yielded a valid <c>token_usage_record</c>, its
    /// <c>token_count</c> lines are duplicates. Carried so a pass that starts
    /// between a record and its <c>token_count</c> still knows to skip the
    /// latter.</summary>
    public bool HasRecords { get; set; }
    public string? ServiceTier { get; set; }
    /// <summary>The running total last seen, and for the oldest format the
    /// last request's usage: what a re-emitted <c>token_count</c> repeats.</summary>
    public CodexUsage? LastTotal { get; set; }
    public CodexUsage? LastUsage { get; set; }
    /// <summary>While set, the file is a forked thread still copying its
    /// parent's history, and this is the copied line's time in epoch
    /// milliseconds.</summary>
    public long? ForkCopyAnchor { get; set; }

    public CodexResumeState Snapshot() => new()
    {
        ThreadID = ThreadID, SessionID = SessionID, Cwd = Cwd, Model = Model, Version = Version,
        HasRecords = HasRecords, ServiceTier = ServiceTier, LastTotal = LastTotal, LastUsage = LastUsage,
        ForkCopyAnchor = ForkCopyAnchor,
    };

    private static readonly JsonSerializerOptions StateJson = new(JsonSerializerDefaults.Web);

    public string Encoded() => JsonSerializer.Serialize(this, StateJson);

    public static CodexResumeState? Decoded(string? state)
    {
        if (state is null) return null;
        try
        {
            return JsonSerializer.Deserialize<CodexResumeState>(state, StateJson);
        }
        catch (JsonException)
        {
            return null;
        }
    }
}

/// <summary>
/// The fields of a Codex rollout line that Burnline reads. Unknown fields
/// are ignored; the CLI version is kept as the source schema version.
/// </summary>
internal sealed record CodexLine
{
    [JsonPropertyName("timestamp")]
    public string? Timestamp { get; init; }

    [JsonPropertyName("type")]
    public string? Type { get; init; }

    [JsonPropertyName("payload")]
    public CodexPayload? Payload { get; init; }
}

/// <summary>Just enough of a line to tell whether it is one this parser
/// acts on. A malformed line of another type is none of its business.</summary>
internal sealed record CodexEnvelope
{
    [JsonPropertyName("type")]
    public string? Type { get; init; }

    [JsonPropertyName("payload")]
    public Kind? Payload { get; init; }

    internal sealed record Kind
    {
        [JsonPropertyName("type")]
        public string? Type { get; init; }
    }

    public bool IsRead() => Type switch
    {
        "session_meta" or "turn_context" or "token_usage_record" => true,
        "event_msg" => Payload?.Type is "token_count" or "thread_settings_applied",
        _ => false,
    };
}

internal sealed record CodexPayload
{
    [JsonPropertyName("type")]
    public string? Type { get; init; }

    [JsonPropertyName("id")]
    public string? Id { get; init; }

    [JsonPropertyName("session_id")]
    public string? SessionId { get; init; }

    [JsonPropertyName("response_id")]
    public string? ResponseId { get; init; }

    [JsonPropertyName("cwd")]
    public string? Cwd { get; init; }

    [JsonPropertyName("model")]
    public string? Model { get; init; }

    [JsonPropertyName("cli_version")]
    public string? CliVersion { get; init; }

    /// <summary>Only the provenance is read: the instruction text itself
    /// never becomes a field.</summary>
    [JsonPropertyName("base_instructions")]
    public CodexBaseInstructions? BaseInstructions { get; init; }

    [JsonPropertyName("forked_from_id")]
    public string? ForkedFromId { get; init; }

    [JsonPropertyName("source")]
    public SourcePointer? Source { get; init; }

    [JsonPropertyName("thread_settings")]
    public CodexThreadSettings? ThreadSettings { get; init; }

    [JsonPropertyName("usage")]
    public CodexUsage? Usage { get; init; }

    [JsonPropertyName("info")]
    public CodexInfo? Info { get; init; }
}

internal sealed record CodexThreadSettings
{
    [JsonPropertyName("service_tier")]
    public string? ServiceTier { get; init; }
}

internal sealed record CodexBaseInstructions
{
    [JsonPropertyName("provenance")]
    public CodexProvenance? Provenance { get; init; }
}

internal sealed record CodexProvenance
{
    [JsonPropertyName("model")]
    public string? Model { get; init; }
}

/// <summary>Where a thread came from. A plain string for a top-level
/// thread (<c>"vscode"</c>, <c>"exec"</c>); an object for a subagent,
/// whose spawned form names the parent thread it was forked from.</summary>
internal sealed record SourcePointer
{
    public string? ParentThreadId { get; init; }

    public SourcePointer(string? parentThreadId) => ParentThreadId = parentThreadId;
}

internal sealed class SourcePointerConverter : JsonConverter<SourcePointer?>
{
    public override SourcePointer? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        switch (reader.TokenType)
        {
            case JsonTokenType.String:
                reader.GetString();
                return new SourcePointer(null);
            case JsonTokenType.StartObject:
                using (var document = JsonDocument.ParseValue(ref reader))
                {
                    string? parent = null;
                    if (document.RootElement.ValueKind == JsonValueKind.Object
                        && document.RootElement.TryGetProperty("subagent", out var subagent)
                        && subagent.ValueKind == JsonValueKind.Object
                        && subagent.TryGetProperty("thread_spawn", out var spawn)
                        && spawn.ValueKind == JsonValueKind.Object
                        && spawn.TryGetProperty("parent_thread_id", out var id)
                        && id.ValueKind == JsonValueKind.String)
                    {
                        parent = id.GetString();
                    }
                    return new SourcePointer(parent);
                }
            default:
                reader.Skip();
                return null;
        }
    }

    public override void Write(Utf8JsonWriter writer, SourcePointer? value, JsonSerializerOptions options)
    {
        writer.WriteStartObject();
        if (value?.ParentThreadId is { } parent)
        {
            writer.WriteStartObject("subagent");
            writer.WriteStartObject("thread_spawn");
            writer.WriteString("parent_thread_id", parent);
            writer.WriteEndObject();
            writer.WriteEndObject();
        }
        writer.WriteEndObject();
    }
}

internal sealed record CodexInfo
{
    [JsonPropertyName("total_token_usage")]
    public CodexUsage? TotalTokenUsage { get; init; }

    [JsonPropertyName("last_token_usage")]
    public CodexUsage? LastTokenUsage { get; init; }
}

internal sealed record CodexUsage
{
    [JsonPropertyName("input_tokens")]
    public long? InputTokens { get; init; }

    [JsonPropertyName("cached_input_tokens")]
    public long? CachedInputTokens { get; init; }

    [JsonPropertyName("cache_write_input_tokens")]
    public long? CacheWriteInputTokens { get; init; }

    [JsonPropertyName("output_tokens")]
    public long? OutputTokens { get; init; }

    [JsonPropertyName("reasoning_output_tokens")]
    public long? ReasoningOutputTokens { get; init; }

    [JsonPropertyName("total_tokens")]
    public long? TotalTokens { get; init; }
}
