//
//  WindowsFileWatcherFactoryTests.cs
//  Burnline (Windows port)
//
//  Copyright (C) 2026 Challapalli Harshavardhan Reddy
//  Licensed under the GNU Affero General Public License v3. See LICENSE and NOTICE.
//

using BurnlineServices.Ingestion;
using Xunit;

namespace BurnlineServicesTests.Ingestion;

public sealed class WindowsFileWatcherFactoryTests : IDisposable
{
    private readonly TestDirectory scratch = new();

    [Fact(DisplayName = "A directory that does not exist gets no watcher; the sweep covers it")]
    public void ADirectoryThatDoesNotExistGetsNoWatcher()
    {
        Assert.Null(new WindowsFileWatcherFactory().Create(Path.Combine(scratch.Root, "absent")));
    }

    [Theory(DisplayName = "A WSL share gets no watcher: 9P changes do not reach one")]
    [InlineData(@"\\wsl.localhost\Ubuntu\home\user\.codex\sessions")]
    [InlineData(@"\\wsl$\Ubuntu\home\user\.codex\sessions")]
    public void AWslShareGetsNoWatcher(string directory)
    {
        Assert.Null(new WindowsFileWatcherFactory().Create(directory));
    }

    [Fact(DisplayName = "A change under a watched directory signals, including in subdirectories")]
    public async Task AChangeUnderAWatchedDirectorySignalsIncludingInSubdirectories()
    {
        var directory = Path.Combine(scratch.Root, "home");
        Directory.CreateDirectory(Path.Combine(directory, "deep", "deeper"));
        using var watcher = new WindowsFileWatcherFactory().Create(directory)!;
        var seen = Task.Run(async () =>
        {
            while (await watcher.Changes.WaitToReadAsync())
                while (watcher.Changes.TryRead(out _))
                    return true;
            return false;
        });

        File.WriteAllText(Path.Combine(directory, "deep", "deeper", "new.jsonl"), "e0 1");

        var finished = await Task.WhenAny(seen, Task.Delay(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken));
        Assert.True(finished == seen && await seen, "a file created under the directory never signalled");
    }

    public void Dispose() => scratch.Dispose();
}
