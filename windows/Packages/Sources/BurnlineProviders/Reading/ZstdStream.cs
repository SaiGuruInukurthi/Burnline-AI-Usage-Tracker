//
//  ZstdStream.cs
//  Burnline (Windows port)
//
//  Copyright (C) 2026 Challapalli Harshavardhan Reddy
//  Licensed under the GNU Affero General Public License v3. See LICENSE and NOTICE.
//

using ZstdSharp;

namespace BurnlineProviders.Reading;

/// <summary>
/// Decompresses a zstd file a chunk at a time, so an archive of any size is
/// read without holding it, or its decompressed form, whole in memory.
/// Concatenated frames are read as one stream, as the zstd tool does.
/// </summary>
public sealed class ZstdStream : IDisposable
{
    private readonly FileStream source;
    private readonly DecompressionStream decompressor;

    public ZstdStream(string file)
    {
        source = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read);
        // checkEndOfStream: a file that ends inside a frame is an error, not
        // a silent end, so a half-written archive is never read as complete.
        decompressor = new DecompressionStream(source, checkEndOfStream: true, leaveOpen: true);
    }

    /// <summary>The next decompressed bytes, up to
    /// <see cref="LineReader.ChunkSize"/> at a time, or null at the end of the
    /// file.</summary>
    public byte[]? Next()
    {
        var chunk = new byte[LineReader.ChunkSize];
        var total = 0;
        while (total < chunk.Length)
        {
            int read;
            try
            {
                read = decompressor.Read(chunk, total, chunk.Length - total);
            }
            catch (EndOfStreamException)
            {
                throw new ZstdStreamException("the file ends inside a frame: still being written, or cut short", truncated: true);
            }
            catch (ZstdException error)
            {
                throw new ZstdStreamException(error.Message, truncated: false);
            }
            if (read <= 0) break;
            total += read;
        }
        return total == 0 ? null : chunk[..total];
    }

    public void Dispose()
    {
        decompressor.Dispose();
        source.Dispose();
    }
}

/// <summary>Why a compressed file could not be read. Carries zstd's own
/// reason when the data is not zstd or is corrupt; a truncated file is
/// named as such. Never any content.</summary>
public sealed class ZstdStreamException(string reason, bool truncated) : Exception(reason)
{
    public bool Truncated { get; } = truncated;
}
