//
//  PricingCacheStore.cs
//  Burnline (Windows port)
//
//  Copyright (C) 2026 Challapalli Harshavardhan Reddy
//  Licensed under the GNU Affero General Public License v3. See LICENSE and NOTICE.
//

namespace BurnlineServices.Pricing;

/// <summary>
/// Where the updater keeps the manifest it last fetched. Only the write
/// time matters — that is when prices were last fetched — so it is dated by
/// the injected clock, never by the wall, and read back through the same
/// seam so a test's clock decides freshness.
/// </summary>
public interface PricingCacheStore
{
    /// <summary>When the file at <paramref name="path"/> was written; null
    /// when there is no such file.</summary>
    DateTimeOffset? LastWrittenUtc(string path);

    /// <summary>The bytes last written to <paramref name="path"/>, or null
    /// when there is no such file.</summary>
    byte[]? TryReadBytes(string path);

    /// <summary>Writes the bytes so a reader never sees them half-written,
    /// then dates the file with <paramref name="writtenAtUtc"/>.</summary>
    void WriteAtomically(string path, byte[] contents, DateTimeOffset writtenAtUtc);
}

/// <summary>The cache as files in the app's data folder.</summary>
public sealed class FilePricingCacheStore : PricingCacheStore
{
    public DateTimeOffset? LastWrittenUtc(string path) =>
        File.Exists(path) ? File.GetLastWriteTimeUtc(path) : null;

    public byte[]? TryReadBytes(string path) => File.Exists(path) ? File.ReadAllBytes(path) : null;

    public void WriteAtomically(string path, byte[] contents, DateTimeOffset writtenAtUtc)
    {
        var directory = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(directory))
            Directory.CreateDirectory(directory);
        var temporary = path + ".partial";
        File.WriteAllBytes(temporary, contents);
        File.Move(temporary, path, overwrite: true);
        File.SetLastWriteTimeUtc(path, writtenAtUtc.UtcDateTime);
    }
}
