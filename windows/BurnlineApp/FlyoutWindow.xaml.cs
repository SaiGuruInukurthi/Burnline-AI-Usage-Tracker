//
//  FlyoutWindow.cs
//  Burnline (Windows port)
//
//  Copyright (C) 2026 Challapalli Harshavardhan Reddy
//  Licensed under the GNU Affero General Public License v3. See LICENSE and NOTICE.
//

using System.Runtime.InteropServices;
using BurnlineCore.Money;
using BurnlineUI;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace Burnline;

/// <summary>
/// The tray's popover, the way the Mac's menu-bar flyout behaves: it opens
/// beside the tray, floats over everything, and closes the moment it loses
/// focus. Its figures come from the <see cref="StatusModel"/> like every
/// other surface's, pushed, never polled.
/// </summary>
public sealed partial class FlyoutWindow : Window
{
    private StatusModel? status;
    private Action? openDashboard;

    public FlyoutWindow()
    {
        InitializeComponent();
        Title = "Burnline";
        if (Content is FrameworkElement root)
            root.RequestedTheme = ElementTheme.Dark;

        if (AppWindow.Presenter is OverlappedPresenter overlapped)
        {
            overlapped.SetBorderAndTitleBar(false, false);
            overlapped.IsAlwaysOnTop = true;
        }
        Activated += OnActivated;
        OpenButton.Click += (_, _) => { openDashboard?.Invoke(); AppWindow.Hide(); };
    }

    /// <summary>Follows the tray's model; a change re-renders while shown.</summary>
    public void Attach(StatusModel status, Action openDashboard)
    {
        this.status = status;
        this.openDashboard = openDashboard;
        status.Changed += OnStatusChanged;
        Render();
    }

    private void OnStatusChanged(object? sender, EventArgs args)
    {
        DispatcherQueue.TryEnqueue(Render);
    }

    /// <summary>Opens the flyout beside wherever the user clicked: the
    /// tray puts the cursor on its own square, so that is the spot.</summary>
    public void ShowNearCursor()
    {
        if (GetCursorPos(out var point))
            AppWindow.Move(new Windows.Graphics.PointInt32(point.X - 170, point.Y - 16));
        AppWindow.Show();
        Activate();
        Render();
    }

    private void OnActivated(object sender, WindowActivatedEventArgs args)
    {
        if (args.WindowActivationState == WindowActivationState.Deactivated)
            AppWindow.Hide();
    }

    private void Render()
    {
        if (status is null)
            return;

        if (status.Today is { } today)
        {
            var cost = today.Cost is Nanodollars priced
                ? $" at API prices, {priced.FormatUsd()}"
                : "";
            TodayLine.Text = $"Today: {today.Tokens:N0} tokens{cost}";
        }
        else
        {
            TodayLine.Text = status.FailedToStart ? "Burnline could not read your usage."
                : "Reading your usage…";
        }

        var cards = new List<LimitCard>();
        foreach (var state in status.Quotas)
            foreach (var window in state.Windows)
                cards.Add(new LimitCard(
                    $"{Format.QuotaLabel(state.Provider)} · {window.Name}",
                    window.PercentageUsed is { } percent ? percent / 100d : 0d,
                    window.ResetAtSeconds is { } reset
                        ? $"resets {ResetText(reset)}"
                        : "no reset time yet"));
        LimitList.ItemsSource = cards;
        LimitList.Visibility = cards.Count > 0 ? Visibility.Visible : Visibility.Collapsed;

        if (status.Live is { } live)
        {
            var who = string.IsNullOrEmpty(live.Model) ? live.Provider : $"{live.Provider}, {live.Model}";
            LivePanel.Visibility = Visibility.Visible;
            LiveLine.Text = $"{who}: {live.TokensPerMinute:N0} tokens a minute.";
        }
        else
        {
            LivePanel.Visibility = Visibility.Collapsed;
        }

        var problems = status.SavingProblems;
        if (problems.Count > 0)
        {
            ProblemsLine.Text = string.Join(" ", problems.Select(p => p.Reason));
            ProblemsLine.Visibility = Visibility.Visible;
        }
        else
        {
            ProblemsLine.Visibility = Visibility.Collapsed;
        }
    }

    private string ResetText(long resetAtSeconds)
    {
        if (status is null)
            return "";
        var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var culture = System.Globalization.CultureInfo.CurrentCulture;
        if (resetAtSeconds <= now)
            return $"{BurnlineCore.Time.Countdown.Moment(resetAtSeconds, now, status.Calendar, culture)}";
        return $"{BurnlineCore.Time.Countdown.Moment(resetAtSeconds, now, status.Calendar, culture)}";
    }

    [DllImport("user32.dll")]
    private static extern bool GetCursorPos(out Point point);

    [StructLayout(LayoutKind.Sequential)]
    private struct Point
    {
        public int X;
        public int Y;
    }

    private sealed record LimitCard(string Title, double Progress, string Reset);
}
