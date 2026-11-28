//
//  BoundedCacheTests.cs
//  Burnline (Windows port)
//
//  Copyright (C) 2026 Challapalli Harshavardhan Reddy
//  Licensed under the GNU Affero General Public License v3. See LICENSE and NOTICE.
//

using Xunit;
using BurnlineUI.Medals;

namespace BurnlineUITests.Medals;

public sealed class BoundedCacheTests
{
    private sealed record Bitmap(string Name, long Bytes);

    [Fact(DisplayName = "Eviction takes the least recently used entry first")]
    public void Eviction_takes_the_least_recently_used_first()
    {
        var removed = new List<string>();
        var cache = new BoundedCache<string, Bitmap>(100, bitmap => bitmap.Bytes,
            (key, _) => removed.Add(key));

        cache.Set("a", new Bitmap("a", 40));
        cache.Set("b", new Bitmap("b", 40));
        cache.Set("c", new Bitmap("c", 40));

        Assert.Equal(2, cache.Count);
        Assert.Equal(80, cache.Bytes);
        Assert.Equal(["a"], removed);
        Assert.Null(cache.Get("a"));
        Assert.NotNull(cache.Get("c"));
    }

    [Fact(DisplayName = "A read refreshes an entry's place in the order")]
    public void A_read_refreshes_an_entrys_place()
    {
        var cache = new BoundedCache<string, Bitmap>(100, bitmap => bitmap.Bytes);

        cache.Set("a", new Bitmap("a", 40));
        cache.Set("b", new Bitmap("b", 40));
        _ = cache.Get("a");
        cache.Set("c", new Bitmap("c", 40));

        Assert.NotNull(cache.Get("a"));
        Assert.Null(cache.Get("b"));
        Assert.NotNull(cache.Get("c"));
    }

    [Fact(DisplayName = "An entry too large for the whole budget is never kept")]
    public void An_entry_too_large_for_the_budget_is_never_kept()
    {
        var removed = new List<string>();
        var cache = new BoundedCache<string, Bitmap>(100, bitmap => bitmap.Bytes,
            (key, _) => removed.Add(key));

        cache.Set("huge", new Bitmap("huge", 101));

        Assert.Equal(0, cache.Count);
        Assert.Equal(0, cache.Bytes);
        Assert.Equal(["huge"], removed);
    }

    [Fact(DisplayName = "Replacing an entry removes the old one exactly once")]
    public void Replacing_an_entry_removes_the_old_one_once()
    {
        var removed = new List<string>();
        var cache = new BoundedCache<string, Bitmap>(100, bitmap => bitmap.Bytes,
            (key, _) => removed.Add(key));

        cache.Set("a", new Bitmap("old", 40));
        cache.Set("a", new Bitmap("new", 50));

        Assert.Equal("new", cache.Get("a")!.Name);
        Assert.Equal(50, cache.Bytes);
        Assert.Equal(["a"], removed);
    }

    [Fact(DisplayName = "Removing and clearing report what leaves")]
    public void Removing_and_clearing_report_what_leaves()
    {
        var removed = new List<string>();
        var cache = new BoundedCache<string, Bitmap>(100, bitmap => bitmap.Bytes,
            (key, _) => removed.Add(key));

        cache.Set("a", new Bitmap("a", 10));
        cache.Set("b", new Bitmap("b", 10));

        Assert.True(cache.Remove("a"));
        Assert.False(cache.Remove("a"));
        Assert.Equal(10, cache.Bytes);

        cache.Clear();
        Assert.Equal(0, cache.Count);
        Assert.Equal(0, cache.Bytes);
        Assert.Equal(["a", "b"], removed);
    }

    [Fact(DisplayName = "A cache demands a positive budget and a way to cost entries")]
    public void A_cache_demands_a_budget_and_a_cost()
    {
        Assert.Throws<ArgumentOutOfRangeException>(
            () => new BoundedCache<string, Bitmap>(0, bitmap => bitmap.Bytes));
        Assert.Throws<ArgumentNullException>(
            () => new BoundedCache<string, Bitmap>(100, null!));
    }

    [Fact(DisplayName = "An absent entry reads as nothing, not as a hit")]
    public void An_absent_entry_reads_as_nothing()
    {
        var cache = new BoundedCache<string, Bitmap>(100, bitmap => bitmap.Bytes);

        Assert.Null(cache.Get("missing"));
        Assert.Equal(0, cache.Count);
    }
}
