//
//  AppHost.cs
//  Burnline (Windows port)
//
//  Copyright (C) 2026 Challapalli Harshavardhan Reddy
//  Licensed under the GNU Affero General Public License v3. See LICENSE and NOTICE.
//

using System.Diagnostics;
using BurnlineCore.Models;
using BurnlineServices.Aggregation;
using BurnlineServices.Comparisons;
using BurnlineServices.Data;
using BurnlineServices.Ingestion;
using BurnlineServices.Settings;
using BurnlineServices.Status;
using BurnlineUI;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Velopack;
using Velopack.Exceptions;

namespace Burnline;

/// <summary>
/// The composition root: the window and the tray live immediately, the
/// store opens off the UI thread, and once ingestion is up the dashboard
/// reads from it. A store that cannot open says why in the window, with
/// the ways out, rather than waiting for figures that never come.
/// </summary>
public sealed class AppHost
{
    private readonly DispatcherQueue ui;
    private readonly CancellationTokenSource stopping = new();
    private readonly List<Task> loops = [];
    private MainWindow? window;
    private FlyoutWindow? flyout;
    private TrayIconHost? tray;
    private Mutex? singleInstance;
    private LiveIngestion? live;
    private AppSettingsStore? settings;
    private StatusModel status = null!;
    private DashboardModel dashboard = null!;
    private bool quitting;

    public AppHost()
    {
        ui = DispatcherQueue.GetForCurrentThread();
    }

    public void Start()
    {
        // Velopack's hooks come first: the installer's update-restart
        // arguments are consumed before any window or mutex exists. Away
        // from a Velopack install it does nothing, so the MSIX channel and
        // dev runs pass through.
        VelopackApp.Build().Run();

        singleInstance = new Mutex(initiallyOwned: true, @"Local\Burnline.App", out var first);
        if (!first)
        {
            // The Mac answers the writer lock with the same verdict; here
            // the mutex says it before the store is ever touched.
            window = new MainWindow();
            window.SetFailure(new StoreFailure.AnotherInstance(), retry: null, stage: null,
                cancel: null, openFolder: null);
            window.AppWindow.Closing += (_, args) => args.Cancel = false;
            window.Activate();
            return;
        }

        // The models exist before the store does, so the window and the
        // flyout show their loading state at once and fill when the
        // services connect.
        status = new StatusModel();
        dashboard = new DashboardModel();

        window = new MainWindow();
        window.AppWindow.Closing += (_, args) =>
        {
            // Closing the dashboard leaves the tray running, the way the
            // Mac keeps its menu-bar item after its window closes.
            if (!quitting)
            {
                args.Cancel = true;
                window.AppWindow.Hide();
            }
        };
        window.Activate();

        tray = new TrayIconHost(ShowFlyout, OpenWindow, RefreshQuota, Quit);
        Task.Run(BuildAsync);
    }

    /// <summary>The tray's flyout, the popover the Mac's menu-bar item
    /// opens: it shows what the status model already holds.</summary>
    private void ShowFlyout()
    {
        flyout ??= new FlyoutWindow();
        flyout.Attach(status, OpenWindow);
        flyout.ShowNearCursor();
    }

    private void RefreshQuota() => _ = status.RefreshAsync();

