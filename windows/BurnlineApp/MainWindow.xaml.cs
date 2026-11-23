//
//  MainWindow.xaml.cs
//  Burnline (Windows port)
//
//  Copyright (C) 2026 Challapalli Harshavardhan Reddy
//  Licensed under the GNU Affero General Public License v3. See LICENSE and NOTICE.
//

using BurnlineCore.Money;
using BurnlineCore.Models;
using BurnlineServices.Status;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Storage.Pickers;

namespace Burnline;

/// <summary>
/// The skeleton dashboard's code behind. The window says what it knows
/// and never invents a figure: before the store connects it says so, a
/// store that cannot open says why, and once connected every line comes
/// from the read services.
/// </summary>
public sealed partial class MainWindow : Window
{
    public MainWindow()
    {
        InitializeComponent();
        Title = "Burnline";
        AppWindow.SetIcon(Path.Combine(AppContext.BaseDirectory, "app.ico"));
        if (Content is Microsoft.UI.Xaml.FrameworkElement root)
            root.RequestedTheme = Microsoft.UI.Xaml.ElementTheme.Dark;
    }

    /// <summary>The store is up: the folder button has somewhere to be,
    /// and the first figures are on their way.</summary>
    public void SetWired(Action openFolder)
    {
        OpenFolderButton.Visibility = Microsoft.UI.Xaml.Visibility.Visible;
        OpenFolderButton.Click -= OnOpenFolder;
        openFolderAction = openFolder;
        OpenFolderButton.Click += (_, _) => openFolder();
    }

    private Action? openFolderAction;

    private void OnOpenFolder(object? sender, object e)
    {
        openFolderAction?.Invoke();
    }

    public void SetFigures(TodayStatus? today, LiveActivity? live)
    {
        if (today is null)
        {
            TodayText.Text = "Nothing yet today.";
            StatusText.Text = "";
            return;
        }
        var cost = today.Cost is Nanodollars priced
            ? $" at API prices, {priced.FormatUsd()}"
            : "";
        TodayText.Text = $"{today.Tokens:N0} tokens{cost}";
        var line = $"The day ends at {TimeText(today.EndsAtSeconds)}.";
        if (live is LiveActivity minute)
        {
            var who = string.IsNullOrEmpty(minute.Model) ? minute.Provider : $"{minute.Provider}, {minute.Model}";
            line = $"Using {who}: {minute.TokensPerMinute:N0} tokens a minute. {line}";
        }
        else
        {
            line = $"Nothing running in the last two minutes. {line}";
        }
        StatusText.Text = line;
    }

    public void SetStatus(string text) => StatusText.Text = text;

    /// <summary>
    /// The store could not be opened, so its ways out are offered rather
    /// than figures that would never come.
    /// </summary>
    public void SetFailure(StoreFailure failure, Action? retry, Action<string>? stage,
        Action? cancel, Action? openFolder)
    {
        TodayText.Text = failure.Title;
        StatusText.Text = failure.Explanation;
        FailureText.Text = failure.Cause;
        FailurePanel.Visibility = Microsoft.UI.Xaml.Visibility.Visible;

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
            ? Microsoft.UI.Xaml.Visibility.Collapsed
            : Microsoft.UI.Xaml.Visibility.Visible;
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

    private static string TimeText(long epochSeconds)
    {
        var moment = DateTimeOffset.FromUnixTimeSeconds(epochSeconds).ToLocalTime();
        return moment.ToString("h:mm tt");
    }
}
