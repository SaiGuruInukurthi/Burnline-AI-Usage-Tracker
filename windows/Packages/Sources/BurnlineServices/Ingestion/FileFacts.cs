//
//  FileFacts.cs
//  Burnline (Windows port)
//
//  Copyright (C) 2026 Challapalli Harshavardhan Reddy
//  Licensed under the GNU Affero General Public License v3. See LICENSE and NOTICE.
//

using System.Runtime.InteropServices;
using BurnlineStore.Repositories;
using Microsoft.Win32.SafeHandles;

namespace BurnlineServices.Ingestion;

/// <summary>
/// What a stat says about a source file, compared against the saved state to
/// decide how much of it to read. The inode slot holds the NTFS file ID,
/// which survives renames and is the Windows equivalent of the Mac's inode:
/// the one fact that says this is the same file, not a new one at the same
/// path. The subsecond nanoseconds come from NTFS's 100-nanosecond
/// timestamps, so a rewrite within the same second is still noticed.
/// </summary>
public sealed record FileFacts(long Inode, long Size, long? ModifiedAtSeconds, long? ModifiedNanoseconds)
{
    /// <summary>Reads the file's identity and timestamps, or false when the
    /// file cannot be opened, such as when it vanished between listing and
    /// reading.</summary>
    public static bool TryOpen(string path, out FileFacts facts)
    {
        facts = new FileFacts(0, 0, null, null);
        try
        {
            // The provider may be writing as we read, so the share is
            // generous; the parse itself re-opens with the same share.
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read,
                                              FileShare.Read | FileShare.Write | FileShare.Delete, 1, FileOptions.None);
            if (!GetFileInformationByHandle(stream.SafeFileHandle, out var information))
                return false;

            var modified = DateTime.FromFileTimeUtc(information.LastWriteTime);
            var unix = new DateTimeOffset(modified, TimeSpan.Zero);
            facts = new FileFacts(
                Inode: ((long)information.FileIndexHigh << 32) | information.FileIndexLow,
                Size: ((long)information.FileSizeHigh << 32) | information.FileSizeLow,
                ModifiedAtSeconds: unix.ToUnixTimeSeconds(),
                // Ticks are 100 ns; the subsecond part in nanoseconds.
                ModifiedNanoseconds: (modified.Ticks % TimeSpan.TicksPerSecond) * 100);
            return true;
        }
        catch (IOException)
        {
            return false;
        }
        catch (UnauthorizedAccessException)
        {
            return false;
        }
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetFileInformationByHandle(SafeFileHandle handle, out ByHandleFileInformation information);

    // Pack = 4 matches the native struct: its FILETIMEs sit at 4-byte
    // offsets, and the runtime would otherwise pad every long to 8, reading
    // size from the wrong fields.
    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    private struct ByHandleFileInformation
    {
        public uint FileAttributes;
        public long CreationTime;
        public long LastAccessTime;
        public long LastWriteTime;
        public uint VolumeSerialNumber;
        public uint FileSizeHigh;
        public uint FileSizeLow;
        public uint NumberOfLinks;
        public uint FileIndexHigh;
        public uint FileIndexLow;
    }
}

/// <summary>Where to start reading a file: at the saved offset, or from the
/// beginning.</summary>
public sealed record ResumePoint(long Offset, string? State)
{
    public static readonly ResumePoint Beginning = new(0, null);

    /// <summary>
    /// Resumes at the saved offset only when the file is evidently the same
    /// one, grown by appending. Anything else is read again from the start,
    /// and the uniqueness constraint absorbs what was already stored.
    /// </summary>
    public static ResumePoint? From(SourceState? saved, FileFacts current, string file)
    {
        if (saved is null)
            return Beginning;
        if (saved.Inode == current.Inode && saved.FileSize == current.Size &&
            saved.LastModifiedAtSeconds == current.ModifiedAtSeconds &&
            saved.LastModifiedNanoseconds is long nanos && nanos == current.ModifiedNanoseconds)
            return null;
        var sameFile = saved.Inode == current.Inode;
        // Same file, same size, new modification time: rewritten in place, or
        // touched. Either way, appending did not happen.
        if (sameFile && saved.FileSize == current.Size)
            return Beginning;
        var grew = saved.FileSize is long size && current.Size > size;
        var validOffset = saved.LastOffset >= 0 && current.Size >= saved.LastOffset;
        // A file rewritten in place to a longer length keeps its inode and
        // grows, but the saved offset no longer falls just after a newline.
        if (sameFile && grew && validOffset && (saved.LastOffset == 0 || NewlineBefore(saved.LastOffset, file)))
            return new ResumePoint(saved.LastOffset, saved.ResumeState);
        return Beginning;
    }

    private static bool NewlineBefore(long offset, string file)
    {
        try
        {
            using var stream = new FileStream(file, FileMode.Open, FileAccess.Read,
                                              FileShare.Read | FileShare.Write | FileShare.Delete, 1, FileOptions.None);
            stream.Seek(offset - 1, SeekOrigin.Begin);
            return stream.ReadByte() == '\n';
        }
        catch (IOException)
        {
            return false;
        }
        catch (UnauthorizedAccessException)
        {
            return false;
        }
    }
}