    /// <summary>
    /// Opens the store, imports what is new, applies the bundled prices,
    /// and starts every loop: the reconciler watching files, quota on its
    /// own schedule, the store's maintenance, and the daily price check.
    /// </summary>
    private async Task BuildAsync()
    {
#if DEBUG
        // A debug build given BURNLINE_MEDAL_SHEET draws every medal to that
        // folder and quits: the art inspected without the shelves first.
        if (Environment.GetEnvironmentVariable("BURNLINE_MEDAL_SHEET") is { Length: > 0 } sheetDirectory)
        {
            try
            {
                var written = await global::BurnlineApp.Medals.MedalSheet.RenderAsync(
                    Microsoft.Graphics.Canvas.CanvasDevice.GetSharedDevice(), sheetDirectory);
                foreach (var path in written)
                    Debug.WriteLine(path);
            }
            catch (Exception error)
            {
                Debug.WriteLine($"Medal sheets failed: {error}");
            }
            Quit();
            return;
        }
#endif
        var storeDirectory = LiveIngestion.DatabaseDirectory;
        var settingsPath = Path.Combine(storeDirectory, "settings.json");

        // A restore chosen before the last quit brings its settings with
        // its database; they are in place before anything reads them.
        var stagedSettings = DataService.TakeStagedSettings(storeDirectory);
        settings = new AppSettingsStore(settingsPath);
        if (stagedSettings is byte[] bytes)
            settings.Save(AppSettingsStore.Decode(bytes));
        var loaded = settings.Load();

        try
        {
            live = new LiveIngestion(AppContext.BaseDirectory, new ToastNotificationPoster(), loaded);

            // The comparisons are texture: without the corpus they are
            // left out, and everything else runs.
            try
            {
                live.Notifications.UseMilestones(ComparisonCorpus.Load(
                    Path.Combine(AppContext.BaseDirectory, "corpus", "comparisons.json")));
            }
            catch (ComparisonCorpusException failure)
            {
                Debug.WriteLine($"Comparisons are off: {failure.Message}");
            }

            try
            {
                live.Pricing.ApplyLocal();
            }
            catch (Exception failure)
            {
                Debug.WriteLine($"Bundled prices were not applied: {failure.Message}");
            }

            await live.Reconciler.ReconcileAsync();
            ui.TryEnqueue(Connected);

            loops.Add(Task.Run(() => live.Reconciler.RunAsync(stopping.Token)));
            loops.Add(Task.Run(() => live.Quota.RunAsync(stopping.Token)));
            loops.Add(Task.Run(() => live.Maintenance.RunAsync(stopping.Token)));
            loops.Add(Task.Run(() => PriceChecksAsync()));
            loops.Add(Task.Run(() => PumpChangesAsync()));
            loops.Add(Task.Run(() => UpdateChecksAsync()));
        }
        catch (Exception failure)
        {
            ui.TryEnqueue(() => Failed(StoreFailureExtensions.FromError(failure)));
        }
    }

    private void Connected()
    {
        if (live is null || window is null)
            return;
        // The models follow the pushed change feed from here on; the
        // window and the flyout render whatever they publish.
        status.Connect(live.Status, live.Quota, live.Changes, live.Calendar);
        dashboard.Connect(live.Aggregation, live.Catalog, live.Changes, live.Calendar);
        window.SetWired(dashboard, status,
            openFolder: () => OpenInExplorer(LiveIngestion.DatabaseDirectory));
    }

    private void Failed(StoreFailure failure)
    {
        if (window is null)
            return;
        window.SetFailure(failure,
            retry: failure.CanRetry ? (Action)(() => Relaunch()) : null,
            stage: backup => StageRestore(backup),
            cancel: () =>
            {
                LiveIngestion.CancelRestore();
                SetStatus("The staged restore is withdrawn.");
            },
            openFolder: () => OpenInExplorer(LiveIngestion.DatabaseDirectory));
    }

    private async Task PriceChecksAsync()
    {
        // The updater answers Fresh inside its daily window, so an hourly
        // ask costs one file read and never fetches before the day is up.
        using var timer = new PeriodicTimer(TimeSpan.FromHours(1));
        while (await timer.WaitForNextTickAsync(stopping.Token))
        {
            if (live is not null)
                _ = await live.Pricing.RefreshAsync(force: false);
        }
    }

    /// <summary>
    /// The Velopack channel's self-update: checks the release feed every
    /// six hours and, when a release is found, downloads it and applies it
    /// with a restart. The manager throws NotInstalledException everywhere
    /// the app is not a Velopack install — the MSIX channel updates through
    /// the store, a dev run through the debugger. A debug build points the
    /// manager at <c>BURNLINE_UPDATE_DIR</c> so a release feed can be
    /// rehearsed against a local folder.
    /// </summary>
    private async Task UpdateChecksAsync()
    {
        var first = true;
        while (!stopping.IsCancellationRequested)
        {
            try
            {
#if DEBUG
                var scratch = Environment.GetEnvironmentVariable("BURNLINE_UPDATE_DIR");
                var manager = string.IsNullOrEmpty(scratch)
                    ? new UpdateManager()
                    : new UpdateManager(scratch);
#else
                var manager = new UpdateManager();
#endif
                UpdateLog("checking for updates");
                var update = await manager.CheckForUpdatesAsync();
                if (update is not null)
                {
                    UpdateLog($"found {update.TargetFullRelease.Version}; downloading");
                    await manager.DownloadUpdatesAsync(update);
                    UpdateLog("downloaded; applying and restarting");
                    manager.ApplyUpdatesAndRestart(update);
                }
                else
                {
                    UpdateLog("no update");
                }
            }
            catch (NotInstalledException)
            {
                // Not a Velopack install (MSIX channel, dev run): there is
                // nothing to check with, now or ever.
                return;
            }
            catch (Exception failure)
            {
                // The check, the download or the apply failed for a reason
                // worth seeing; the next cycle tries again.
                UpdateLog("update failed: " + failure.GetType().Name + ": " + failure.Message);
            }

            var wait = first ? TimeSpan.FromMinutes(10) : TimeSpan.FromHours(6);
            first = false;
            try { await Task.Delay(wait, stopping.Token); }
            catch (OperationCanceledException) { return; }
        }
    }

