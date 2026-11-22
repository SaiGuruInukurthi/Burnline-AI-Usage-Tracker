//
//  SourceStateListTests.cs
//  Burnline (Windows port)
//
//  Copyright (C) 2026 Challapalli Harshavardhan Reddy
//  Licensed under the GNU Affero General Public License v3. See LICENSE and NOTICE.
//

using BurnlineStore.Database;
using BurnlineStore.Repositories;
using Microsoft.Extensions.Time.Testing;
using Xunit;

namespace BurnlineStoreTests.Repositories;

public sealed class SourceStateListTests : IDisposable
{
    private readonly TestDirectory scratch = new();

    private BurnlineDatabase Open() =>
        BurnlineDatabase.Open(Path.Combine(scratch.Root, "burnline.sqlite"),
                             new FakeTimeProvider(new DateTimeOffset(2026, 11, 21, 12, 0, 0, TimeSpan.Zero)));

    private static SourceState State(string provider, string identifier, long offset) =>
        new(providerKey: provider, identifier: identifier, inode: 4_242, fileSize: 900,
            lastModifiedAtSeconds: 1_700_000_000, lastOffset: offset,
            lastEventIdentifier: "event-7", lastScanAtSeconds: 1_700_000_100,
            resumeState: null, lastModifiedNanoseconds: 123_456_700);

    [Fact(DisplayName = "States lists one provider's files, keyed by their path")]
    public void StatesListsOneProvidersFilesKeyedByTheirPath()
    {
        using var database = Open();
        database.SourceStates.Save(State("codex", @"C:\sessions\a.jsonl.zst", 900));
        database.SourceStates.Save(State("codex", @"C:\sessions\b.jsonl.zst", 400));
        database.SourceStates.Save(State("claude_code", @"C:\projects\p\s.jsonl", 500));

        var states = database.SourceStates.States("codex");
        Assert.Equal(2, states.Count);
        Assert.Equal(900, states[@"C:\sessions\a.jsonl.zst"].LastOffset);
        Assert.Equal(400, states[@"C:\sessions\b.jsonl.zst"].LastOffset);
        Assert.Equal(4_242, states[@"C:\sessions\a.jsonl.zst"].Inode);
        Assert.Equal(123_456_700, states[@"C:\sessions\b.jsonl.zst"].LastModifiedNanoseconds);
    }

    [Fact(DisplayName = "Remove drops only the named files' states")]
    public void RemoveDropsOnlyTheNamedFilesStates()
    {
        using var database = Open();
        database.SourceStates.Save(State("codex", @"C:\a.jsonl", 900));
        database.SourceStates.Save(State("codex", @"C:\b.jsonl", 400));
        database.SourceStates.Save(State("claude_code", @"C:\c.jsonl", 500));

        database.SourceStates.Remove("codex", [@"C:\a.jsonl"]);

        Assert.Equal(@"C:\b.jsonl", Assert.Single(database.SourceStates.States("codex")).Key);
        Assert.Single(database.SourceStates.States("claude_code"));
    }

    [Fact(DisplayName = "RemoveAll forgets every provider's files, so a repair re-reads everything")]
    public void RemoveAllForgetsEveryProvidersFiles()
    {
        using var database = Open();
        database.SourceStates.Save(State("codex", @"C:\a.jsonl", 900));
        database.SourceStates.Save(State("claude_code", @"C:\c.jsonl", 500));

        database.SourceStates.RemoveAll();

        Assert.Empty(database.SourceStates.States("codex"));
        Assert.Empty(database.SourceStates.States("claude_code"));
    }

    public void Dispose() => scratch.Dispose();
}
