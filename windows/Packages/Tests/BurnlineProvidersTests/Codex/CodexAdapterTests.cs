//
//  CodexAdapterTests.cs
//  Burnline (Windows port)
//
//  Copyright (C) 2026 Challapalli Harshavardhan Reddy
//  Licensed under the GNU Affero General Public License v3. See LICENSE and NOTICE.
//

using System.Globalization;
using BurnlineCore.Models;
using BurnlineProviders.Codex;
using BurnlineProviders.Identity;
using Xunit;
using ZstdSharp;

namespace BurnlineProvidersTests.Codex;

public sealed class CodexAdapterTests
{
    private static readonly IReadOnlyDictionary<string, string?> NoEnvironment = new Dictionary<string, string?>();

    private static CodexAdapter Adapter() => new(null, new ProjectIdentityResolver(), NoEnvironment);

    /// <summary>Every invented fixture is assembled here, so no test quotes
    /// anything but its own made-up data.</summary>
    private static string Line(string timestamp, string type, string payload) =>
        $$$$"""{"timestamp":"{{{{timestamp}}}}","type":"{{{{type}}}}","payload":{{{{payload}}}}}""";

    private static string Rollout(TestDirectory scratch, string name, params string[] lines)
    {
        var path = Path.Combine(scratch.Root, name);
        File.WriteAllText(path, string.Join("\n", lines) + "\n");
        return path;
    }

    private static long Seconds(string moment) =>
        DateTimeOffset.Parse(moment, CultureInfo.InvariantCulture).ToUnixTimeSeconds();

    private static string SessionMeta(string id, string? session = null, string? cwd = null, string? model = null,
                                       string? forkedFrom = null, string timestamp = "2026-06-21T10:00:00.000Z",
                                       string version = "0.45.0")
    {
        var fields = new List<string> { $"\"id\":\"{id}\"" };
        if (session is not null) fields.Add($"\"session_id\":\"{session}\"");
        if (cwd is not null) fields.Add($"\"cwd\":\"{cwd.Replace("\\", "/")}\"");
        if (model is not null) fields.Add($"\"base_instructions\":{{\"provenance\":{{\"model\":\"{model}\"}}}}");
        if (forkedFrom is not null) fields.Add($"\"forked_from_id\":\"{forkedFrom}\"");
        fields.Add($"\"cli_version\":\"{version}\"");
        return Line(timestamp, "session_meta", $"{{\"type\":\"session_meta\",{string.Join(",", fields)}}}");
    }

    private static string TurnContext(string? model, string timestamp = "2026-06-21T10:00:01.000Z")
    {
        var payload = model is null
            ? """{"type":"turn_context"}"""
            : $$"""{"type":"turn_context","model":"{{model}}"}""";
        return Line(timestamp, "turn_context", payload);
    }

    private static string Record(string responseId, string timestamp,
                                 string input = "1000", string cached = "200", string cacheWrite = "50",
                                 string output = "30", string reasoning = "10") =>
        Line(timestamp, "token_usage_record",
             $$$$"""{"type":"token_usage_record","response_id":"{{{{responseId}}}}","usage":{"input_tokens":{{{{input}}}},"cached_input_tokens":{{{{cached}}}},"cache_write_input_tokens":{{{{cacheWrite}}}},"output_tokens":{{{{output}}}},"reasoning_output_tokens":{{{{reasoning}}}}}}""");

    private static string TokenCount(string timestamp, string? total, string input, string output,
                                     string? cached = null)
    {
        var info = new List<string>();
        if (total is not null) info.Add($"\"total_token_usage\":{{\"total_tokens\":{total}}}");
        var last = new List<string> { $"\"input_tokens\":{input}" };
        if (cached is not null) last.Add($"\"cached_input_tokens\":{cached}");
        last.Add($"\"output_tokens\":{output}");
        info.Add($"\"last_token_usage\":{{{string.Join(",", last)}}}");
        return Line(timestamp, "event_msg", $"{{\"type\":\"token_count\",\"info\":{{{string.Join(",", info)}}}}}");
    }

    private static string CompressedRollout(TestDirectory scratch, string name, string content)
    {
        var path = Path.Combine(scratch.Root, name);
        using (var output = File.Create(path))
        using (var compressor = new CompressionStream(output, leaveOpen: true))
            compressor.Write(System.Text.Encoding.UTF8.GetBytes(content));
        return path;
    }

