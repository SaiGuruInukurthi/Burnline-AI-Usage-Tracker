//
//  LiveIngestion.cs
//  Burnline (Windows port)
//
//  Copyright (C) 2026 Challapalli Harshavardhan Reddy
//  Licensed under the GNU Affero General Public License v3. See LICENSE and NOTICE.
//

using System.Globalization;
using BurnlineCore.Models;
using BurnlineCore.Providers;
using BurnlineCore.Time;
using BurnlineProviders.Adapter;
using BurnlineProviders.Claude;
using BurnlineProviders.Codex;
using BurnlineProviders.Identity;
using BurnlineProviders.Quota;
using BurnlineServices.Aggregation;
using BurnlineServices.Data;
using BurnlineServices.Ingestion;
using BurnlineServices.Notifications;
using BurnlineServices.Pricing;
using BurnlineServices.Quota;
using BurnlineServices.Settings;
using BurnlineServices.Status;
using BurnlineStore.Database;
using BurnlineStore.Manifests;

namespace BurnlineServices.Ingestion;

/// <summary>
/// The app's ingestion, assembled: the database in its own folder, every
/// provider's adapter, the reconciler that keeps the one in step with the
/// other, the pricing updater, the store's maintenance, the aggregation the
/// dashboard reads, live quota, and the notifications it raises. The app
/// holds this and never sees the store behind it.
/// </summary>
public sealed class LiveIngestion : IDisposable
{
    public Reconciler Reconciler { get; }
    public PricingUpdater Pricing { get; }
    public StoreMaintenance Maintenance { get; }
    public AggregationService Aggregation { get; }
    public CatalogService Catalog { get; }
    public ActivityService Activity { get; }
    public DataService Data { get; }
    public QuotaActor Quota { get; }
    public NotificationService Notifications { get; }
    public StatusService Status { get; }
    /// <summary>Every change to usage and quota, for the interface.</summary>
    public ChangeFeed Changes { get; }
    public LocalCalendar Calendar { get; }
    /// <summary>Whether Claude Code's login may be read for its usage
    /// endpoint. The choice was taken when the readers were built, so a
    /// change takes the next launch.</summary>
    public bool ClaudeLogin { get; }

    private readonly BurnlineStore.Database.BurnlineDatabase database;
    private bool disposed;

    /// <summary>
    /// The app's assembly: the real adapters and quota readers against the
    /// store in the user's folder. <paramref name="resourcesDirectory"/>
    /// holds the shared <c>pricing</c> directory as bundled with the app.
    /// Throws when the database cannot be opened, such as when the store
    /// is newer than this build.
    /// </summary>
    public LiveIngestion(string resourcesDirectory, INotificationPoster poster,
                         AppSettings settings, TimeProvider? clock = null,
                         StoreLocation? location = null)
        : this(resourcesDirectory, poster, settings,
              clock ?? TimeProvider.System,
              location ?? Location(),
              readers: null, adapters: null, watcherFactory: null)
    {
    }

    /// <summary>
    /// The same assembly with everything outside the process passed in:
    /// where the database lives, the clock, how notifications are shown,
    /// how quota is read and which adapters read history. Tests assemble
    /// the app here against a scratch directory and stubs.
    /// </summary>
    public LiveIngestion(string resourcesDirectory, INotificationPoster poster,
                         AppSettings settings, TimeProvider clock, StoreLocation location,
                         IReadOnlyList<IQuotaReader>? readers = null,
                         IReadOnlyList<IUsageProviderAdapter>? adapters = null,
                         IFileWatcherFactory? watcherFactory = null)
    {
        ArgumentNullException.ThrowIfNull(poster);
        ClaudeLogin = settings.ClaudeLogin;
        // One resolver, so a repository both tools worked in is resolved
        // once.
        var resolver = new ProjectIdentityResolver();
        database = BurnlineStore.Database.BurnlineDatabase.Open(location, clock);
        database.Models.Sync(ModelAliasManifest.Load(
            Path.Combine(resourcesDirectory, "pricing", "model_aliases.json")));
        Pricing = new PricingUpdater(
            database,
            PricingManifest.Load(Path.Combine(resourcesDirectory, "pricing", "pricing.json")),
            Path.Combine(location.Directory, "pricing.json"),
            clock, settings.PricingUpdates);
        Maintenance = new StoreMaintenance(database, settings.Retention, settings.History, clock);

        // The user's zone, and their week, which the locale says when they
        // have not.
        var firstDay = settings.WeekStart ?? CultureInfo.CurrentCulture.DateTimeFormat.FirstDayOfWeek;
        Calendar = new LocalCalendar(TimeZoneInfo.Local, firstDay);
        var changes = new ChangeFeed();
        Changes = changes;
        var aggregation = new AggregationService(database, Calendar, clock);
        Aggregation = aggregation;
        Catalog = new CatalogService(database);
        Activity = new ActivityService(database, aggregation, Calendar, clock);
        Status = new StatusService(aggregation, Calendar, clock);

        var notifications = new NotificationService(
            database, poster, Calendar, clock, awardAchievements: Activity.AwardNow);
        Notifications = notifications;
        Quota = new QuotaActor(
            database,
            readers ?? DefaultReaders(settings.ClaudeLogin, clock),
            settings.Tracked, clock,
            onUpdate: notifications.HandleAsync,
            onStateChange: state =>
            {
                changes.Send(new StatusChange.Quota(state));
                return Task.CompletedTask;
            });

        Reconciler = new Reconciler(
            new IngestionActor(database, clock),
            adapters ?? DefaultAdapters(resolver),
            watcherFactory ?? new WindowsFileWatcherFactory(),
            clock, settings.Tracked,
            onNewUsage: async provider =>
            {
                Quota.NoteUsage(provider);
                changes.Send(new StatusChange.Usage(provider));
                await notifications.NoteUsageAsync();
            },
            onStorageChange: failure =>
            {
                changes.Send(new StatusChange.Storage(
                    failure is null ? null : new StoreFailure.Other(failure)));
                return Task.CompletedTask;
            });
        Data = new DataService(database, Reconciler, Changes, clock);
    }

