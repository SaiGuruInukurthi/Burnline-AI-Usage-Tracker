//
//  FileWatcher.cs
//  Burnline (Windows port)
//
//  Copyright (C) 2026 Challapalli Harshavardhan Reddy
//  Licensed under the GNU Affero General Public License v3. See LICENSE and NOTICE.
//

using System.Threading.Channels;

namespace BurnlineServices.Ingestion;

/// <summary>
/// Signals when anything under a directory changes. It says only *that*
/// something changed, never what: a sync stats every file and reads only what
/// grew, so knowing which file is not worth the bookkeeping. Bursts collapse
/// into one pending signal.
///
/// Signals can be missed, for example when the buffer overflows or the
/// machine sleeps. The reconciler sweeps on a timer for that reason.
/// </summary>
public interface IFileWatcher : IDisposable
{
    /// <summary>Reads true whenever something changed. The reader keeps up
    /// or the signal coalesces; there is never a backlog.</summary>
    ChannelReader<bool> Changes { get; }
}

/// <summary>Makes a watcher for a directory, or null when the directory
/// cannot be watched. The periodic sweep still covers it.</summary>
public interface IFileWatcherFactory
{
    IFileWatcher? Create(string directory);
}

public sealed class WindowsFileWatcherFactory : IFileWatcherFactory
{
    public IFileWatcher? Create(string directory)
    {
        // No FileSystemWatcher across the WSL share: changes on the 9P file
        // system do not reach it, so the plan's rule is to poll instead — the
        // reconciler's sweep covers WSL homes while the distro runs.
        if (directory.StartsWith(@"\\wsl.localhost\", StringComparison.OrdinalIgnoreCase) ||
            directory.StartsWith(@"\\wsl$\", StringComparison.OrdinalIgnoreCase))
            return null;
        if (!Directory.Exists(directory))
            return null;
        return new WindowsFileWatcher(directory);
    }
}

/// <summary>
/// The Windows signal behind the Mac's FSEvents watcher. The buffer is
/// generous and the events are coarse, which is all a sync needs: it re-lists
/// every file anyway, so losing the detail of which file changed costs
/// nothing.
/// </summary>
public sealed class WindowsFileWatcher : IFileWatcher
{
    private readonly FileSystemWatcher watcher;
    private readonly Channel<bool> changes = Channel.CreateBounded<bool>(
        new BoundedChannelOptions(1) { FullMode = BoundedChannelFullMode.DropOldest });

    public WindowsFileWatcher(string directory)
    {
        watcher = new FileSystemWatcher(directory)
        {
            IncludeSubdirectories = true,
            InternalBufferSize = 64 * 1024,
            NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.LastWrite | NotifyFilters.Size,
        };
        watcher.Changed += Signal;
        watcher.Created += Signal;
        watcher.Deleted += Signal;
        watcher.Renamed += Signal;
        watcher.Error += Failed;
        watcher.EnableRaisingEvents = true;
    }

    public ChannelReader<bool> Changes => changes.Reader;

    private void Signal(object sender, FileSystemEventArgs arguments) => changes.Writer.TryWrite(true);

    private void Failed(object sender, ErrorEventArgs arguments)
    {
        // A lost watcher says so once and stops; the reconciler's sweep takes
        // over the directory, which is exactly what it is for.
        changes.Writer.TryWrite(true);
        try
        {
            watcher.EnableRaisingEvents = false;
        }
        catch (ObjectDisposedException)
        {
        }
    }

    public void Dispose()
    {
        watcher.EnableRaisingEvents = false;
        watcher.Changed -= Signal;
        watcher.Created -= Signal;
        watcher.Deleted -= Signal;
        watcher.Renamed -= Signal;
        watcher.Error -= Failed;
        watcher.Dispose();
        changes.Writer.TryComplete();
    }
}
