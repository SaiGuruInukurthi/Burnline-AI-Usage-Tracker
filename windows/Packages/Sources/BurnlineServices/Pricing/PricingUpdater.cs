//
//  PricingUpdater.cs
//  Burnline (Windows port)
//
//  Copyright (C) 2026 Challapalli Harshavardhan Reddy
//  Licensed under the GNU Affero General Public License v3. See LICENSE and NOTICE.
//

using BurnlineStore.Database;
using BurnlineStore.Manifests;
using BurnlineStore.Repositories;

namespace BurnlineServices.Pricing;

/// <summary>
/// Keeps prices current: the manifest bundled with the app, then a newer
/// copy fetched from Burnline's repository at most once a day.
///
/// The fetch is the only network call ingestion makes. It downloads a public
/// file and sends nothing about the user; it can be switched off, and
/// without it the bundled prices still price all history. A fetched
/// manifest is used only if it keeps every version already known exactly as
/// it was, so a bad or tampered file can add prices but never move
/// historical cost. Whatever is added re-prices the events it covers, and
/// nothing else.
/// </summary>
public sealed class PricingUpdater
{
    /// <summary>Where the scheduled pricing job publishes. A data-only
    /// branch, so price updates never wait on an app release or touch
    /// <c>main</c> directly.</summary>
    public const string DefaultUrl =
        "https://raw.githubusercontent.com/igharsha7/Burnline-AI-Usage-Tracker/pricing-data/shared/pricing/pricing.json";

    /// <summary>LiteLLM, the generator's source, changes several times a
    /// day; prices themselves change rarely, so a day is fresh
    /// enough.</summary>
    public const long RefreshIntervalSeconds = 86_400;

    private static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(30);
    private static readonly HttpClient Downloader = new() { Timeout = RequestTimeout };

    /// <summary>A fetch, injectable so no test touches the network.</summary>
    public delegate Task<byte[]> Fetch(string url);

    public enum OutcomeKind
    {
        Disabled,
        /// <summary>The cached copy is younger than the refresh interval.</summary>
        Fresh,
        Unchanged,
        /// <summary>New versions were added and <c>Repriced</c> events updated.</summary>
        Updated,
        /// <summary>The download failed or was refused; the reason is for diagnostics.</summary>
        Failed,
    }

    public sealed record Outcome(OutcomeKind Kind, int Versions = 0, int Repriced = 0, string? Failure = null)
    {
        public static readonly Outcome Disabled = new(OutcomeKind.Disabled);
        public static readonly Outcome Fresh = new(OutcomeKind.Fresh);
        public static readonly Outcome Unchanged = new(OutcomeKind.Unchanged);
        public static Outcome Updated(int versions, int repriced) =>
            new(OutcomeKind.Updated, versions, repriced);
        public static Outcome Failed(string reason) => new(OutcomeKind.Failed, Failure: reason);
    }

    private readonly BurnlineDatabase database;
    private readonly PricingManifest bundled;
    private readonly string cacheFile;
    private readonly string url;
    private readonly TimeProvider clock;
    private readonly Fetch fetch;
    private readonly PricingCacheStore cache;
    private bool enabled;

    public PricingUpdater(BurnlineDatabase database, PricingManifest bundled, string cacheFile, TimeProvider clock,
                          bool enabled = true, Fetch? fetch = null, string url = DefaultUrl,
                          PricingCacheStore? cache = null)
    {
        this.database = database;
        this.bundled = bundled;
        this.cacheFile = cacheFile;
        this.url = url;
        this.clock = clock;
        this.enabled = enabled;
        this.fetch = fetch ?? Download;
        this.cache = cache ?? new FilePricingCacheStore();
    }

    /// <summary>Applies the bundled manifest and the last fetched copy,
    /// re-pricing what they add. Runs before the first sync, so new events
    /// price on arrival.</summary>
    public int ApplyLocal()
    {
        var repriced = Apply(bundled);
        var cached = TryLoadCached();
        if (cached is not null && cached.Preserves(bundled))
            repriced += Apply(cached);
        return repriced;
    }

    /// <summary>Switches the daily fetch on or off, as Settings does.</summary>
    public void SetEnabled(bool value) => enabled = value;

    /// <summary>How many price versions are known, and when prices were
    /// last fetched.</summary>
    public (long Versions, DateTimeOffset? FetchedAt) Info() =>
        (database.Pricing.Count(), cache.LastWrittenUtc(cacheFile));

    /// <summary>Fetches a newer manifest if the cached one is older than a
    /// day, or now when <paramref name="force"/>, as Settings' Check Now
    /// does.</summary>
    public async Task<Outcome> RefreshAsync(bool force = false)
    {
        if (!enabled)
            return Outcome.Disabled;
        // A cache dated after now means the clock went back; fetch rather than trust it.
        var fetchedAt = cache.LastWrittenUtc(cacheFile);
        if (!force && fetchedAt is not null)
        {
            var age = clock.GetUtcNow().ToUnixTimeSeconds() - fetchedAt.Value.ToUnixTimeSeconds();
            if (age >= 0 && age < RefreshIntervalSeconds)
                return Outcome.Fresh;
        }

        byte[] data;
        try
        {
            data = await fetch(url).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            return Outcome.Failed($"download: {ex.Message}");
        }

        PricingManifest manifest;
        try
        {
            manifest = PricingManifest.Decode(data);
        }
        catch (PricingManifestException ex)
        {
            return Outcome.Failed($"unreadable: {ex.Message}");
        }

        // The fetched copy may only add: it must keep every bundled version,
        // and every version the previously fetched copy carried.
        if (!manifest.Preserves(bundled))
            return Outcome.Failed("refused: it changes prices already recorded");
        var previous = TryLoadCached();
        if (previous is not null && !manifest.Preserves(previous))
            return Outcome.Failed("refused: it changes prices already recorded");

        try
        {
            var before = database.Pricing.Count();
            var repriced = Apply(manifest);
            // Dated by the injected clock, the one freshness is judged against.
            cache.WriteAtomically(cacheFile, data, clock.GetUtcNow());
            var added = database.Pricing.Count() - before;
            return added == 0 ? Outcome.Unchanged : Outcome.Updated((int)added, repriced);
        }
        catch (Exception ex)
        {
            return Outcome.Failed($"store: {ex.Message}");
        }
    }

    /// <summary>Commits the manifest's new versions and finishes the
    /// re-pricing they queue; a crash in between is repaired at the next
    /// launch by the same queue.</summary>
    private int Apply(PricingManifest manifest)
    {
        database.Pricing.Apply(manifest);
        return (int)database.Pricing.RepricePending();
    }

    private PricingManifest? TryLoadCached()
    {
        var contents = cache.TryReadBytes(cacheFile);
        if (contents is null)
            return null;
        try
        {
            return PricingManifest.Decode(contents);
        }
        catch (PricingManifestException)
        {
            return null;
        }
    }

    /// <summary>A plain HTTPS GET with no cookies, cache or credentials, so
    /// the request carries nothing beyond the URL.</summary>
    private static async Task<byte[]> Download(string url)
    {
        using var response = await Downloader.GetAsync(url).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadAsByteArrayAsync().ConfigureAwait(false);
    }
}