    /// <summary>The update loop's own scratch log, so a silent failure in
    /// the apply step can be seen. Debug builds only; the release loop is
    /// silent by the same rule that keeps the app's console quiet.</summary>
    [Conditional("DEBUG")]
    private static void UpdateLog(string message)
    {
        try
        {
            File.AppendAllText(
                Path.Combine(LiveIngestion.DatabaseDirectory, "update-debug.log"),
                DateTime.UtcNow.ToString("o") + " " + message + Environment.NewLine);
        }
        catch (IOException)
        {
        }
    }

    private async Task PumpChangesAsync()
    {
        if (live is null)
            return;
        using var subscription = live.Changes.Subscribe();
        var reader = subscription.Reader;
        try
        {
            while (await reader.WaitToReadAsync(stopping.Token))
                while (reader.TryRead(out var change))
                    ui.TryEnqueue(() => Handle(change));
        }
        catch (OperationCanceledException)
        {
        }
    }

    private void Handle(StatusChange change)
    {
        // The figures are the models' business — they follow the same
        // feed themselves. The failure surface stays the app's, since its
        // ways out live here.
        if (change is StatusChange.Storage { Failure: { } failure })
            Failed(failure);
    }

    private void StageRestore(string backup)
    {
        try
        {
            var plan = LiveIngestion.StageRestore(backup);
            SetStatus($"Restore staged: the backup's {plan.Inspection.Events} events apply at the next launch.");
        }
        catch (Exception failure)
        {
            SetStatus($"The backup was not staged: {StoreFailureExtensions.FromError(failure).Cause}");
        }
    }

    private void SetStatus(string text)
    {
        ui.TryEnqueue(() => window?.SetStatus(text));
    }

    private void OpenWindow()
    {
        ui.TryEnqueue(() =>
        {
            window?.AppWindow.Show();
            window?.Activate();
        });
    }

    private static void OpenInExplorer(string folder)
    {
        if (Directory.Exists(folder))
            Process.Start(new ProcessStartInfo("explorer.exe", folder) { UseShellExecute = true });
    }

    /// <summary>
    /// Quits, and opens Burnline again once this process has gone, so the
    /// next run starts clean. A debug build passes its scratch store on
    /// through the environment, so a relaunch stays on the same store.
    /// </summary>
    private static void Relaunch()
    {
        var exe = Environment.ProcessPath;
        if (exe is null)
        {
            Application.Current.Exit();
            return;
        }
        var start = new ProcessStartInfo(exe) { UseShellExecute = false };
#if DEBUG
        foreach (System.Collections.DictionaryEntry entry in Environment.GetEnvironmentVariables())
            if (entry.Key is string key && key.StartsWith("BURNLINE_", StringComparison.Ordinal) &&
                entry.Value is string value)
                start.Environment[key] = value;
#endif
        Process.Start(start);
        Application.Current.Exit();
    }

    /// <summary>Leaves every loop, lets the store settle, and goes. The
    /// tray and the window go last, so nothing is torn down while it can
    /// still be seen.</summary>
    public void Quit()
    {
        quitting = true;
        stopping.Cancel();
        Task.Run(async () =>
        {
            try
            {
                await Task.WhenAll(loops);
            }
            catch (OperationCanceledException)
            {
            }
            live?.Maintenance.AtQuit();
            live?.Dispose();
            ui.TryEnqueue(() =>
            {
                tray?.Dispose();
                window?.Close();
                Application.Current.Exit();
            });
        });
    }
}
