//
//  MainWindow.xaml.cs
//  Burnline (Windows port)
//
//  Copyright (C) 2026 Challapalli Harshavardhan Reddy
//  Licensed under the GNU Affero General Public License v3. See LICENSE and NOTICE.
//

using System.Globalization;
using Burnline.Views;
using BurnlineCore.Money;
using BurnlineCore.Models;
using BurnlineCore.Time;
using BurnlineUI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Storage.Pickers;

namespace Burnline;

/// <summary>
/// The dashboard's code behind. It renders what the models publish and
/// nothing else: before the store connects it says so, a store that cannot
/// open says why with its ways out, and once connected every line comes
/// from the read services by way of <see cref="DashboardModel"/> and
/// <see cref="StatusModel"/>, which the change feed keeps current.
/// </summary>
public sealed partial class MainWindow : Window
{
    private DashboardModel? dashboard;
    private StatusModel? status;
    private readonly UsageChart chart;
    public MainWindow()
    {
        InitializeComponent();
        Title = "Burnline";
        AppWindow.SetIcon(Path.Combine(AppContext.BaseDirectory, "app.ico"));
        if (Content is FrameworkElement root)
            root.RequestedTheme = ElementTheme.Dark;

        chart = new UsageChart(new Microsoft.Graphics.Canvas.UI.Xaml.CanvasControl());
        ChartHost.Child = chart.Control;

        RangeSelector.SelectedIndex = (int)RangeChoice.Month;
        MetricSelector.SelectedIndex = (int)DashboardTab.Cost;
    }
    /// <summary>The store is up: the models take over the figures, and the
    /// folder button has somewhere to be.</summary>
    public void SetWired(DashboardModel dashboard, StatusModel status, Action openFolder)
    {
        this.dashboard = dashboard;
        this.status = status;
        dashboard.Changed += OnModelChanged;
        status.Changed += OnModelChanged;
        openFolderAction = openFolder;
        OpenFolderButton.Visibility = Visibility.Visible;
        OpenFolderButton.Click -= OnOpenFolder;
        OpenFolderButton.Click += OnOpenFolder;
        Render();
    }

    private Action? openFolderAction;

    public void SetStatus(string text) => StatusLine.Text = text;

    private void OnOpenFolder(object? sender, object e) => openFolderAction?.Invoke();

    private void OnModelChanged(object? sender, EventArgs args)
    {
        DispatcherQueue.TryEnqueue(Render);
    }

    /// <summary>Draws the window from the models' published state.</summary>
    private void Render()
    {
        if (status is null || dashboard is null)
            return;

        RenderStatusLine(status);
        RenderFigures(dashboard);
        RenderChart(dashboard);
        RenderBreakdown(dashboard);
        RenderFilters(dashboard);
        RenderFailure();
    }

    private void RenderStatusLine(StatusModel status)
    {
        var today = status.Today;
        if (today is null)
        {
            Headline.Text = status.FailedToStart
                ? "Burnline could not read your usage."
                : "Reading your usage…";
            StatusLine.Text = status.StoreFailure?.Explanation ?? "";
            return;
        }

        var cost = today.Cost is Nanodollars priced
            ? $" at API prices, {priced.FormatUsd()}"
            : "";
        Headline.Text = $"Today: {today.Tokens:N0} tokens{cost}";

        var line = $"The day ends at {TimeText(today.EndsAtSeconds)}.";
        if (status.Live is { } minute)
        {
            var who = string.IsNullOrEmpty(minute.Model) ? minute.Provider : $"{minute.Provider}, {minute.Model}";
            line = $"Using {who}: {minute.TokensPerMinute:N0} tokens a minute. {line}";
        }
        else
        {
            line = $"Nothing running in the last two minutes. {line}";
        }
        StatusLine.Text = line;
    }

    private void RenderFigures(DashboardModel dashboard)
    {
        var summary = dashboard.Summary;
        if (summary is null)
            return;
        var totals = summary.Totals;
        TokensFigure.Text = Format.Tokens(totals.Tokens.Processed);
        CostFigure.Text = totals.Cost.FormatUsd();
        SavingsFigure.Text = Format.Cost(totals.CacheSavings.Saved);
        SessionsFigure.Text = $"{summary.Sessions:N0}";
    }

    private void RenderChart(DashboardModel dashboard)
    {
        if (dashboard.Tab == DashboardTab.Limits)
        {
            ChartHost.Visibility = Visibility.Collapsed;
            return;
        }
        ChartHost.Visibility = Visibility.Visible;
        var series = dashboard.Series;
        if (series is null)
        {
            chart.Show([], value => "");
            return;
        }
        var byCost = dashboard.Tab == DashboardTab.Cost;
        chart.Show(
            [.. series.Buckets.Select(bucket => byCost
                ? (double)bucket.Total.Cost.Value
                : (double)bucket.Total.Tokens.Processed)],
            value => byCost
                ? Format.Cost(new Nanodollars((long)value))
                : Format.Tokens((long)value));
    }

