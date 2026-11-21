//
//  ClaudeCodeAdapterTests.cs
//  Burnline (Windows port)
//
//  Copyright (C) 2026 Challapalli Harshavardhan Reddy
//  Licensed under the GNU Affero General Public License v3. See LICENSE and NOTICE.
//

using System.Globalization;
using BurnlineCore.Models;
using BurnlineProviders.Claude;
using BurnlineProviders.Identity;
using Xunit;

namespace BurnlineProvidersTests.Claude;

public sealed class ClaudeCodeAdapterTests
{
    private static readonly IReadOnlyDictionary<string, string?> NoEnvironment = new Dictionary<string, string?>();

    private static ClaudeCodeAdapter Adapter() => new(null, new ProjectIdentityResolver(), NoEnvironment);

    private static long Seconds(string moment) =>
        DateTimeOffset.Parse(moment, CultureInfo.InvariantCulture).ToUnixTimeSeconds();

    /// <summary>Every invented fixture is assembled here, so no test quotes
    /// anything but its own made-up data.</summary>
    private static string Assistant(string timestamp, string? messageId = "msg-1", string? uuid = null,
                                   string? session = null, string? sessionSnake = null, string? cwd = null,
                                   string? version = "2.1.330", string model = "claude-sonnet-4-5",
                                   string? input = "1000", string? cached = "200", string? cacheWrite = "50",
                                   string? oneHour = "30", string output = "30", string? thinking = "10",
                                   string? tier = "standard", string? speed = null,
                                   string? extraTopLevel = null, string? extraUsage = null)
    {
        var usage = new List<string>();
        if (input is not null) usage.Add($"\"input_tokens\":{input}");
        if (cached is not null) usage.Add($"\"cache_read_input_tokens\":{cached}");
        if (cacheWrite is not null) usage.Add($"\"cache_creation_input_tokens\":{cacheWrite}");
        if (oneHour is not null) usage.Add($"\"cache_creation\":{{\"ephemeral_1h_input_tokens\":{oneHour}}}");
        if (output is not null) usage.Add($"\"output_tokens\":{output}");
        if (thinking is not null) usage.Add($"\"output_tokens_details\":{{\"thinking_tokens\":{thinking}}}");
        if (tier is not null) usage.Add($"\"service_tier\":\"{tier}\"");
        if (speed is not null) usage.Add($"\"speed\":\"{speed}\"");
        if (extraUsage is not null) usage.Add(extraUsage);

        var message = $"\"message\":{{{(messageId is null ? "" : $"\"id\":\"{messageId}\",")}" +
                      $"\"model\":\"{model}\",\"usage\":{{{string.Join(",", usage)}}}}}";

        var top = new List<string> { "\"type\":\"assistant\"" };
        if (uuid is not null) top.Add($"\"uuid\":\"{uuid}\"");
        if (session is not null) top.Add($"\"sessionId\":\"{session}\"");
        if (sessionSnake is not null) top.Add($"\"session_id\":\"{sessionSnake}\"");
        if (cwd is not null) top.Add($"\"cwd\":\"{cwd.Replace("\\", "\\\\")}\"");
        top.Add($"\"timestamp\":\"{timestamp}\"");
        if (version is not null) top.Add($"\"version\":\"{version}\"");
        top.Add(message);
        if (extraTopLevel is not null) top.Add(extraTopLevel);
        return "{" + string.Join(",", top) + "}";
    }

    private static string Transcript(TestDirectory scratch, string name, params string[] lines)
    {
        var path = Path.Combine(scratch.Root, "projects", "demo", name);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, string.Join("\n", lines) + "\n");
        return path;
    }

    [Fact(DisplayName = "one response across several lines reports one event id per line, so the store keeps one")]
    public void oneResponseAcrossSeveralLinesReportsOneEventIdPerLineSoTheStoreKeepsOne()
    {
        using var scratch = new TestDirectory();
        var line1 = Assistant("2026-06-21T10:00:03.000Z");
        var line2 = Assistant("2026-06-21T10:00:03.000Z");
        var file = Transcript(scratch, "sess-a.jsonl", line1, line2);

        var output = Adapter().Parse(file, 0, null);

        // Both lines carry the response's message id; the store's one row per
        // event id is what makes this one event, not two.
        Assert.Equal(2, output.Records.Count);
        Assert.All(output.Records, record => Assert.Equal("msg-1", record.SourceEventID));
        Assert.Equal(0, output.Records[0].Offset);
        Assert.Equal(line1.Length + 1, output.Records[1].Offset);
        Assert.Equal(2, output.LinesRead);
        Assert.Equal(new FileInfo(file).Length, output.EndOffset);
        Assert.Empty(output.Issues);
    }

    [Fact(DisplayName = "an assistant record carries every field exactly as written")]
    public void anAssistantRecordCarriesEveryFieldExactlyAsWritten()
    {
        using var scratch = new TestDirectory();
        var working = Path.Combine(scratch.Root, "work");
        Directory.CreateDirectory(working);
        var file = Transcript(scratch, "sess-a.jsonl",
            Assistant("2026-06-21T10:00:03.000Z", session: "sess-1", cwd: working));

        var output = Adapter().Parse(file, 0, null);
        var single = Assert.Single(output.Records);

        Assert.Equal("msg-1", single.SourceEventID);
        Assert.Equal("sess-1", single.SessionSourceID);
        Assert.Equal("claude-sonnet-4-5", single.RawModel);
        Assert.Equal(Seconds("2026-06-21T10:00:03Z"), single.TimestampUtcSeconds);
        // Anthropic names the uncached prompt as input; nothing is subtracted.
        Assert.Equal(1000, single.Tokens.Input);
        Assert.Equal(200, single.Tokens.CachedInput);
        Assert.Equal(50, single.Tokens.CacheWrite);
        Assert.Equal(30, single.Tokens.CacheWriteOneHour);
        Assert.Equal(30, single.Tokens.Output);
        Assert.Equal(10, single.Tokens.Reasoning);
        Assert.Equal(1230, single.Tokens.Processed);          // input + cached input + output
        Assert.Equal("standard", single.ServiceTier);
        Assert.Equal("2.1.330", single.SchemaVersion);
        Assert.Equal(ClaudeCodeAdapter.SourceType, single.SourceType);
        Assert.Equal(file, single.File);
        Assert.Equal(working, single.Project!.Path);
        Assert.Empty(output.Issues);
    }

    [Fact(DisplayName = "a timestamp without its fraction is the same moment")]
    public void aTimestampWithoutItsFractionIsTheSameMoment()
    {
        using var scratch = new TestDirectory();
        var withFraction = Transcript(scratch, "a.jsonl", Assistant("2026-06-21T10:00:03.999Z"));
        var without = Transcript(scratch, "b.jsonl", Assistant("2026-06-21T10:00:03Z"));

        var first = Assert.Single(Adapter().Parse(withFraction, 0, null).Records);
        var second = Assert.Single(Adapter().Parse(without, 0, null).Records);

        Assert.Equal(first.TimestampUtcSeconds, second.TimestampUtcSeconds);
    }

    [Fact(DisplayName = "a later snapshot of the same message reports more output")]
    public void aLaterSnapshotOfTheSameMessageReportsMoreOutput()
    {
        using var scratch = new TestDirectory();
        var file = Transcript(scratch, "sess-a.jsonl",
            Assistant("2026-06-21T10:00:03.000Z", output: "30"),
            Assistant("2026-06-21T10:00:04.000Z", output: "45"));

        var output = Adapter().Parse(file, 0, null);

        Assert.Equal(2, output.Records.Count);
        Assert.All(output.Records, record => Assert.Equal("msg-1", record.SourceEventID));
        Assert.Equal(30, output.Records[0].Tokens.Output);
        Assert.Equal(45, output.Records[1].Tokens.Output);   // storage keeps the more complete copy
    }

    [Fact(DisplayName = "EC-I1 a malformed record is a reason, not content, and the file continues")]
    public void malformedRecordIsAReasonNotContentAndTheFileContinues()
    {
        using var scratch = new TestDirectory();
        var broken = """{"type":"assistant","message":{"id":"m","usage":{"input_tokens":"many"}}}""";
        var file = Transcript(scratch, "sess-a.jsonl",
            broken,
            Assistant("2026-06-21T10:00:04.000Z", messageId: "msg-2"));

        var output = Adapter().Parse(file, 0, null);

        var single = Assert.Single(output.Records);
        Assert.Equal("msg-2", single.SourceEventID);
        var issue = Assert.Single(output.Issues);
        Assert.Equal("not a valid record: unexpected value at $.message.usage.input_tokens", issue.Reason);
        Assert.Equal(1, issue.Line);
    }

    [Fact(DisplayName = "EC-I1 a line too broken to name a field stays generic")]
    public void aLineTooBrokenToNameAFieldStaysGeneric()
    {
        using var scratch = new TestDirectory();
        var file = Transcript(scratch, "sess-a.jsonl", "this mentions \"assistant\" but is not JSON");

        var output = Adapter().Parse(file, 0, null);

        Assert.Empty(output.Records);
        var issue = Assert.Single(output.Issues);
        Assert.Equal("not a valid record: unreadable JSON", issue.Reason);
    }

    [Fact(DisplayName = "EC-I2 a final line still being written is left for the next pass")]
    public void aFinalLineStillBeingWrittenIsLeftForTheNextPass()
    {
        using var scratch = new TestDirectory();
        var path = Path.Combine(scratch.Root, "projects", "demo", "sess-a.jsonl");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var first = Assistant("2026-06-21T10:00:03.000Z", messageId: "msg-1");
        File.WriteAllText(path, first + "\n");
        var afterFirst = new FileInfo(path).Length;

        var whole = Assistant("2026-06-21T10:00:04.000Z", messageId: "msg-2");
        File.AppendAllText(path, whole[..40]);   // no newline: a line mid-write

        var firstPass = Adapter().Parse(path, 0, null);
        Assert.Single(firstPass.Records);
        Assert.Equal(afterFirst, firstPass.EndOffset);

        File.AppendAllText(path, whole[40..] + "\n");

        var secondPass = Adapter().Parse(path, firstPass.EndOffset, null);
        Assert.Single(secondPass.Records);
        Assert.Equal("msg-2", secondPass.Records[0].SourceEventID);
        Assert.Equal(new FileInfo(path).Length, secondPass.EndOffset);
    }

    [Fact(DisplayName = "EC-I5 unknown fields are ignored and the source version is kept")]
    public void unknownFieldsAreIgnoredAndTheSourceVersionIsKept()
    {
        using var scratch = new TestDirectory();
        var extra = "\"requestId\":\"r-9\",\"costUSD\":1.5,\"context\":{}";
        var line = Assistant("2026-06-21T10:00:03.000Z", extraTopLevel: extra, extraUsage: "\"web_search\":true");
        var file = Transcript(scratch, "sess-a.jsonl", line);

        var output = Adapter().Parse(file, 0, null);

        var single = Assert.Single(output.Records);
        Assert.Equal("2.1.330", single.SchemaVersion);
        Assert.Empty(output.Issues);
    }

    [Fact(DisplayName = "EC-I6 a record without a working directory has no project")]
    public void aRecordWithoutAWorkingDirectoryHasNoProject()
    {
        using var scratch = new TestDirectory();
        var file = Transcript(scratch, "sess-a.jsonl",
            Assistant("2026-06-21T10:00:03.000Z"),
            Assistant("2026-06-21T10:00:04.000Z", messageId: "msg-2", cwd: ""));

        var output = Adapter().Parse(file, 0, null);

        Assert.Equal(2, output.Records.Count);
        Assert.All(output.Records, record => Assert.Null(record.Project));
    }

    [Fact(DisplayName = "EC-I7 without a session id one is made from the file, and it never splits a dotted name")]
    public void withoutASessionIdOneIsMadeFromTheFileAndItNeverSplitsADottedName()
    {
        using var scratch = new TestDirectory();
        var camel = Transcript(scratch, "sess.v2.jsonl",
            Assistant("2026-06-21T10:00:03.000Z", session: "sess-camel", sessionSnake: "sess-snake"),
            Assistant("2026-06-21T10:00:04.000Z", messageId: "msg-2", sessionSnake: "sess-snake"),
            Assistant("2026-06-21T10:00:05.000Z", messageId: "msg-3"));

        var output = Adapter().Parse(camel, 0, null);

        Assert.Equal("sess-camel", output.Records[0].SessionSourceID);   // camelCase wins
        Assert.Equal("sess-snake", output.Records[1].SessionSourceID);   // snake_case alone still counts
        Assert.Equal("file:sess.v2", output.Records[2].SessionSourceID); // only the final extension goes
    }

    [Fact(DisplayName = "EC-I7 without a message id or uuid the event is named by the file and line")]
    public void withoutAMessageIdOrUuidTheEventIsNamedByTheFileAndLine()
    {
        using var scratch = new TestDirectory();
        var file = Transcript(scratch, "sess-a.jsonl", Assistant("2026-06-21T10:00:03.000Z", messageId: null));
        var uuidOnly = Transcript(scratch, "sess-b.jsonl",
            Assistant("2026-06-21T10:00:03.000Z", messageId: null, uuid: "u-9"));

        var bare = Assert.Single(Adapter().Parse(file, 0, null).Records);
        var withUuid = Assert.Single(Adapter().Parse(uuidOnly, 0, null).Records);

        Assert.Equal($"{file}:0", bare.SourceEventID);
        Assert.Equal("u-9", withUuid.SourceEventID);
    }

    [Fact(DisplayName = "EC-I8 absent or negative token counts are zero and recorded, never dropped")]
    public void absentOrNegativeTokenCountsAreZeroAndRecordedNeverDropped()
    {
        using var scratch = new TestDirectory();
        var file = Transcript(scratch, "sess-a.jsonl",
            Assistant("2026-06-21T10:00:03.000Z", messageId: "msg-1", input: null, cached: null,
                      thinking: null, oneHour: null),
            Assistant("2026-06-21T10:00:04.000Z", messageId: "msg-2", input: "-5", output: "-1"));

        var output = Adapter().Parse(file, 0, null);

        Assert.Equal(2, output.Records.Count);
        var first = output.Records[0];
        Assert.Equal(0, first.Tokens.Input);
        Assert.Equal(0, first.Tokens.CachedInput);
        Assert.Equal(0, first.Tokens.Reasoning);          // absent details are an older format, not a fault
        Assert.Equal(0, first.Tokens.CacheWriteOneHour);  // no cache_creation object: no one-hour part
        var second = output.Records[1];
        Assert.Equal(0, second.Tokens.Input);
        Assert.Equal(0, second.Tokens.Output);
        Assert.Equal(4, output.IssueCount);
        Assert.Contains(output.Issues,
                        issue => issue.Reason == "input_tokens absent; counted as zero" && issue.Line == 1);
        Assert.Contains(output.Issues,
                        issue => issue.Reason == "cache_read_input_tokens absent; counted as zero" && issue.Line == 1);
        Assert.Contains(output.Issues,
                        issue => issue.Reason == "input_tokens negative; counted as zero" && issue.Line == 2);
        Assert.Contains(output.Issues,
                        issue => issue.Reason == "output_tokens negative; counted as zero" && issue.Line == 2);
    }

    [Fact(DisplayName = "the one-hour part is a subset of the write, clamped to the billed total")]
    public void theOneHourPartIsASubsetOfTheWriteClampedToTheBilledTotal()
    {
        using var scratch = new TestDirectory();
        var file = Transcript(scratch, "sess-a.jsonl",
            Assistant("2026-06-21T10:00:03.000Z", messageId: "msg-1", cacheWrite: "50", oneHour: "80"));

        var output = Adapter().Parse(file, 0, null);

        var single = Assert.Single(output.Records);
        // The split occasionally does not sum to the total; the total is billed.
        Assert.Equal(50, single.Tokens.CacheWriteOneHour);
        Assert.Empty(output.Issues);
    }

    [Fact(DisplayName = "token counts out of range are a reason, not an event")]
    public void tokenCountsOutOfRangeAreAReasonNotAnEvent()
    {
        using var scratch = new TestDirectory();
        var file = Transcript(scratch, "sess-a.jsonl",
            Assistant("2026-06-21T10:00:03.000Z", messageId: "msg-1",
                      input: "9000000000000000000", output: "9000000000000000000"));

        var output = Adapter().Parse(file, 0, null);

        Assert.Empty(output.Records);
        var issue = Assert.Single(output.Issues);
        Assert.Equal("token counts out of range", issue.Reason);
    }

    [Fact(DisplayName = "a record without a timestamp is a reason, not an event")]
    public void aRecordWithoutATimestampIsAReasonNotAnEvent()
    {
        using var scratch = new TestDirectory();
        var file = Transcript(scratch, "sess-a.jsonl",
            Assistant("not a moment", messageId: "msg-1"),
            """{"type":"assistant","timestamp":"2026-06-21T10:00:04.000Z","message":{"id":"msg-2","usage":{"input_tokens":10,"cache_read_input_tokens":0,"cache_creation_input_tokens":0,"output_tokens":5}}}""");

        var output = Adapter().Parse(file, 0, null);

        Assert.Single(output.Records);
        Assert.Equal("msg-2", output.Records[0].SourceEventID);
        var issue = Assert.Single(output.Issues);
        Assert.Equal("missing or unreadable timestamp", issue.Reason);
        Assert.Equal(1, issue.Line);
    }

    [Fact(DisplayName = "EC-M5 an empty model is passed through, still counted by the model layer")]
    public void anEmptyModelIsPassedThroughStillCountedByTheModelLayer()
    {
        using var scratch = new TestDirectory();
        var file = Transcript(scratch, "sess-a.jsonl",
            Assistant("2026-06-21T10:00:03.000Z", messageId: "msg-1", model: ""));

        var output = Adapter().Parse(file, 0, null);

        var single = Assert.Single(output.Records);
        Assert.Equal("", single.RawModel);
        Assert.Empty(output.Issues);
    }

    [Fact(DisplayName = "fast speed names the fast tier whatever the recorded tier says")]
    public void fastSpeedNamesTheFastTierWhateverTheRecordedTierSays()
    {
        using var scratch = new TestDirectory();
        var file = Transcript(scratch, "sess-a.jsonl",
            Assistant("2026-06-21T10:00:03.000Z", messageId: "msg-1", tier: "standard", speed: "fast"),
            Assistant("2026-06-21T10:00:04.000Z", messageId: "msg-2", tier: "priority"),
            Assistant("2026-06-21T10:00:05.000Z", messageId: "msg-3", tier: null));

        var output = Adapter().Parse(file, 0, null);

        // Fast mode bills above the standard rate whatever the tier says.
        Assert.Equal("fast", output.Records[0].ServiceTier);
        Assert.Equal("priority", output.Records[1].ServiceTier);
        Assert.Null(output.Records[2].ServiceTier);
    }

    [Fact(DisplayName = "lines that merely mention the marker are skipped without a word")]
    public void linesThatMerelyMentionTheMarkerAreSkippedWithoutAWord()
    {
        using var scratch = new TestDirectory();
        var file = Transcript(scratch, "sess-a.jsonl",
            // A summary quoting the word carries the marker bytes: read, then
            // dropped by its type, silently.
            """{"type":"summary","summary":"the \"assistant\" replied"}""",
            // A user line without the marker is never decoded at all.
            """{"type":"user","message":{"content":"how do I cook rice"}}""",
            Assistant("2026-06-21T10:00:03.000Z", messageId: "msg-1"));

        var output = Adapter().Parse(file, 0, null);

        Assert.Single(output.Records);
        Assert.Empty(output.Issues);
        Assert.Equal(3, output.LinesRead);
    }

    [Fact(DisplayName = "EC-I12 a very large file is never loaded whole")]
    public void aVeryLargeFileIsNeverLoadedWhole()
    {
        using var scratch = new TestDirectory();
        // One line far past the reader's chunk size, without the marker: the
        // bytes are scanned and the line is never decoded.
        var filler = "not a record " + new string('x', 300_000);
        var file = Transcript(scratch, "sess-a.jsonl",
            filler,
            Assistant("2026-06-21T10:00:03.000Z", messageId: "msg-1"));

        var output = Adapter().Parse(file, 0, null);

        Assert.Single(output.Records);
        Assert.Empty(output.Issues);
        Assert.Equal(2, output.LinesRead);
    }

    [Fact(DisplayName = "every line stands alone, so state is neither needed nor kept")]
    public void everyLineStandsAloneSoStateIsNeitherNeededNorKept()
    {
        using var scratch = new TestDirectory();
        var file = Transcript(scratch, "sess-a.jsonl",
            Assistant("2026-06-21T10:00:03.000Z", messageId: "msg-1"));

        var withoutState = Adapter().Parse(file, 0, null);
        var withState = Adapter().Parse(file, 0, "anything at all");

        Assert.Equal(withoutState.Records.Count, withState.Records.Count);
        Assert.Null(withState.EndState);
        Assert.Null(withoutState.EndState);
    }

    [Fact(DisplayName = "EC-I11 a provider that was never installed is a state, not an error")]
    public void aProviderThatWasNeverInstalledIsAStateNotAnError()
    {
        var adapter = new ClaudeCodeAdapter(
            [Path.Combine(Path.GetTempPath(), "burnline-absent", Guid.NewGuid().ToString("N"))],
            new ProjectIdentityResolver(), NoEnvironment);

        Assert.Equal(ProviderDetectionKind.NotInstalled, adapter.Detect().Kind);
        Assert.Empty(adapter.WatchedDirectories());
        Assert.Empty(adapter.SourceFiles());
    }

    [Fact(DisplayName = "an existing projects directory is watched, installed and read")]
    public void anExistingProjectsDirectoryIsWatchedInstalledAndRead()
    {
        using var scratch = new TestDirectory();
        var adapter = new ClaudeCodeAdapter([$"{scratch.Root}\\claude\\projects"], new ProjectIdentityResolver(),
                                            NoEnvironment);
        var projects = Path.Combine(scratch.Root, "claude", "projects");
        Directory.CreateDirectory(projects);

        var detection = adapter.Detect();
        Assert.Equal(ProviderDetectionKind.Installed, detection.Kind);
        Assert.Equal(projects, detection.DataDirectory);
        Assert.Equal([projects], adapter.WatchedDirectories());
    }

    [Fact(DisplayName = "the home comes from CLAUDE_CONFIG_DIR when it is set")]
    public void theHomeComesFromClaudeConfigDirWhenItIsSet()
    {
        using var scratch = new TestDirectory();
        var environment = new Dictionary<string, string?> { ["CLAUDE_CONFIG_DIR"] = $"{scratch.Root}\\elsewhere" };
        var adapter = new ClaudeCodeAdapter(null, new ProjectIdentityResolver(), environment);
        var projects = Path.Combine(scratch.Root, "elsewhere", "projects");
        Directory.CreateDirectory(projects);
        File.WriteAllText(Path.Combine(projects, "sess-a.jsonl"),
                          Assistant("2026-06-21T10:00:03.000Z") + "\n");

        Assert.Single(adapter.SourceFiles());
        Assert.Equal(ProviderDetectionKind.Installed, adapter.Detect().Kind);
    }

    [Fact(DisplayName = "subagent transcripts are history too, and only .jsonl files are")]
    public void subagentTranscriptsAreHistoryTooAndOnlyJsonlFilesAre()
    {
        using var scratch = new TestDirectory();
        var projects = Path.Combine(scratch.Root, "projects");
        var session = Path.Combine(projects, "demo", "sess-a.jsonl");
        var subagent = Path.Combine(projects, "demo", "sess-a", "subagents", "sub-1.jsonl");
        Directory.CreateDirectory(Path.GetDirectoryName(subagent)!);
        File.WriteAllText(session, Assistant("2026-06-21T10:00:03.000Z") + "\n");
        File.WriteAllText(subagent, Assistant("2026-06-21T10:00:04.000Z", messageId: "msg-2") + "\n");
        File.WriteAllText(Path.Combine(projects, "demo", "stray.JSONL"), "nothing");
        File.WriteAllText(Path.Combine(projects, "demo", "notes.txt"), "nothing");

        var files = new ClaudeCodeAdapter([scratch.Root], new ProjectIdentityResolver(), NoEnvironment)
            .SourceFiles();

        Assert.Equal([session, subagent], files);
    }
}
