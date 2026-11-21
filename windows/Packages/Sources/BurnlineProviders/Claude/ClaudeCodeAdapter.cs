//
//  ClaudeCodeAdapter.cs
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
using BurnlineStore.Ingestion;
using BurnlineProviders.Adapter;
using BurnlineProviders.Identity;
using BurnlineProviders.Reading;

namespace BurnlineProviders.Claude;

/// <summary>
/// Claude Code's history: <c>projects\&lt;project&gt;\&lt;session&gt;.jsonl</c>,
/// plus subagent transcripts under <c>&lt;session&gt;\subagents\</c>. Token
/// counts sit on the usage object of <c>assistant</c> lines.
///
/// Two facts about the format shape this parser, both measured on real data:
///
/// - One API response is written as several lines, one per content block,
///   all repeating the same <c>message.id</c> and usage. The message id is
///   therefore the event id; counting lines would roughly double the totals.
///   The adapter reports each line; the store's one-row-per-event id keeps
///   the count honest.
/// - Repeated lines are streaming snapshots, and a later one can report more
///   output. Storage keeps the most complete copy.
///
/// Every line stands alone, so a pass resumes from its byte offset alone and
/// carries no state. Only the fields below are decoded; message content is
/// never turned into a value, let alone stored.
/// </summary>
public sealed class ClaudeCodeAdapter : IUsageProviderAdapter
{
    public const string SourceType = "claude_code_jsonl";

    public string Provider => ProviderKeys.ClaudeCode;

    private readonly IReadOnlyList<string> projectsDirectories;
    private readonly ProjectIdentityResolver resolver;

    /// <summary>
    /// Constructor for the app: the <c>projects</c> folder of every known
    /// Claude Code home, from the live environment.
    /// </summary>
    public ClaudeCodeAdapter(IReadOnlyList<string>? projectsDirectories = null,
                             ProjectIdentityResolver? resolver = null)
        : this(projectsDirectories, resolver, ProcessEnvironment.Variables())
    {
    }

    /// <summary>Constructor for tests: the homes come in as a value.</summary>
    internal ClaudeCodeAdapter(IReadOnlyList<string>? projectsDirectories, ProjectIdentityResolver? resolver,
                               IReadOnlyDictionary<string, string?> environment)
    {
        this.projectsDirectories = projectsDirectories
            ?? ProviderHomes.Claude(environment).Select(home => Path.Combine(home, "projects")).ToList();
        this.resolver = resolver ?? new ProjectIdentityResolver();
    }

    /// <summary>
    /// Lines without this marker cannot be assistant records. Checking bytes
    /// first skips decoding most of a transcript, including its largest lines.
    /// </summary>
    internal static readonly byte[] AssistantMarker = Encoding.UTF8.GetBytes("\"assistant\"");

    internal static bool Selects(ReadOnlySpan<byte> line) => LineReader.Contains(line, AssistantMarker);

    private static readonly JsonSerializerOptions LineJson = new(JsonSerializerDefaults.Web);

    public void PrepareForSync() => resolver.ClearCache();

    public ProviderDetection Detect()
    {
        var home = ProviderHomes.Existing(projectsDirectories).FirstOrDefault();
        return home is null ? ProviderDetection.NotInstalled() : ProviderDetection.Installed(home);
    }

    public IReadOnlyList<string> WatchedDirectories() => ProviderHomes.Existing(projectsDirectories);

    public IReadOnlyList<string> SourceFiles() =>
        ProviderHomes.Existing(projectsDirectories)
            .SelectMany(directory => Directory.EnumerateFiles(directory, "*", SearchOption.AllDirectories))
            // The extension is matched as written, as Claude Code writes it.
            .Where(file => Path.GetExtension(file) == ".jsonl")
            .OrderBy(static file => file, StringComparer.Ordinal)
            .ToList();

    public ParseOutput Parse(string file, long offset, string? state)
    {
        var output = new ParseOutput();
        void Body(LineReader.Line line)
        {
            ClaudeCodeLine? record;
            try
            {
                record = JsonSerializer.Deserialize<ClaudeCodeLine>(line.Bytes, LineJson);
            }
            catch (JsonException error)
            {
                // The reason, never the line: it may hold a prompt.
                output.Record($"not a valid record: {JsonLines.Describe(error)}", file, line.Number);
                return;
            }
            if (record?.Type != "assistant" || record.Message is not { } message
                || message.Usage is not { } usage) return;
            if (Incoming(record, message, usage, file, line, output) is { } incoming)
                output.Records.Add(incoming);
        }

        var pass = LineReader.Read(file, offset, Selects, Body);
        output.EndOffset = pass.EndOffset;
        output.LinesRead = pass.Lines;
        return output;
    }