    private void RenderBreakdown(DashboardModel dashboard)
    {
        var limits = dashboard.Tab == DashboardTab.Limits;
        BreakdownList.Visibility = limits ? Visibility.Collapsed : Visibility.Visible;

        var rows = new List<BreakdownRowLine>();
        foreach (var row in dashboard.Breakdown)
        {
            var cost = row.Cost is Nanodollars priced ? priced.FormatUsd() : "—";
            rows.Add(new BreakdownRowLine(
                row.Name,
                Format.Tokens(row.ProcessedTokens),
                cost,
                Format.Share(row.Share)));
        }
        BreakdownList.ItemsSource = rows;
    }

    private void RenderFilters(DashboardModel dashboard)
    {
        var filters = dashboard.Filters;
        if (filters.IsEmpty)
        {
            FilterLine.Text = "Across everything Burnline reads.";
            ClearFiltersButton.Visibility = Visibility.Collapsed;
            return;
        }
        var parts = new List<string>();
        if (filters.Providers.Count > 0)
            parts.Add($"{filters.Providers.Count} providers");
        if (filters.Models.Count > 0)
            parts.Add($"{filters.Models.Count} models");
        if (filters.Projects.Count > 0)
            parts.Add($"{filters.Projects.Count} projects");
        FilterLine.Text = $"Filtered to {string.Join(", ", parts)}.";
        ClearFiltersButton.Visibility = Visibility.Visible;
    }

    private void RenderFailure()
    {
        // The startup-failure surface owns the panel until a retry
        // succeeds; pushed storage problems surface in the status line.
        if (failureOpen)
            return;
        FailurePanel.Visibility = Visibility.Collapsed;
    }

    private bool failureOpen;

    /// <summary>
    /// The store could not be opened, so its ways out are offered rather
    /// than figures that would never come. The panel stays open until a
    /// retry succeeds, whatever the models do.
    /// </summary>
    public void SetFailure(StoreFailure failure, Action? retry, Action<string>? stage,
        Action? cancel, Action? openFolder)
    {
        failureOpen = true;
        Headline.Text = failure.Title;
        StatusLine.Text = failure.Explanation;
        FailureText.Text = failure.Cause;
        FailurePanel.Visibility = Visibility.Visible;

        Bind(OpenFolderButton, openFolder);
        Bind(StageBackupButton, stage is null ? null : () => _ = PickBackupAsync(stage));
        Bind(CancelStagedButton, cancel);
        Bind(RetryButton, retry);
    }

    private static void Bind(Button button, Action? action)
    {
        button.Click -= OnButton;
        handlers[button] = action;
        button.Visibility = action is null
            ? Visibility.Collapsed
            : Visibility.Visible;
        if (action is not null)
            button.Click += OnButton;
    }

    private static readonly Dictionary<Button, Action?> handlers = [];

    private static void OnButton(object? sender, object e)
    {
        if (sender is Button button && handlers.TryGetValue(button, out var action))
            action?.Invoke();
    }

    /// <summary>Asks for a backup folder or file: the staged restore
    /// answers either, and says which one it got.</summary>
    private async Task PickBackupAsync(Action<string> stage)
    {
        var picker = new FolderPicker();
        var handle = WinRT.Interop.WindowNative.GetWindowHandle(this);
        WinRT.Interop.InitializeWithWindow.Initialize(picker, handle);
        picker.FileTypeFilter.Add("*");
        var picked = await picker.PickSingleFolderAsync();
        if (picked is not null)
            stage(picked.Path);
    }

    private void OnMetricChanged(object sender, SelectionChangedEventArgs e)
    {
        if (dashboard is null)
            return;
        dashboard.Tab = (DashboardTab)MetricSelector.SelectedIndex;
        DispatcherQueue.TryEnqueue(Render);
    }

    private void OnRangeChanged(object sender, SelectionChangedEventArgs e)
    {
        if (dashboard is null)
            return;
        dashboard.Choose((RangeChoice)RangeSelector.SelectedIndex);
        DispatcherQueue.TryEnqueue(Render);
    }

    private void OnClearFilters(object sender, RoutedEventArgs e)
    {
        dashboard?.ClearFilters();
        DispatcherQueue.TryEnqueue(Render);
    }

    private static string TimeText(long epochSeconds)
    {
        var moment = DateTimeOffset.FromUnixTimeSeconds(epochSeconds).ToLocalTime();
        return moment.ToString("h:mm tt", CultureInfo.CurrentCulture);
    }

    private sealed record BreakdownRowLine(string Name, string Tokens, string Cost, string Share);
}