    [Fact(DisplayName = "a token usage record is the event, carrying the model in force and the tier applied")]
    public void a_token_usage_record_is_the_event_carrying_the_model_in_force_and_the_tier_applied()
    {
        using var scratch = new TestDirectory();
        var working = Path.Combine(scratch.Root, "demo");
        Directory.CreateDirectory(working);
        var file = Rollout(scratch, "rollout-2026-06-21T10-00-00-abc.jsonl",
            SessionMeta("thread-1", session: "sess-1", cwd: working, model: "gpt-5.1"),
            TurnContext("gpt-5.2"),
            Line("2026-06-21T10:00:02.000Z", "event_msg",
                 """{"type":"thread_settings_applied","thread_settings":{"service_tier":"priority"}}"""),
            Record("resp-1", "2026-06-21T10:00:03.000Z"));

        var output = Adapter().Parse(file, 0, null);

        var single = Assert.Single(output.Records);
        Assert.Equal("resp-1", single.SourceEventID);
        Assert.Equal("sess-1", single.SessionSourceID);
        Assert.Equal("gpt-5.2", single.RawModel);            // the turn's model stands in for the record's
        Assert.Equal("priority", single.ServiceTier);
        Assert.Equal("0.45.0", single.SchemaVersion);
        Assert.Equal(CodexAdapter.SourceType, single.SourceType);
        Assert.Equal(Seconds("2026-06-21T10:00:03Z"), single.TimestampUtcSeconds);
        Assert.Equal(750, single.Tokens.Input);              // 1000 prompt - 200 cached - 50 cache write
        Assert.Equal(200, single.Tokens.CachedInput);
        Assert.Equal(50, single.Tokens.CacheWrite);
        Assert.Equal(30, single.Tokens.Output);
        Assert.Equal(10, single.Tokens.Reasoning);
        Assert.Equal(980, single.Tokens.Processed);          // input + cached input + output
        Assert.Equal(working, single.Project!.Path);
        Assert.Empty(output.Issues);
        Assert.Equal(4, output.LinesRead);
        Assert.Equal(new FileInfo(file).Length, output.EndOffset);
    }

    [Fact(DisplayName = "EC-I5 unknown fields are ignored, and the cli version is kept as the schema version")]
    public void unknown_fields_are_ignored_and_the_cli_version_is_kept_as_the_schema_version()
    {
        using var scratch = new TestDirectory();
        var file = Rollout(scratch, "rollout-x.jsonl",
            SessionMeta("thread-1", version: "0.99.0"),
            Line("2026-06-21T10:00:01.000Z", "token_usage_record",
                 """{"type":"token_usage_record","future_field":{"nested":true},"response_id":"resp-1","usage":{"input_tokens":10,"cached_input_tokens":0,"output_tokens":5}}"""));

        var output = Adapter().Parse(file, 0, null);

        Assert.Equal("0.99.0", Assert.Single(output.Records).SchemaVersion);
        Assert.Empty(output.Issues);   // cache_write and reasoning absent is an older format, not a fault
    }

    [Fact(DisplayName = "EC-I1 a malformed record of a read type is skipped with its reason, and parsing continues")]
    public void a_malformed_record_of_a_read_type_is_skipped_with_its_reason_and_parsing_continues()
    {
        using var scratch = new TestDirectory();
        var file = Rollout(scratch, "rollout-x.jsonl",
            Line("2026-06-21T10:00:00.000Z", "token_usage_record",
                 """{"type":"token_usage_record","response_id":"bad","usage":{"input_tokens":"oops"}}"""),
            Record("resp-2", "2026-06-21T10:00:01.000Z"));

        var output = Adapter().Parse(file, 0, null);

        Assert.Equal("resp-2", Assert.Single(output.Records).SourceEventID);
        var issue = Assert.Single(output.Issues);
        Assert.Equal(1, issue.Line);
        Assert.StartsWith("not a valid record", issue.Reason);
        Assert.Contains("$.payload.usage.input_tokens", issue.Reason);
    }

    [Fact(DisplayName = "a line of an unread type that mentions a marker word is none of our business")]
    public void a_line_of_an_unread_type_that_mentions_a_marker_word_is_none_of_our_business()
    {
        using var scratch = new TestDirectory();
        var file = Rollout(scratch, "rollout-x.jsonl",
            """{"timestamp":"2026-06-21T10:00:00.000Z","type":"response_item","payload":{"type":"agent_message","message":"the token_count field is documented here"}}""");

        var output = Adapter().Parse(file, 0, null);

        Assert.Empty(output.Records);
        Assert.Empty(output.Issues);
        Assert.Equal(1, output.LinesRead);   // it was a line, just not ours
    }