    private IncomingUsage? Incoming(ClaudeCodeLine record, ClaudeCodeMessage message, ClaudeCodeUsage usage,
                                    string file, LineReader.Line line, ParseOutput output)
    {
        if (record.Timestamp is not { } rawTimestamp || JsonLines.Timestamp(rawTimestamp) is not { } timestamp)
        {
            output.Record("missing or unreadable timestamp", file, line.Number);
            return null;
        }

        var cacheWrite = output.Count(usage.CacheCreationInputTokens, "cache_creation_input_tokens", file, line.Number);
        // The one-hour part may only be a subset. Real data occasionally reports
        // a split that does not sum to the total; the total is what is billed.
        var oneHour = usage.CacheCreation?.OneHour is { } reported
            ? Math.Min(output.Count(reported, "ephemeral_1h_input_tokens", file, line.Number), cacheWrite)
            : 0;

        TokenCounts tokens;
        try
        {
            tokens = new TokenCounts(
                input: output.Count(usage.InputTokens, "input_tokens", file, line.Number),
                cachedInput: output.Count(usage.CacheReadInputTokens, "cache_read_input_tokens", file, line.Number),
                cacheWrite: cacheWrite, cacheWriteOneHour: oneHour,
                output: output.Count(usage.OutputTokens, "output_tokens", file, line.Number),
                reasoning: usage.OutputTokensDetails?.ThinkingTokens is { } thinking
                    ? output.Count(thinking, "thinking_tokens", file, line.Number) : 0);
        }
        catch (TokenCountException)
        {
            output.Record("token counts out of range", file, line.Number);
            return null;
        }

        var session = record.SessionId ?? record.SessionIdSnakeCase
            ?? $"file:{Path.GetFileNameWithoutExtension(file)}";   // no session id: one per file
        var eventID = message.Id ?? record.Uuid ?? $"{file}:{line.Offset}";
        var project = record.Cwd is { Length: > 0 } cwd ? resolver.Candidate(cwd) : null;

        return new IncomingUsage(
            sourceEventID: eventID, sessionSourceID: session, project: project, rawModel: message.Model,
            timestampUtcSeconds: timestamp, tokens: tokens,
            // Fast mode bills above the standard rate whatever the tier says.
            serviceTier: usage.Speed == "fast" ? "fast" : usage.ServiceTier,
            sourceType: SourceType, file: file, schemaVersion: record.Version, offset: line.Offset);
    }
}

/// <summary>The fields of a Claude Code transcript line that Burnline reads.
/// Unknown fields are ignored; <c>version</c> is kept as the source schema
/// version.</summary>
internal sealed record ClaudeCodeLine
{
    public string? Type { get; init; }
    public string? Uuid { get; init; }
    public string? SessionId { get; init; }
    [JsonPropertyName("session_id")] public string? SessionIdSnakeCase { get; init; }
    public string? Cwd { get; init; }
    public string? Timestamp { get; init; }
    public string? Version { get; init; }
    public ClaudeCodeMessage? Message { get; init; }
}

internal sealed record ClaudeCodeMessage
{
    public string? Id { get; init; }
    public string? Model { get; init; }
    public ClaudeCodeUsage? Usage { get; init; }
}

/// <summary>Anthropic reports the uncached prompt as input_tokens, with the
/// cached read and cache write beside it; nothing needs subtracting.</summary>
internal sealed record ClaudeCodeUsage
{
    [JsonPropertyName("input_tokens")] public long? InputTokens { get; init; }
    [JsonPropertyName("cache_read_input_tokens")] public long? CacheReadInputTokens { get; init; }
    [JsonPropertyName("cache_creation_input_tokens")] public long? CacheCreationInputTokens { get; init; }
    [JsonPropertyName("cache_creation")] public ClaudeCodeCacheCreation? CacheCreation { get; init; }
    [JsonPropertyName("output_tokens")] public long? OutputTokens { get; init; }
    [JsonPropertyName("output_tokens_details")] public ClaudeCodeOutputDetails? OutputTokensDetails { get; init; }
    [JsonPropertyName("service_tier")] public string? ServiceTier { get; init; }
    public string? Speed { get; init; }
}

internal sealed record ClaudeCodeCacheCreation
{
    [JsonPropertyName("ephemeral_1h_input_tokens")] public long? OneHour { get; init; }
}

internal sealed record ClaudeCodeOutputDetails
{
    [JsonPropertyName("thinking_tokens")] public long? ThinkingTokens { get; init; }
}
