//
//  ChangeFeedTests.cs
//  Burnline (Windows port)
//
//  Copyright (C) 2026 Challapalli Harshavardhan Reddy
//  Licensed under the GNU Affero General Public License v3. See LICENSE and NOTICE.
//

using BurnlineCore.Models;
using BurnlineCore.Quota;
using BurnlineServices.Status;
using Xunit;

namespace BurnlineServicesTests.Status;

public sealed class ChangeFeedTests
{
    private static ProviderQuotaState State() => new(
        "codex", "Pro", Array.Empty<QuotaSnapshot>(), Array.Empty<BankedReset>(),
        new QuotaHealth(QuotaHealthKind.Ok, null, null), 1_700_000_000,
        new Dictionary<string, BurnRateOutcome>());

    [Fact(DisplayName = "Every payload round-trips to the subscriber that reads it")]
    public async Task EveryPayloadRoundTripsToTheSubscriberThatReadsIt()
    {
        var feed = new ChangeFeed();
        using var subscription = feed.Subscribe();
        // C# records compare collections by reference where Swift compares
        // by value, so one state instance is built and the feed is held to
        // delivering that exact payload.
        var state = State();

        feed.Send(new StatusChange.Usage("codex"));
        feed.Send(new StatusChange.Achievements());
        feed.Send(new StatusChange.Quota(state));
        feed.Send(new StatusChange.Storage(null));
        feed.Send(new StatusChange.Storage(new StoreFailure.DiskFull()));

        var reader = subscription.Reader;
        var token = TestContext.Current.CancellationToken;
        Assert.Equal(new StatusChange.Usage("codex"), await reader.ReadAsync(token));
        Assert.IsType<StatusChange.Achievements>(await reader.ReadAsync(token));
        var quota = Assert.IsType<StatusChange.Quota>(await reader.ReadAsync(token));
        Assert.Same(state, quota.State);
        var recovered = Assert.IsType<StatusChange.Storage>(await reader.ReadAsync(token));
        Assert.Null(recovered.Failure);
        var failed = Assert.IsType<StatusChange.Storage>(await reader.ReadAsync(token));
        Assert.IsType<StoreFailure.DiskFull>(failed.Failure);
    }

    [Fact(DisplayName = "Two subscribers each receive every change")]
    public async Task TwoSubscribersEachReceiveEveryChange()
    {
        var feed = new ChangeFeed();
        using var first = feed.Subscribe();
        using var second = feed.Subscribe();

        feed.Send(new StatusChange.Usage("claude_code"));
        feed.Send(new StatusChange.Achievements());

        foreach (var subscription in new[] { first, second })
        {
            var token = TestContext.Current.CancellationToken;
            Assert.Equal(new StatusChange.Usage("claude_code"), await subscription.Reader.ReadAsync(token));
            Assert.IsType<StatusChange.Achievements>(await subscription.Reader.ReadAsync(token));
        }
    }

    [Fact(DisplayName = "A slow subscriber keeps only the newest sixty-four changes")]
    public void ASlowSubscriberKeepsOnlyTheNewestSixtyFourChanges()
    {
        var feed = new ChangeFeed();
        using var subscription = feed.Subscribe();

        for (var index = 1; index <= 70; index++) feed.Send(new StatusChange.Usage(index.ToString()));

        var read = new List<StatusChange>();
        while (subscription.Reader.TryRead(out var change)) read.Add(change);

        // The oldest six are dropped so the newest sixty-four remain.
        Assert.Equal(64, read.Count);
        Assert.Equal(new StatusChange.Usage("7"), read[0]);
        Assert.Equal(new StatusChange.Usage("70"), read[^1]);
    }

    [Fact(DisplayName = "Disposing a subscriber ends its channel and leaves the others alone")]
    public async Task DisposingASubscriberEndsItsChannelAndLeavesTheOthersAlone()
    {
        var feed = new ChangeFeed();
        var first = feed.Subscribe();
        using var second = feed.Subscribe();

        first.Dispose();
        feed.Send(new StatusChange.Usage("codex"));

        var token = TestContext.Current.CancellationToken;
        Assert.False(await first.Reader.WaitToReadAsync(token));
        Assert.True(await second.Reader.WaitToReadAsync(token));
        Assert.Equal(new StatusChange.Usage("codex"), await second.Reader.ReadAsync(token));
    }
}