    [Fact(DisplayName = "EC-I2 a final line without its newline is left for the next pass")]
    public void a_final_line_without_its_newline_is_left_for_the_next_pass()
    {
        using var scratch = new TestDirectory();
        var path = Path.Combine(scratch.Root, "rollout-x.jsonl");
        var complete = SessionMeta("thread-1") + "\n" + Record("resp-1", "2026-06-21T10:00:03.000Z") + "\n";
        var partial = Record("resp-2", "2026-06-21T10:00:04.000Z");
        File.WriteAllText(path, complete + partial);

        var first = Adapter().Parse(path, 0, null);

        Assert.Equal("resp-1", Assert.Single(first.Records).SourceEventID);
        Assert.Equal(System.Text.Encoding.UTF8.GetByteCount(complete), first.EndOffset);

        using (var stream = new FileStream(path, FileMode.Append))
            stream.WriteByte((byte)'\n');
        var second = Adapter().Parse(path, first.EndOffset, first.EndState);

        Assert.Equal("resp-2", Assert.Single(second.Records).SourceEventID);
    }

    [Fact(DisplayName = "EC-I6 and EC-I7 a record names its own session, or the file stands in")]
    public void a_record_names_its_own_session_or_the_file_stands_in()
    {
        using var scratch = new TestDirectory();
        var file = Rollout(scratch, "rollout-2026-06-21T10-00-00-xyz.jsonl",
            Line("2026-06-21T10:00:00.000Z", "token_usage_record",
                 """{"type":"token_usage_record","session_id":"explicit-session","response_id":"resp-1","usage":{"input_tokens":10,"output_tokens":5}}"""),
            Line("2026-06-21T10:00:01.000Z", "token_usage_record",
                 """{"type":"token_usage_record","response_id":"resp-2","usage":{"input_tokens":10,"output_tokens":5}}"""));

        var output = Adapter().Parse(file, 0, null);

        Assert.Equal("explicit-session", output.Records[0].SessionSourceID);
        Assert.Equal("file:rollout-2026-06-21T10-00-00-xyz", output.Records[1].SessionSourceID);
        Assert.Null(output.Records[0].Project);   // no working directory was ever named
        Assert.Null(output.Records[1].Project);
    }

    [Fact(DisplayName = "EC-I8 an absent token count is zero with a parser error, and a negative one likewise")]
    public void an_absent_token_count_is_zero_with_a_parser_error_and_a_negative_one_likewise()
    {
        using var scratch = new TestDirectory();
        var file = Rollout(scratch, "rollout-x.jsonl",
            Line("2026-06-21T10:00:00.000Z", "token_usage_record",
                 """{"type":"token_usage_record","response_id":"resp-1","usage":{"output_tokens":25,"cached_input_tokens":-5}}"""));

        var output = Adapter().Parse(file, 0, null);

        var single = Assert.Single(output.Records);
        Assert.Equal(0, single.Tokens.Input);
        Assert.Equal(0, single.Tokens.CachedInput);
        Assert.Equal(25, single.Tokens.Output);
        Assert.Equal(2, output.Issues.Count);
        Assert.Equal("input_tokens absent; counted as zero", output.Issues[0].Reason);
        Assert.Equal("cached_input_tokens negative; counted as zero", output.Issues[1].Reason);
    }

    [Fact(DisplayName = "EC-I8 cached parts exceeding the input count the input as zero")]
    public void cached_parts_exceeding_the_input_count_the_input_as_zero()
    {
        using var scratch = new TestDirectory();
        var file = Rollout(scratch, "rollout-x.jsonl",
            Record("resp-1", "2026-06-21T10:00:00.000Z", input: "5", cached: "10", cacheWrite: "2"));

        var output = Adapter().Parse(file, 0, null);

        var single = Assert.Single(output.Records);
        Assert.Equal(0, single.Tokens.Input);
        Assert.Equal(10, single.Tokens.CachedInput);
        Assert.Equal(2, single.Tokens.CacheWrite);
        Assert.Equal("cached parts exceed input_tokens; input counted as zero", Assert.Single(output.Issues).Reason);
    }

