//
//  LineReaderTests.cs
//  Burnline (Windows port)
//
//  Copyright (C) 2026 Challapalli Harshavardhan Reddy
//  Licensed under the GNU Affero General Public License v3. See LICENSE and NOTICE.
//

using System.Text;
using BurnlineProviders.Reading;
using Xunit;

namespace BurnlineProvidersTests.Reading;

public sealed class LineReaderTests
{
    private static string Scratch(TestDirectory directory, string name, string content)
    {
        var path = Path.Combine(directory.Root, name);
        File.WriteAllText(path, content);
        return path;
    }

    [Fact(DisplayName = "lines carry their byte offsets and one-based numbers")]
    public void lines_carry_their_byte_offsets_and_one_based_numbers()
    {
        using var directory = new TestDirectory();
        var file = Scratch(directory, "rollout.jsonl", "aa\nbbb\ncc\n");

        var lines = new List<LineReader.Line>();
        var pass = LineReader.Read(file, 0, null, lines.Add);

        Assert.Equal(new long[] { 0, 3, 7 }, lines.Select(line => line.Offset));
        Assert.Equal(new[] { 1, 2, 3 }, lines.Select(line => line.Number));
        Assert.Equal(new long[] { 0, 3, 7 }, lines.Select(line => line.Offset));
        Assert.Equal(10, pass.EndOffset);
        Assert.Equal(3, pass.Lines);
        Assert.Equal("bbb"u8.ToArray(), lines[1].Bytes);
    }

    [Fact(DisplayName = "a final line without its newline is not returned")]
    public void a_final_line_without_its_newline_is_not_returned()
    {
        using var directory = new TestDirectory();
        var file = Scratch(directory, "rollout.jsonl", "aa\nbb");

        var lines = new List<LineReader.Line>();
        var pass = LineReader.Read(file, 0, null, lines.Add);

        Assert.Single(lines);
        Assert.Equal(3, pass.EndOffset);   // just past the complete line
    }

    [Fact(DisplayName = "the next pass picks the line up once its newline arrives")]
    public void the_next_pass_picks_the_line_up_once_its_newline_arrives()
    {
        using var directory = new TestDirectory();
        var file = Scratch(directory, "rollout.jsonl", "aa\nbb");

        var first = LineReader.Read(file, 0, null, _ => { });
        using (var stream = new FileStream(file, FileMode.Append))
            stream.WriteByte((byte)'\n');
        var lines = new List<LineReader.Line>();
        var second = LineReader.Read(file, first.EndOffset, null, lines.Add);

        Assert.Single(lines);
        Assert.Equal(first.EndOffset, lines[0].Offset);
        Assert.Equal(1, lines[0].Number);   // numbers count from the pass, not the file
        Assert.Equal(first.EndOffset + 3, second.EndOffset);
    }

    [Fact(DisplayName = "an empty file reads nothing")]
    public void an_empty_file_reads_nothing()
    {
        using var directory = new TestDirectory();
        var file = Scratch(directory, "rollout.jsonl", "");

        var pass = LineReader.Read(file, 0, null, _ => Assert.Fail("no line to hand over"));

        Assert.Equal(0, pass.EndOffset);
        Assert.Equal(0, pass.Lines);
    }

    [Fact(DisplayName = "a selection gates which lines are handed over, while every line still counts")]
    public void a_selection_gates_which_lines_are_handed_over_while_every_line_still_counts()
    {
        using var directory = new TestDirectory();
        var file = Scratch(directory, "rollout.jsonl", "keep one\nskip\nkeep two\nskip\n");

        var lines = new List<LineReader.Line>();
        var pass = LineReader.Read(file, 0,
            line => Encoding.UTF8.GetString(line).StartsWith("keep"),
            lines.Add);

        Assert.Equal(["keep one", "keep two"], lines.Select(line => Encoding.UTF8.GetString(line.Bytes)));
        Assert.Equal(4, pass.Lines);   // the skipped lines were still passed
    }

    [Fact(DisplayName = "a line far longer than a chunk is delivered whole")]
    public void a_line_far_longer_than_a_chunk_is_delivered_whole()
    {
        using var directory = new TestDirectory();
        var filler = new string('x', (int)(2.5 * LineReader.ChunkSize));
        var file = Scratch(directory, "rollout.jsonl", $"{{\"pad\":\"{filler}\"}}\n");

        var lines = new List<LineReader.Line>();
        var pass = LineReader.Read(file, 0, null, lines.Add);

        var expected = Encoding.UTF8.GetByteCount($"{{\"pad\":\"{filler}\"}}") + 1;
        Assert.Single(lines);
        Assert.Equal(expected, lines[0].Bytes.Length + 1);
        Assert.Equal(expected, pass.EndOffset);
    }

    [Fact(DisplayName = "a line ending exactly at a chunk boundary is not split")]
    public void a_line_ending_exactly_at_a_chunk_boundary_is_not_split()
    {
        using var directory = new TestDirectory();
        var head = new string('a', LineReader.ChunkSize - 1);
        var file = Scratch(directory, "rollout.jsonl", $"{head}\nsecond\n");

        var lines = new List<LineReader.Line>();
        var pass = LineReader.Read(file, 0, null, lines.Add);

        Assert.Equal(2, pass.Lines);
        Assert.Equal(LineReader.ChunkSize - 1, lines[0].Bytes.Length);
        Assert.Equal("second"u8.ToArray(), lines[1].Bytes);
    }
}
