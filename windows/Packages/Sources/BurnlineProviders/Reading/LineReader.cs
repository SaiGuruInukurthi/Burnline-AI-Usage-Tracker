//
//  LineReader.cs
//  Burnline (Windows port)
//
//  Copyright (C) 2026 Challapalli Harshavardhan Reddy
//  Licensed under the GNU Affero General Public License v3. See LICENSE and NOTICE.
//

namespace BurnlineProviders.Reading;

/// <summary>
/// Streams newline-terminated lines from a file in fixed-size chunks, so a
/// transcript of any size is read without loading it whole. Plain and
/// zstd-compressed files share the line splitting.
///
/// Each line comes with its byte offset, which is what incremental reading
/// resumes from. A final line with no newline is not returned: it may be a
/// record still being written, and reading it now would parse half of it.
///
/// Given a selection, only lines it accepts are handed over. Most of a
/// transcript is message text that no adapter reads, and checking the raw
/// bytes before copying a line is what keeps a first import fast.
/// </summary>
public static class LineReader
{
    public const int ChunkSize = 1 << 20;

    /// <summary>One complete line, copied out of the read buffer.</summary>
    public sealed record Line(byte[] Bytes, long Offset, int Number);

    /// <summary>How far a read got: the offset just past the last complete
    /// line, and how many lines it passed, handed over or not.</summary>
    public readonly record struct Pass(long EndOffset, int Lines);

    /// <summary>Decides from a line's raw bytes, before they are copied,
    /// whether it is handed over.</summary>
    public delegate bool Selection(ReadOnlySpan<byte> line);

    public static bool Contains(ReadOnlySpan<byte> bytes, ReadOnlySpan<byte> needle) => bytes.IndexOf(needle) >= 0;

    /// <summary>How many times <paramref name="needle"/> occurs in
    /// <paramref name="bytes"/>, without overlapping.</summary>
    public static int Occurrences(ReadOnlySpan<byte> bytes, ReadOnlySpan<byte> needle)
    {
        if (needle.IsEmpty) return 0;
        var count = 0;
        while (bytes.IndexOf(needle) is var hit && hit >= 0)
        {
            count++;
            bytes = bytes[(hit + needle.Length)..];
        }
        return count;
    }

    /// <summary>Calls <paramref name="body"/> for every complete line from
    /// <paramref name="startOffset"/> that <paramref name="selection"/> accepts,
    /// or for every line when it is null.</summary>
    public static Pass Read(string file, long startOffset, Selection? selection, Action<Line> body)
    {
        using var handle = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read);
        handle.Seek(startOffset, SeekOrigin.Begin);
        return ReadFrom(startOffset, selection, () => ReadUpTo(handle, ChunkSize), body);
    }

    /// <summary>The same, for a zstd-compressed file. Offsets count
    /// decompressed bytes, and a compressed stream cannot be entered midway,
    /// so it is always read from the start.</summary>
    public static Pass ReadCompressed(string file, Selection? selection, Action<Line> body)
    {
        using var stream = new ZstdStream(file);
        return ReadFrom(0, selection, () => stream.Next(), body);
    }

    private static byte[]? ReadUpTo(FileStream handle, int atMost)
    {
        var chunk = new byte[atMost];
        var total = 0;
        while (total < atMost)
        {
            var read = handle.Read(chunk, total, atMost - total);
            if (read <= 0) break;
            total += read;
        }
        return total == 0 ? null : chunk[..total];
    }

    private static Pass ReadFrom(long startOffset, Selection? selection, Func<byte[]?> nextChunk, Action<Line> body)
    {
        var pending = Array.Empty<byte>();
        var pendingLength = 0;
        var pendingOffset = startOffset;
        var number = 0;
        // Bytes of the pending tail already searched for a newline. Only new
        // bytes can end a line already pending; rescanning makes a long line
        // quadratic.
        var scanned = 0;
        while (nextChunk() is { Length: > 0 } chunk)
        {
            if (pendingLength + chunk.Length > pending.Length)
                Array.Resize(ref pending, Math.Max(pendingLength + chunk.Length, pending.Length * 2));
            Array.Copy(chunk, 0, pending, pendingLength, chunk.Length);
            pendingLength += chunk.Length;

            var lineStart = 0;
            var searchFrom = scanned;
            while (searchFrom < pendingLength)
            {
                var newline = Array.IndexOf(pending, (byte)'\n', searchFrom, pendingLength - searchFrom);
                if (newline < 0) break;
                number++;
                var length = newline - lineStart;
                if (length > 0 && (selection?.Invoke(pending.AsSpan(lineStart, length)) ?? true))
                    body(new Line(pending[lineStart..newline], pendingOffset + lineStart, number));
                lineStart = newline + 1;
                searchFrom = lineStart;
            }
            if (lineStart > 0)
            {
                Array.Copy(pending, lineStart, pending, 0, pendingLength - lineStart);
                pendingLength -= lineStart;
                pendingOffset += lineStart;
            }
            scanned = pendingLength;
        }
        return new Pass(pendingOffset, number);
    }
}