    [Fact(DisplayName = "a record with no readable timestamp is skipped")]
    public void a_record_with_no_readable_timestamp_is_skipped()
    {
        using var scratch = new TestDirectory();
        var file = Rollout(scratch, "rollout-x.jsonl",
            Line("not a timestamp", "token_usage_record",
                 """{"type":"token_usage_record","response_id":"resp-1","usage":{"input_tokens":10,"output_tokens":5}}"""));

        var output = Adapter().Parse(file, 0, null);

        Assert.Empty(output.Records);
        Assert.Equal("missing or unreadable timestamp", Assert.Single(output.Issues).Reason);
    }

    [Fact(DisplayName = "token_count lines are ignored wherever usage records exist")]
    public void token_count_lines_are_ignored_wherever_usage_records_exist()
    {
        using var scratch = new TestDirectory();
        var file = Rollout(scratch, "rollout-x.jsonl",
            SessionMeta("thread-1"),
            Record("resp-1", "2026-06-21T10:00:01.000Z"),
            TokenCount("2026-06-21T10:00:01.100Z", total: "999", input: "40", output: "20"));

        var output = Adapter().Parse(file, 0, null);

        Assert.Equal("resp-1", Assert.Single(output.Records).SourceEventID);
    }

    [Fact(DisplayName = "a token_count request in a file without records is the event")]
    public void a_token_count_request_in_a_file_without_records_is_the_event()
    {
        using var scratch = new TestDirectory();
        var file = Rollout(scratch, "rollout-x.jsonl",
            SessionMeta("thread-1", session: "sess-1"),
            TokenCount("2026-06-21T10:00:02.000Z", total: "100", input: "10", output: "5"));

        var output = Adapter().Parse(file, 0, null);

        var single = Assert.Single(output.Records);
        Assert.Equal("thread-1:2026-06-21T10:00:02.000Z:100", single.SourceEventID);
        Assert.Equal("sess-1", single.SessionSourceID);
        Assert.Equal(10, single.Tokens.Input);
        Assert.Equal(5, single.Tokens.Output);
    }

    [Fact(DisplayName = "a re-emitted running total is not a second request")]
    public void a_re_emitted_running_total_is_not_a_second_request()
    {
        using var scratch = new TestDirectory();
        var file = Rollout(scratch, "rollout-x.jsonl",
            SessionMeta("thread-1"),
            TokenCount("2026-06-21T10:00:02.000Z", total: "100", input: "10", output: "5"),
            // The same total with a different breakdown: still a re-emission.
            TokenCount("2026-06-21T10:00:02.300Z", total: "100", input: "12", output: "6"));

        var output = Adapter().Parse(file, 0, null);

        Assert.Single(output.Records);
    }

    [Fact(DisplayName = "a context-size report with no input and no output is not a request")]
    public void a_context_size_report_with_no_input_and_no_output_is_not_a_request()
    {
        using var scratch = new TestDirectory();
        var file = Rollout(scratch, "rollout-x.jsonl",
            SessionMeta("thread-1"),
            TokenCount("2026-06-21T10:00:02.000Z", total: "50", input: "0", output: "0"),
            // The baseline it set does not swallow the next real request.
            TokenCount("2026-06-21T10:00:03.000Z", total: "100", input: "10", output: "5"));

        var output = Adapter().Parse(file, 0, null);

        Assert.Equal("thread-1:2026-06-21T10:00:03.000Z:100",
            Assert.Single(output.Records).SourceEventID);
    }

    [Fact(DisplayName = "a forked thread's copied history is not counted, and its own requests are")]
    public void a_forked_thread_s_copied_history_is_not_counted_and_its_own_requests_are()
    {
        using var scratch = new TestDirectory();
        var file = Rollout(scratch, "rollout-x.jsonl",
            SessionMeta("thread-1", session: "sess-1", forkedFrom: "parent-1", timestamp: "2026-06-21T10:00:00.000Z"),
            // A burst of copied lines, a few hundred milliseconds apart.
            TokenCount("2026-06-21T10:00:00.100Z", total: "500", input: "300", output: "150"),
            TokenCount("2026-06-21T10:00:00.400Z", total: "600", input: "350", output: "180"),
            // The thread's own first request, seconds after the copy ended.
            TokenCount("2026-06-21T10:00:05.000Z", total: "700", input: "20", output: "8"));

        var output = Adapter().Parse(file, 0, null);

        var single = Assert.Single(output.Records);
        Assert.Equal("thread-1:2026-06-21T10:00:05.000Z:700", single.SourceEventID);
        Assert.Equal(20, single.Tokens.Input);
        Assert.Equal(8, single.Tokens.Output);
    }

