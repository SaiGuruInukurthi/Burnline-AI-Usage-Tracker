//
//  ChangeFeed.cs
//  Burnline (Windows port)
//
//  Copyright (C) 2026 Challapalli Harshavardhan Reddy
//  Licensed under the GNU Affero General Public License v3. See LICENSE and NOTICE.
//

using System.Threading.Channels;
using BurnlineCore.Models;
using BurnlineCore.Quota;

namespace BurnlineServices.Status;

/// <summary>
/// What changed, for the interface to redraw. Pushed by ingestion and quota,
/// so no view polls.
/// </summary>
public abstract record StatusChange
{
    private StatusChange() { }

    public sealed record Usage(string Provider) : StatusChange;

    /// <summary>Medals were judged after an import, including a throttled trailing check.</summary>
    public sealed record Achievements : StatusChange;

    public sealed record Quota(ProviderQuotaState State) : StatusChange;

    /// <summary>Saving usage started failing, with why, or recovered, with null.</summary>
    public sealed record Storage(StoreFailure? Failure) : StatusChange;
}

/// <summary>
/// Sends every change to every subscriber, each on its own channel. A
/// subscriber that reads too slowly keeps only the newest changes waiting
/// for it: it redraws late, but nothing piles up behind its back.
/// </summary>
public sealed class ChangeFeed
{
    /// <summary>How many changes may wait for one slow reader.</summary>
    private const int BufferCapacity = 64;

    private readonly object gate = new();
    private readonly Dictionary<int, ChannelWriter<StatusChange>> subscribers = new();
    private int nextId;

    /// <summary>
    /// A channel of changes from now on, with the handle that ends it:
    /// dispose the subscription and the feed forgets it.
    /// </summary>
    public ChangeSubscription Subscribe()
    {
        var channel = Channel.CreateBounded<StatusChange>(new BoundedChannelOptions(BufferCapacity)
        {
            FullMode = BoundedChannelFullMode.DropOldest,
            SingleReader = true,
            SingleWriter = false,
        });
        int id;
        lock (gate)
        {
            id = ++nextId;
            subscribers[id] = channel.Writer;
        }
        return new ChangeSubscription(id, channel.Reader, this);
    }

    /// <summary>Every subscriber receives the change; none of them can hold up the sender.</summary>
    public void Send(StatusChange change)
    {
        lock (gate)
        {
            foreach (var writer in subscribers.Values) writer.TryWrite(change);
        }
    }

    private void Remove(int id)
    {
        lock (gate)
        {
            if (subscribers.Remove(id, out var writer)) writer.TryComplete();
        }
    }

    /// <summary>One subscriber's channel. Dispose removes it from the feed.</summary>
    public sealed class ChangeSubscription(int id, ChannelReader<StatusChange> reader, ChangeFeed feed)
        : IDisposable
    {
        public ChannelReader<StatusChange> Reader { get; } = reader;

        public void Dispose() => feed.Remove(id);
    }
}
