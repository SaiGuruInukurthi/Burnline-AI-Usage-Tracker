//
//  ZstdStreamTests.cs
//  Burnline (Windows port)
//
//  Copyright (C) 2026 Challapalli Harshavardhan Reddy
//  Licensed under the GNU Affero General Public License v3. See LICENSE and NOTICE.
//

using System.Text;
using BurnlineProviders.Reading;
using ZstdSharp;
using Xunit;

namespace BurnlineProvidersTests.Reading;

public sealed class ZstdStreamTests
{
    private static string Compressed(TestDirectory directory, string name, params byte[][] frames)
    {
        var path = Path.Combine(directory.Root, name);
        using (var output = File.Create(path))
        {
            foreach (var frame in frames)
                using (var compressor = new CompressionStream(output, leaveOpen: true))
                    compressor.Write(frame);
        }
        return path;
    }

    private static byte[] Decompressed(string path)
    {
        using var stream = new ZstdStream(path);
        var pieces = new List<byte[]>();
        while (stream.Next() is { } chunk)
            pieces.Add(chunk);
        return pieces.SelectMany(piece => piece).ToArray();
    }

    [Fact(DisplayName = "a round trip returns the original bytes, chunk at a time")]
    public void a_round_trip_returns_the_original_bytes_chunk_at_a_time()
    {
        using var directory = new TestDirectory();
        var payload = Encoding.UTF8.GetBytes("one\ntwo\nthree\n");

        var path = Compressed(directory, "rollout.jsonl.zst", payload);

        Assert.Equal(payload, Decompressed(path));
    }

    [Fact(DisplayName = "a frame cut short is an error naming truncation, not a silent end")]
    public void a_frame_cut_short_is_an_error_naming_truncation_not_a_silent_end()
    {
        using var directory = new TestDirectory();
        var payload = Encoding.UTF8.GetBytes(string.Concat(Enumerable.Repeat("the same line again\n", 10_000)));
        var path = Compressed(directory, "rollout.jsonl.zst", payload);

        // Cut the compressed file inside its frame.
        var whole = File.ReadAllBytes(path);
        File.WriteAllBytes(path, whole[..(whole.Length - 8)]);

        using var stream = new ZstdStream(path);
        var error = Assert.Throws<ZstdStreamException>(() => { while (stream.Next() is { }) { } });
        Assert.True(error.Truncated);
    }

    [Fact(DisplayName = "bytes that are not zstd are refused as invalid")]
    public void bytes_that_are_not_zstd_are_refused_as_invalid()
    {
        using var directory = new TestDirectory();
        var path = Path.Combine(directory.Root, "not-zstd.zst");
        File.WriteAllText(path, "this is not a zstd file");

        using var stream = new ZstdStream(path);
        var error = Assert.Throws<ZstdStreamException>(() => stream.Next());
        Assert.False(error.Truncated);
    }

    [Fact(DisplayName = "concatenated frames are read as one stream")]
    public void concatenated_frames_are_read_as_one_stream()
    {
        using var directory = new TestDirectory();
        var first = Encoding.UTF8.GetBytes("first frame\n");
        var second = Encoding.UTF8.GetBytes("second frame\n");

        var path = Compressed(directory, "rollout.jsonl.zst", first, second);

        Assert.Equal(first.Concat(second).ToArray(), Decompressed(path));
    }

    [Fact(DisplayName = "a frame of nothing decompresses to nothing, without an error")]
    public void a_frame_of_nothing_decompresses_to_nothing_without_an_error()
    {
        using var directory = new TestDirectory();
        var path = Compressed(directory, "empty.jsonl.zst", []);

        using var stream = new ZstdStream(path);
        Assert.Null(stream.Next());
    }
}