    [Fact(DisplayName = "the oldest format, with no running total, repeats by usage equality")]
    public void the_oldest_format_with_no_running_total_repeats_by_usage_equality()
    {
        using var scratch = new TestDirectory();
        var file = Rollout(scratch, "rollout-x.jsonl",
            SessionMeta("thread-1"),
            TokenCount("2026-06-21T10:00:02.000Z", total: null, input: "10", output: "5"),
            TokenCount("2026-06-21T10:00:03.000Z", total: null, input: "10", output: "5"));

        var output = Adapter().Parse(file, 0, null);

        Assert.Single(output.Records);
    }

    [Fact(DisplayName = "EC-I12 a zstd-compressed rollout is read whole, from its start, whatever the offset")]
    public void a_zstd_compressed_rollout_is_read_whole_from_its_start_whatever_the_offset()
    {
        using var scratch = new TestDirectory();
        var content = SessionMeta("thread-1", session: "sess-1") + "\n"
                     + TurnContext("gpt-5.2") + "\n"
                     + Record("resp-1", "2026-06-21T10:00:03.000Z") + "\n";
        var file = CompressedRollout(scratch, "rollout-2026-06-21T10-00-00-abc.jsonl.zst", content);

        var output = Adapter().Parse(file, offset: 999_999, state: "irrelevant for a compressed file");

        var single = Assert.Single(output.Records);
        Assert.Equal("resp-1", single.SourceEventID);
        Assert.Equal("gpt-5.2", single.RawModel);
        Assert.Equal(System.Text.Encoding.UTF8.GetByteCount(content), output.EndOffset);
        Assert.Equal(3, output.LinesRead);
    }

    [Fact(DisplayName = "the selection window leaves long unread lines alone, and still searches a line whose type sits beyond it")]
    public void the_selection_window_leaves_long_unread_lines_alone_and_still_searches_a_line_whose_type_sits_beyond_it()
    {
        using var scratch = new TestDirectory();
        var filler = new string('x', 2_000);
        var pad = new string('y', 2_000);
        var file = Rollout(scratch, "rollout-x.jsonl",
            // The marker word sits far beyond the window, and the head already
            // shows two type keys, so the line is left alone.
            $$$$"""{"type":"response_item","payload":{"type":"agent_message","message":"{{{{filler}}}} and the word token_usage_record appears here"}}""",
            // No type key in the head at all: the whole line is searched, and
            // the record far inside is found.
            $$$$"""{"pad":"{{{{pad}}}}","timestamp":"2026-06-21T10:00:03.000Z","type":"token_usage_record","payload":{"type":"token_usage_record","response_id":"resp-late","usage":{"input_tokens":7,"cached_input_tokens":0,"output_tokens":3}}}""");

        var output = Adapter().Parse(file, 0, null);

        Assert.Equal(2, output.LinesRead);
        Assert.Equal("resp-late", Assert.Single(output.Records).SourceEventID);
        Assert.Empty(output.Issues);
    }

    [Fact(DisplayName = "the resume state carries the model in force across passes")]
    public void the_resume_state_carries_the_model_in_force_across_passes()
    {
        using var scratch = new TestDirectory();
        var path = Path.Combine(scratch.Root, "rollout-x.jsonl");
        var head = SessionMeta("thread-1", session: "sess-1") + "\n" + TurnContext("gpt-5.2") + "\n";
        File.WriteAllText(path, head);

        var first = Adapter().Parse(path, 0, null);
        Assert.Empty(first.Records);
        Assert.NotNull(first.EndState);
        Assert.Contains("gpt-5.2", first.EndState);

        File.AppendAllText(path, Record("resp-1", "2026-06-21T10:00:03.000Z") + "\n");
        var second = Adapter().Parse(path, first.EndOffset, first.EndState);

        var single = Assert.Single(second.Records);
        Assert.Equal("resp-1", single.SourceEventID);
        Assert.Equal("gpt-5.2", single.RawModel);   // in force from the state, not re-read from the head
        Assert.Equal("sess-1", single.SessionSourceID);
    }

