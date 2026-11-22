//
//  ReconcilerFakes.cs
//  Burnline (Windows port)
//
//  Copyright (C) 2026 Challapalli Harshavardhan Reddy
//  Licensed under the GNU Affero General Public License v3. See LICENSE and NOTICE.
//

using System.Threading.Channels;
using BurnlineCore.Models;
using BurnlineCore.Usage;
using BurnlineProviders.Adapter;
using BurnlineServices.Ingestion;
using BurnlineStore.Database;
using Xunit;

namespace BurnlineServicesTests.Ingestion;

/// <summary>An ingestion whose results and failures the test scripts, keeping
/// count of every call.</summary>
internal sealed class FakeIngestion : IIngestion
{
    public int ForgetCalls;
    public readonly Dictionary<string, int> Syncs = [];
    /// <summary>The provider whose sync throws, if any.</summary>
    public string? FailingProvider;
    /// <summary>The result a sync returns, by provider.</summary>
    public Func<string, ImportResult>? Result;

    public void ForgetSources() => ForgetCalls++;

    public ImportResult Sync(IUsageProviderAdapter adapter)
    {
        Syncs[adapter.Provider] = Syncs.GetValueOrDefault(adapter.Provider) + 1;
        if (adapter.Provider == FailingProvider)
            throw new StoreException("the disk is full");
        return Result?.Invoke(adapter.Provider) ?? new ImportResult(adapter.Provider, adapter.Detect());
    }
}

/// <summary>An adapter with no files: its identity, its detection and the
/// directories it wants watched are the whole of it.</summary>
internal sealed class ProbeAdapter(string provider, string directory,
                                   ProviderDetection? detection = null) : IUsageProviderAdapter
{
    public string Provider => provider;
    public ProviderDetection Detect() => detection ?? ProviderDetection.Installed(directory);
    public IReadOnlyList<string> WatchedDirectories() => [directory];
    public IReadOnlyList<string> SourceFiles() => [];
    public ParseOutput Parse(string file, long offset, string? state) => new();
}

internal sealed class FakeWatcherFactory : IFileWatcherFactory
{
    public readonly List<string> Requested = [];
    /// <summary>The directories that get a watcher; every other request
    /// returns null, as across the WSL share.</summary>
    public readonly Dictionary<string, FakeWatcher> Watchers = [];

    public IFileWatcher? Create(string directory)
    {
        Requested.Add(directory);
        return Watchers.TryGetValue(directory, out var watcher) ? watcher : null;
    }
}

internal sealed class FakeWatcher : IFileWatcher
{
    private readonly Channel<bool> changes = Channel.CreateUnbounded<bool>();

    public ChannelReader<bool> Changes => changes.Reader;

    public void Signal() => changes.Writer.TryWrite(true);

    public void Dispose() => changes.Writer.TryComplete();
}

/// <summary>Asserts the condition becomes true within a bound, failing
/// never hanging, as the repo's testing rules require.</summary>
internal static class Within
{
    public static async Task BecomesTrue(Func<bool> condition, TimeSpan limit, string because)
    {
        var deadline = DateTime.UtcNow + limit;
        while (!condition())
        {
            if (DateTime.UtcNow > deadline)
                Assert.Fail(because);
            await Task.Delay(25);
        }
    }
}
