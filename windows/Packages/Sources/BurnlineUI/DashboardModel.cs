//
//  DashboardModel.cs
//  Burnline (Windows port)
//
//  Copyright (C) 2026 Challapalli Harshavardhan Reddy
//  Licensed under the GNU Affero General Public License v3. See LICENSE and NOTICE.
//

using BurnlineCore.Models;
using BurnlineCore.Money;
using BurnlineCore.Time;
using BurnlineCore.Usage;
using BurnlineServices.Aggregation;
using BurnlineServices.Status;
using BurnlineStore.Database;

namespace BurnlineUI;

/// <summary>What the dashboard measures: equivalent cost or processed
/// tokens. Quota has its own tab, since it is a state, not a sum over a
/// range.</summary>
public enum DashboardTab
{
    Cost,
    Tokens,
    Limits,
}

/// <summary>The ranges the toolbar offers, by their short names.</summary>
public enum RangeChoice
{
    Today,
    Week,
    Month,
    Quarter,
    YearToDate,
    Year,
    All,
}

/// <summary>The global filters, kept between launches and always shown as
/// chips, so a figure never changes without the reason on screen.</summary>
public sealed record GlobalFilters
{
    public HashSet<string> Providers { get; init; } = [];
    public Dictionary<long, string> Models { get; init; } = [];
    public Dictionary<long, string> Projects { get; init; } = [];

    public bool IsEmpty => Providers.Count == 0 && Models.Count == 0 && Projects.Count == 0;

    public UsageFilters Usage => new(
        new HashSet<string>(Providers),
        new HashSet<long>(Models.Keys),
        new HashSet<long>(Projects.Keys),
        new HashSet<long>());
}

/// <summary>One row of the breakdown table, with its share of the whole.</summary>
public sealed record BreakdownLine(
    string Name,
    long Events,
    long ProcessedTokens,
    Nanodollars? Cost,
    double Share,
    long? ModelId,
    long? ProjectId);

/// <summary>
/// The dashboard's shared state: the tab, the range and filters every page
/// applies, and the figures they resolve to. Everything is plain C#, so the
/// tests run without a window; the XAML views bind to it.
/// Ported from the Mac's <c>DashboardModel.swift</c>, plainly: no drill
/// paths, tour or medals until the later phases.
/// </summary>
public sealed class DashboardModel : IDisposable
{
    private readonly TimeProvider clock;
    private ChangeFeed.ChangeSubscription? feed;
    private CancellationTokenSource? lifetime;
    private DashboardServices? services;

    private DashboardTab tab = DashboardTab.Cost;
    private RangeChoice range = RangeChoice.Month;
    private GlobalFilters filters = new();
    private long refreshes;

    public DashboardTab Tab
    {
        get => tab;
        set { if (tab != value) { tab = value; Changed?.Invoke(this, EventArgs.Empty); } }
    }

    public RangeChoice Range
    {
        get => range;
        set { if (range != value) { range = value; Changed?.Invoke(this, EventArgs.Empty); } }
    }

    public GlobalFilters Filters
    {
        get => filters;
        set
        {
            filters = value;
            RangePresetChanged?.Invoke(this, EventArgs.Empty);
            _ = ReloadFreshAsync();
        }
    }

    /// <summary>Bumped by <see cref="Refresh"/>, so every page on screen reads again.</summary>
    public long Refreshes => refreshes;

    public IReadOnlyList<Project> Projects { get; private set; } = [];
    public IReadOnlyDictionary<string, ProviderHealth> Health { get; private set; }
        = new Dictionary<string, ProviderHealth>();
    public StoreFailure? StartupFailure { get; private set; }
    public LocalCalendar Calendar { get; private set; } = new(TimeZoneInfo.Local);

    /// <summary>The figures for the current tab, range and filters.</summary>
    public UsageSummary? Summary { get; private set; }
    /// <summary>The breakdown table behind the current figures.</summary>
    public IReadOnlyList<BreakdownLine> Breakdown { get; private set; } = [];
    /// <summary>The series behind the chart, in the range's own width.</summary>
    public UsageSeries? Series { get; private set; }

    /// <summary>Raised whenever a figure or choice may have changed.</summary>
    public event EventHandler? Changed;
    /// <summary>Raised when the range or filters moved, for the toolbar.</summary>
    public event EventHandler? RangePresetChanged;

    public DashboardModel(TimeProvider? clock = null) =>
        this.clock = clock ?? TimeProvider.System;

    public void Connect(AggregationService aggregation, CatalogService catalog,
                        ChangeFeed changes, LocalCalendar calendar)
    {
        services = new DashboardServices(aggregation, catalog);
        Calendar = calendar;
        StartupFailure = null;

        feed = changes.Subscribe();
        lifetime = new CancellationTokenSource();
        _ = Task.Run(async () =>
        {
            try
            {
                while (!lifetime.Token.IsCancellationRequested)
                {
                    var change = await feed.Reader.ReadAsync(lifetime.Token);
                    if (change is StatusChange.Usage or StatusChange.Quota or StatusChange.Storage)
                        await ReloadCoalescedAsync();
                }
            }
            catch (OperationCanceledException)
            {
            }
        });
        _ = ReloadCoalescedAsync();
    }