    [Fact(DisplayName = "a pass that resumes mid-file with no state starts the file over")]
    public void a_pass_that_resumes_mid_file_with_no_state_starts_the_file_over()
    {
        using var scratch = new TestDirectory();
        var path = Path.Combine(scratch.Root, "rollout-x.jsonl");
        File.WriteAllText(path, SessionMeta("thread-1") + "\n" + Record("resp-1", "2026-06-21T10:00:03.000Z") + "\n");
        var whole = new FileInfo(path).Length;
        var first = Adapter().Parse(path, 0, null);

        // A state no adapter could have written: not even JSON, so the pass
        // cannot know the model in force and starts the file over.
        var second = Adapter().Parse(path, offset: first.EndOffset, state: "{ not a json at all");

        Assert.Equal("resp-1", Assert.Single(second.Records).SourceEventID);
        Assert.Equal(whole, second.EndOffset);
    }

    [Fact(DisplayName = "the first session meta wins, and a forked subagent's copied meta does not displace it")]
    public void the_first_session_meta_wins_and_a_forked_subagent_s_copied_meta_does_not_displace_it()
    {
        using var scratch = new TestDirectory();
        var file = Rollout(scratch, "rollout-x.jsonl",
            // The subagent's own meta, with the parent it was forked from.
            SessionMeta("sub-1", session: "sub-sess", cwd: "C:/work/demo", model: "gpt-5.1", forkedFrom: "parent-1"),
            // The parent's meta, copied after it.
            SessionMeta("parent-1", session: "parent-sess", cwd: "C:/other", model: "other-model", version: "9.9.9"),
            // No response id: the event id falls back to the thread and offset.
            Line("2026-06-21T10:00:02.000Z", "token_usage_record",
                 """{"type":"token_usage_record","usage":{"input_tokens":10,"output_tokens":5}}"""));

        var output = Adapter().Parse(file, 0, null);

        var single = Assert.Single(output.Records);
        Assert.Equal("sub-sess", single.SessionSourceID);
        Assert.Equal("gpt-5.1", single.RawModel);
        Assert.Equal("0.45.0", single.SchemaVersion);
        Assert.EndsWith($":{single.Offset}", single.SourceEventID);   // thread-1's id, at the record's offset
        Assert.StartsWith("sub-1:", single.SourceEventID);
    }

    [Fact(DisplayName = "EC-I11 a machine without a Codex home reports not installed, and watches nothing")]
    public void a_machine_without_a_codex_home_reports_not_installed_and_watches_nothing()
    {
        using var scratch = new TestDirectory();
        var environment = new Dictionary<string, string?> { ["CODEX_HOME"] = Path.Combine(scratch.Root, "nowhere") };
        var adapter = new CodexAdapter(null, null, environment);

        Assert.Equal(ProviderDetectionKind.NotInstalled, adapter.Detect().Kind);
        Assert.Empty(adapter.WatchedDirectories());
        Assert.Empty(adapter.SourceFiles());
    }

    [Fact(DisplayName = "source files list rollouts and archives in a stable order")]
    public void source_files_list_rollouts_and_archives_in_a_stable_order()
    {
        using var scratch = new TestDirectory();
        var home = Path.Combine(scratch.Root, "codex");
        Directory.CreateDirectory(Path.Combine(home, "sessions", "2026", "06", "21"));
        Directory.CreateDirectory(Path.Combine(home, "archived_sessions"));
        File.WriteAllText(Path.Combine(home, "sessions", "2026", "06", "21", "b.jsonl"), "{}\n");
        File.WriteAllText(Path.Combine(home, "sessions", "2026", "06", "21", "notes.txt"), "not a rollout");
        File.WriteAllText(Path.Combine(home, "archived_sessions", "a.jsonl.zst"), "compressed");
        var environment = new Dictionary<string, string?> { ["CODEX_HOME"] = home };

        var adapter = new CodexAdapter(null, null, environment);

        Assert.Equal(ProviderDetectionKind.Installed, adapter.Detect().Kind);
        Assert.Equal(Path.Combine(home, "sessions"), adapter.Detect().DataDirectory);
        Assert.Equal([Path.Combine(home, "sessions"), Path.Combine(home, "archived_sessions")],
            adapter.WatchedDirectories());
        Assert.Equal([Path.Combine(home, "archived_sessions", "a.jsonl.zst"),
                      Path.Combine(home, "sessions", "2026", "06", "21", "b.jsonl")],
            adapter.SourceFiles());
    }
}
