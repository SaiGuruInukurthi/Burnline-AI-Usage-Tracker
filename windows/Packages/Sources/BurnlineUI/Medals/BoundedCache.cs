//
//  BoundedCache.cs
//  Burnline (Windows port)
//
//  Copyright (C) 2026 Challapalli Harshavardhan Reddy
//  Licensed under the GNU Affero General Public License v3. See LICENSE and NOTICE.
//

namespace BurnlineUI.Medals;

/// <summary>
/// Medals drawn at rest, shared by every view of the same medal and bounded
/// by bytes, so a long scroll through the shelves never grows it unchecked.
/// Least recently used entries go first; an entry too large for the whole
/// budget is never stored. What is removed is handed to the caller, so the
/// device resources behind it can be disposed exactly once.
/// </summary>
public sealed class BoundedCache<TKey, TValue> where TKey : notnull
{
    private sealed class Entry(TValue value, long cost)
    {
        public TValue Value { get; } = value;
        public long Cost { get; } = cost;
        public LinkedListNode<TKey>? Node { get; set; }
    }

    private readonly long limit;
    private readonly Func<TValue, long> costOf;
    private readonly Action<TKey, TValue>? onRemoved;
    private readonly Dictionary<TKey, Entry> entries = [];
    private readonly LinkedList<TKey> order = [];   // most recently used first
    private long bytes;

    /// <param name="limitBytes">The hard budget.</param>
    /// <param name="costOf">The number of bytes an entry costs.</param>
    /// <param name="onRemoved">Called for every entry that leaves the cache,
    /// whether evicted, replaced, removed or cleared.</param>
    public BoundedCache(long limitBytes, Func<TValue, long> costOf,
                        Action<TKey, TValue>? onRemoved = null)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(limitBytes);
        ArgumentNullException.ThrowIfNull(costOf);
        limit = limitBytes;
        this.costOf = costOf;
        this.onRemoved = onRemoved;
    }

    public long Bytes => bytes;
    public int Count => entries.Count;
    public long LimitBytes => limit;

    public TValue? Get(TKey key)
    {
        if (!entries.TryGetValue(key, out var entry))
            return default;
        Touch(key);
        return entry.Value;
    }

    public void Set(TKey key, TValue value)
    {
        var cost = costOf(value);
        if (cost > limit)
        {
            // Too large to ever fit: the caller keeps its own reference and
            // this copy is not retained.
            onRemoved?.Invoke(key, value);
            return;
        }
        if (entries.TryGetValue(key, out var existing))
        {
            bytes -= existing.Cost;
            entries.Remove(key);
            if (existing.Node is not null)
                order.Remove(existing.Node);
            onRemoved?.Invoke(key, existing.Value);
        }
        var entry = new Entry(value, cost);
        entries[key] = entry;
        entry.Node = order.AddFirst(key);
        bytes += cost;
        Evict();
    }

    public bool Remove(TKey key)
    {
        if (!entries.TryGetValue(key, out var entry))
            return false;
        bytes -= entry.Cost;
        entries.Remove(key);
        if (entry.Node is not null)
            order.Remove(entry.Node);
        onRemoved?.Invoke(key, entry.Value);
        return true;
    }

    public void Clear()
    {
        foreach (var (key, entry) in entries)
            onRemoved?.Invoke(key, entry.Value);
        entries.Clear();
        order.Clear();
        bytes = 0;
    }

    private void Touch(TKey key)
    {
        if (!entries.TryGetValue(key, out var entry) || entry.Node is null)
            return;
        order.Remove(entry.Node);
        order.AddFirst(key);
        entry.Node = order.First;
    }

    private void Evict()
    {
        while (bytes > limit && order.Last is { } oldest)
        {
            var key = oldest.Value;
            if (!entries.TryGetValue(key, out var entry))
            {
                order.RemoveLast();
                continue;
            }
            bytes -= entry.Cost;
            entries.Remove(key);
            order.RemoveLast();
            onRemoved?.Invoke(key, entry.Value);
        }
    }
}
