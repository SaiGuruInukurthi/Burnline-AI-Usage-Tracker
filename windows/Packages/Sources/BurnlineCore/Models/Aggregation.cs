//
//  Aggregation.cs
//  Burnline (Windows port)
//
//  Copyright (C) 2026 Challapalli Harshavardhan Reddy
//  Licensed under the GNU Affero General Public License v3. See LICENSE and NOTICE.
//

using BurnlineCore.Time;
using BurnlineCore.Usage;

namespace BurnlineCore.Models;

/// <summary>What an aggregate is split by.</summary>
public enum Grouping
{
    Total,
    Provider,
    Model,
    Project,
}

/// <summary>What the breakdown table lists rows of.</summary>
public enum BreakdownKey
{
    Provider,
    Model,
    Project,
    Session,
}

public static class BreakdownKeyExtensions
{
    /// <summary>The grouping its sums come from; sessions are grouped separately.</summary>
    public static Grouping GroupingOf(this BreakdownKey key) => key switch
    {
        BreakdownKey.Provider => BurnlineCore.Models.Grouping.Provider,
        BreakdownKey.Model => BurnlineCore.Models.Grouping.Model,
        BreakdownKey.Project => BurnlineCore.Models.Grouping.Project,
        BreakdownKey.Session => BurnlineCore.Models.Grouping.Total,
        _ => throw new ArgumentOutOfRangeException(nameof(key)),
    };
}

/// <summary>
/// One group's identity. A null model or project is usage that had none.
/// </summary>
public abstract record GroupKey
{
    private GroupKey() { }

    public static readonly GroupKey Total = new TotalKey();

    public sealed record OfProvider(string Provider) : GroupKey;
    public sealed record OfModel(long? Id) : GroupKey;
    public sealed record OfProject(long? Id) : GroupKey;
    public sealed record OfSession(long Id) : GroupKey;

    private sealed record TotalKey : GroupKey;
}

/// <summary>
/// The global filters. An empty set means no filter on that dimension.
/// Projects are matched after merges, so filtering by a project includes
/// projects merged into it.
/// </summary>
public sealed record UsageFilters(
    IReadOnlySet<string> Providers,
    IReadOnlySet<long> Models,
    IReadOnlySet<long> Projects,
    IReadOnlySet<long> Sessions)
{
    public static UsageFilters None { get; } = new(
        new HashSet<string>(), new HashSet<long>(), new HashSet<long>(), new HashSet<long>());

    public static UsageFilters OfProviders(IReadOnlySet<string> providers) =>
        new(providers, new HashSet<long>(), new HashSet<long>(), new HashSet<long>());
}

/// <summary>
/// One bucket of a series: its totals, and its totals per group. Both shapes
/// of the breakdown come from this: read the groups across buckets for one
/// line per provider, or one bucket's groups for a pivoted row.
/// </summary>
public sealed record SeriesBucket(
    TimeWindow Window,
    UsageTotals Total,
    IReadOnlyDictionary<GroupKey, UsageTotals> Groups);

/// <summary>Every bucket of a range, empty ones included, oldest first.</summary>
public sealed record UsageSeries(
    BucketWidth Width,
    Grouping Grouping,
    IReadOnlyList<SeriesBucket> Buckets);

/// <summary>
/// One row of the breakdown table, named for display and sorted by cost.
/// </summary>
public sealed record BreakdownRow(
    GroupKey Key,
    string Name,
    string? Provider,
    bool IsModel,
    UsageTotals Totals,
    long? LastUsedUtcSeconds);

/// <summary>
/// The headline figures for a range.
/// </summary>
public sealed record UsageSummary(
    TimeWindow Window,
    UsageTotals Totals,
    int Sessions,
    int ActiveDays);