    /// <summary>Starts tracking <paramref name="provider"/>: its history
    /// is imported now and its quota read from here on.</summary>
    public async Task TrackAsync(string provider)
    {
        await Reconciler.TrackAsync(provider);
        await Quota.TrackAsync(provider);
    }

    /// <summary>The quota readers the app ships with: each provider's
    /// preferred source first. Codex's app-server and Claude's usage
    /// endpoint see banked resets; the fallbacks do not.</summary>
    private static IReadOnlyList<IQuotaReader> DefaultReaders(bool claudeLogin, TimeProvider clock)
    {
        IClaudeCredentialSource credentials = claudeLogin
            ? new FileClaudeCredentials()
            : new UnreadClaudeCredentials();
        return
        [
            new FallbackQuotaReader(
            [
                new ClaudeUsageEndpointReader(credentials, clock: clock),
                new ClaudeCodeUsageReader(),
            ]),
            new FallbackQuotaReader([new CodexAppServerReader(), new CodexRolloutQuotaReader()]),
        ];
    }

    private static IReadOnlyList<IUsageProviderAdapter> DefaultAdapters(ProjectIdentityResolver resolver) =>
        [new ClaudeCodeAdapter(resolver: resolver), new CodexAdapter(resolver: resolver)];

    /// <summary>
    /// Stages <paramref name="backup"/> to replace the database at the next
    /// launch, for when the database could not be opened and so no live
    /// ingestion exists. The same checks apply as for any restore.
    /// </summary>
    public static RestorePlan StageRestore(string backup) =>
        DataService.StageRestore(backup, Location());

    /// <summary>Withdraws a restore staged by <see cref="StageRestore"/>.
    /// </summary>
    public static void CancelRestore()
    {
        DatabaseBackups.CancelStagedRestore(Location());
        try { File.Delete(Path.Combine(Location().Directory, DataService.StagedSettingsName)); }
        catch (IOException) { }
    }

    /// <summary>Where Burnline keeps the copies it takes before each
    /// update.</summary>
    public static string BackupsDirectory => Location().BackupsDirectory;

    /// <summary>
    /// The folder the database lives in, for Settings to show: the user's
    /// own, except in a debug build given <c>BURNLINE_STORE_DIR</c>, which
    /// runs the app against a throwaway database so an unreleased
    /// migration never reaches the real one. Release builds ignore the
    /// variable, as they ignore every debug override.
    /// </summary>
    public static string DatabaseDirectory => Location().Directory;

    internal static StoreLocation Location()
    {
#if DEBUG
        var scratch = Environment.GetEnvironmentVariable("BURNLINE_STORE_DIR");
        if (!string.IsNullOrEmpty(scratch))
            return new StoreLocation(scratch);
#endif
        return new StoreLocation(Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Burnline"));
    }

    public void Dispose()
    {
        if (disposed)
            return;
        disposed = true;
        database.Dispose();
    }

    /// <summary>
    /// The answer when the user has not allowed reading the login: the
    /// reader reports Claude as not signed in, with the reason, rather than
    /// pretending to look.
    /// </summary>
    internal sealed class UnreadClaudeCredentials : IClaudeCredentialSource
    {
        public ClaudeLogin Login(long now) => throw new QuotaReadException(
            QuotaReadError.NotSignedIn("Reading Claude Code's login is off; allow it in Settings."));
    }
}
