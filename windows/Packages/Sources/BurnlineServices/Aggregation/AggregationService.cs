//
//  AggregationService.cs
//  Burnline (Windows port)
//
//  Copyright (C) 2026 Challapalli Harshavardhan Reddy
//  Licensed under the GNU Affero General Public License v3. See LICENSE and NOTICE.
//

using BurnlineCore.Models;
using BurnlineCore.Time;
using BurnlineCore.Usage;
using BurnlineStore.Database;
using BurnlineStore.Repositories;

namespace BurnlineServices.Aggregation;

/// <summary>
/// Everything charts and tables show, from one place. Views never issue
/// SQL: they ask for a range, a bucket width, a grouping and filters, and
/// get sums that carry their own pricing coverage.
///
/// Ranges resolve on the user's calendar, so day and longer buckets follow
/// the local zone across daylight-saving changes. Everything at a quarter
/// hour or coarser reads the rollups, so it covers compacted history too;
/// minute buckets read events.
/// </summary>
public sealed class AggregationService(
    BurnlineDatabase database, LocalCalendar calendar, TimeProvider? timeProvider = null)
{
    private readonly TimeProvider clock = timeProvider ?? TimeProvider.System;

    private long NowUtcSeconds() => clock.GetUtcNow().ToUnixTimeSeconds();

    /// <summary>The span a preset covers now.</summary>
    public TimeWindow Window(RangePreset range)
    {
        var earliest = range == RangePreset.All ? database.Aggregation.Earliest() : null;
        return calendar.Window(range, NowUtcSeconds(), earliest);
    }

    /// <summary>
    /// The start of the local day tracking began: the day of the oldest
    /// usage, compacted history included. Earlier days are untracked, not
    /// zero. Null before anything is tracked.
    /// </summary>
    public long? TrackingStart()
    {
        var earliest = database.Aggregation.Earliest();
        return earliest is null ? null : calendar.DayContaining(earliest.Value).StartUtcSeconds;
    }

    /// <summary>The last <paramref name="count"/> local days, today included, as for the day ledger.</summary>
    public RangePreset LastDays(int count)
    {
        var days = calendar.DaysEndingWith(NowUtcSeconds(), count);
        return new RangePreset.Custom(new TimeWindow(days[0].StartUtcSeconds, days[^1].EndUtcSeconds));
    }

    /// <summary>
    /// The previous period up to the same point in it: for a range still
    /// running, today until now against yesterday until this time, never
    /// against all of yesterday. Null for all time, which has nothing
    /// before it.
    /// </summary>
    public RangePreset? Previous(RangePreset range)
    {
        if (range == RangePreset.All) return null;
        var window = Window(range);
        var now = NowUtcSeconds();
        var through = Math.Min(window.EndUtcSeconds, Math.Max(window.StartUtcSeconds, now));
        return new RangePreset.Custom(calendar.Previous(window, through));
    }

    /// <summary>
    /// A chart's series: every bucket of the range, empty ones included,
    /// with totals per group. A null <paramref name="width"/> picks one for
    /// the range's length. A first or last bucket reaching outside the range
    /// counts only its part inside, so the series always sums to the range's
    /// summary.
    /// </summary>
    public UsageSeries Aggregate(
        RangePreset range, BucketWidth? width, Grouping grouping, UsageFilters? filters = null)
    {
        filters ??= UsageFilters.None;
        var window = Window(range);
        var resolved = ResolvedWidth(window, width);
        var buckets = calendar.Buckets(resolved, window);
        var queryWindows = buckets
            .Select(bucket => new TimeWindow(
                Math.Max(bucket.StartUtcSeconds, window.StartUtcSeconds),
                Math.Min(bucket.EndUtcSeconds, window.EndUtcSeconds)))
            .ToArray();
        var source = resolved == BucketWidth.Minute ? AggregationSource.Events : AggregationSource.Rollups;
        var values = Series(queryWindows, grouping, filters, source);

        var series = new List<SeriesBucket>(buckets.Count);
        for (var index = 0; index < buckets.Count; index++)
        {
            var groups = values[index];
            series.Add(new SeriesBucket(
                buckets[index],
                Sum(groups.Values),
                grouping == Grouping.Total ? new Dictionary<GroupKey, UsageTotals>() : groups));
        }
        return new UsageSeries(resolved, grouping, series);
    }

    /// <summary>The headline figures for a range.</summary>
    public UsageSummary Summary(RangePreset range, UsageFilters? filters = null)
    {
        filters ??= UsageFilters.None;
        var window = Window(range);
        var source = ResolvedWidth(window) == BucketWidth.Minute
            ? AggregationSource.Events
            : AggregationSource.Rollups;
        var totals = Series([window], Grouping.Total, filters, source)[0]
            .GetValueOrDefault(GroupKey.Total, UsageTotals.Zero);
        var dayWindows = calendar.Buckets(BucketWidth.Day, window)
            .Select(day => new TimeWindow(
                Math.Max(day.StartUtcSeconds, window.StartUtcSeconds),
                Math.Min(day.EndUtcSeconds, window.EndUtcSeconds)))
            .ToArray();
        var days = Series(dayWindows, Grouping.Total, filters, source);
        return new UsageSummary(
            window,
            totals,
            (int)database.Aggregation.Sessions(window, filters),
            days.Count(day => day.Count > 0));
    }

    /// <summary>The cost of each span-second stretch of the window that held usage.</summary>
    public IReadOnlyList<long> BusySpanCosts(TimeWindow window, long spanSeconds) =>
        database.Aggregation.BusySpanCosts(window, spanSeconds);

    /// <summary>Sessions active in a range, without the rest of a summary.</summary>
    public long Sessions(RangePreset range, UsageFilters? filters = null) =>
        database.Aggregation.Sessions(Window(range), filters ?? UsageFilters.None);

    /// <summary>
    /// The breakdown table's rows for a range, largest cost first. Sessions
    /// are listed only within the detail window.
    /// </summary>
    public IReadOnlyList<BreakdownRow> Breakdown(RangePreset range, BreakdownKey by, UsageFilters? filters = null)
    {
        var window = Window(range);
        var source = ResolvedWidth(window) == BucketWidth.Minute
            ? AggregationSource.Events
            : AggregationSource.Rollups;
        return database.Aggregation.Breakdown(window, by, filters ?? UsageFilters.None, source);
    }

    /// <summary>
    /// Totals per window and group. Rollups hold whole quarter hours and
    /// would round an end that falls inside one up to the quarter's end,
    /// counting usage after it. So a window read from rollups takes its
    /// whole quarters from them and any part-quarter at an edge from
    /// events, exact to the second. An edge in compacted history, whose
    /// events are gone, is left out rather than overcounted.
    /// </summary>
    private IReadOnlyList<Dictionary<GroupKey, UsageTotals>> Series(
        IReadOnlyList<TimeWindow> windows, Grouping grouping, UsageFilters filters, AggregationSource source)
    {
        var split = source == AggregationSource.Rollups && filters.Sessions.Count == 0;
        if (!split)
            return database.Aggregation.Series(windows, grouping, filters, source);

        var quarter = BurnlineDatabase.BucketSeconds;
        long Down(long instant) => instant - (instant % quarter + quarter) % quarter;
        long Up(long instant)
        {
            var floor = Down(instant);
            return floor == instant ? instant : floor + quarter;
        }
        var compacted = database.Compaction.CompactedBefore();

        var whole = new List<TimeWindow>(windows.Count);
        var edges = new List<(int Index, TimeWindow Window)>();
        for (var index = 0; index < windows.Count; index++)
        {
            var window = windows[index];
            var first = Up(window.StartUtcSeconds);
            var last = Down(window.EndUtcSeconds);
            if (first < last)
            {
                whole.Add(new TimeWindow(first, last));
                if (window.StartUtcSeconds < first)
                    edges.Add((index, new TimeWindow(window.StartUtcSeconds, first)));
                if (last < window.EndUtcSeconds)
                    edges.Add((index, new TimeWindow(last, window.EndUtcSeconds)));
            }
            else
            {
                // Within one quarter: nothing whole to read from the rollups.
                whole.Add(new TimeWindow(window.StartUtcSeconds, window.StartUtcSeconds));
                if (window.StartUtcSeconds < window.EndUtcSeconds)
                    edges.Add((index, window));
            }
        }
        edges.RemoveAll(edge => edge.Window.StartUtcSeconds < compacted);

        var result = database.Aggregation.Series(whole, grouping, filters, AggregationSource.Rollups);
        if (edges.Count == 0) return result;
        var parts = database.Aggregation.Series(
            edges.Select(edge => edge.Window).ToArray(), grouping, filters, AggregationSource.Events);
        for (var part = 0; part < edges.Count; part++)
        {
            var index = edges[part].Index;
            foreach (var (key, totals) in parts[part])
            {
                var prior = result[index].GetValueOrDefault(key, UsageTotals.Zero);
                result[index][key] = Sum(new[] { prior, totals });
            }
        }
        return result;
    }

    private BucketWidth ResolvedWidth(TimeWindow window, BucketWidth? requested = null)
    {
        var width = requested ?? BucketWidths.Automatic(window);
        // Minutes need events, which compacted history no longer has.
        if (width == BucketWidth.Minute && window.StartUtcSeconds < database.Compaction.CompactedBefore())
            return BucketWidth.QuarterHour;
        return width;
    }

    private static UsageTotals Sum(IEnumerable<UsageTotals> totals)
    {
        try
        {
            var sum = UsageTotals.Zero;
            foreach (var total in totals)
                sum = sum.Add(total);
            return sum;
        }
        catch (Exception error) when (error is OverflowException or TokenCountException)
        {
            throw new StoreException($"a total overflowed: {error.Message}");
        }
    }
}