    /// <summary>The database could not be opened, so nothing will connect.</summary>
    public void Fail(StoreFailure failure)
    {
        StartupFailure = failure;
        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Reads everything on screen again, after draining any read
    /// of a previous state.</summary>
    public async Task RefreshAsync()
    {
        refreshes++;
        await ReloadFreshAsync();
        Changed?.Invoke(this, EventArgs.Empty);
    }

    public void Choose(RangeChoice choice)
    {
        Range = choice;
        _ = ReloadFreshAsync();
    }

    /// <summary>A changed range or filter supersedes any read in flight:
    /// the in-flight one read the previous state, so it is drained and a
    /// fresh read follows. The pump's own reloads coalesce instead.</summary>
    private async Task ReloadFreshAsync()
    {
        if (reload is { IsCompleted: false })
        {
            try { await reload; }
            catch (OperationCanceledException) { }
        }
        await ReloadCoalescedAsync();
    }

    public void ToggleProvider(string provider)
    {
        var next = new GlobalFilters
        {
            Providers = [.. Filters.Providers],
            Models = new Dictionary<long, string>(Filters.Models),
            Projects = new Dictionary<long, string>(Filters.Projects),
        };
        if (!next.Providers.Remove(provider))
            next.Providers.Add(provider);
        Filters = next;
    }

    public void FilterModel(long id, string name)
    {
        var next = new GlobalFilters
        {
            Providers = [.. Filters.Providers],
            Models = new Dictionary<long, string>(Filters.Models) { [id] = name },
            Projects = new Dictionary<long, string>(Filters.Projects),
        };
        Filters = next;
    }

    public void ClearFilters() => Filters = new GlobalFilters();

    /// <summary>The chosen range's title, "30D" style, for the toolbar.</summary>
    public static string Title(RangeChoice choice) => choice switch
    {
        RangeChoice.Today => "Today",
        RangeChoice.Week => "7D",
        RangeChoice.Month => "30D",
        RangeChoice.Quarter => "90D",
        RangeChoice.YearToDate => "YTD",
        RangeChoice.Year => "1Y",
        RangeChoice.All => "All",
        _ => "",
    };

    private TimeWindow RangeWindow => services is null
        ? new TimeWindow(0, 0)
        : services.Aggregation.Window(Preset(Range));

    /// <summary>The toolbar's short choices mapped to the service's presets.</summary>
    private static RangePreset Preset(RangeChoice choice) => choice switch
    {
        RangeChoice.Today => RangePreset.Today,
        RangeChoice.Week => RangePreset.Last7Days,
        RangeChoice.Month => RangePreset.Last30Days,
        RangeChoice.Quarter => RangePreset.Last90Days,
        RangeChoice.YearToDate => RangePreset.YearToDate,
        RangeChoice.Year => RangePreset.LastYear,
        RangeChoice.All => RangePreset.All,
        _ => RangePreset.Last30Days,
    };

    /// <summary>The pump's reload: coalesces bursts of changes into one
    /// read. A request made during a read waits for it rather than racing
    /// it.</summary>
    private Task? reload;

    private Task ReloadCoalescedAsync()
    {
        if (reload is { IsCompleted: false })
            return reload;
        reload = ReloadOnceAsync();
        return reload;
    }

    private async Task ReloadOnceAsync()
    {
        try
        {
            await Task.Yield();
            var current = services;
            if (current is null)
                return;
            var filters = Filters.Usage;
            var preset = Preset(Range);

            Summary = current.Aggregation.Summary(preset, filters);
            var rows = current.Aggregation.Breakdown(preset, BreakdownKey.Model, filters);
            var total = Tab == DashboardTab.Tokens
                ? (double)Math.Max(1, Summary.Totals.Tokens.Processed)
                : (double)(Summary.Totals.Cost is { } cost ? cost.Value : 0);
            Breakdown = [.. rows.Select(row => new BreakdownLine(
                row.Name,
                row.Totals.Events,
                row.Totals.Tokens.Processed,
                row.Totals.Cost,
                MetricValue(row.Totals) / total,
                row.Key is GroupKey.OfModel model ? model.Id : null,
                row.Key is GroupKey.OfProject project ? project.Id : null))];
            Series = current.Aggregation.Aggregate(
                preset, width: null, Grouping.Provider, filters);

            Projects = current.Catalog.Projects();
            Changed?.Invoke(this, EventArgs.Empty);
        }
        catch (Exception ex) when (ex is StoreException
            or Microsoft.Data.Sqlite.SqliteException
            or OverflowException or TokenCountException
            or ObjectDisposedException)
        {
            // A busy or broken store keeps its last figures.
        }
    }

    private double MetricValue(UsageTotals totals) => Tab switch
    {
        DashboardTab.Tokens => totals.Tokens.Processed,
        _ => totals.Cost is { } cost ? (double)cost.Value : 0,
    };

    public void Dispose()
    {
        lifetime?.Cancel();
        feed?.Dispose();
        lifetime?.Dispose();
    }

    private sealed record DashboardServices(
        AggregationService Aggregation, CatalogService Catalog);
}
