//
//  DataService.cs
//  Burnline (Windows port)
//
//  Copyright (C) 2026 Challapalli Harshavardhan Reddy
//  Licensed under the GNU Affero General Public License v3. See LICENSE and NOTICE.
//

using System.Globalization;
using System.Text;
using System.Text.Json;
using BurnlineCore.Models;
using BurnlineCore.Providers;
using BurnlineCore.Time;
using BurnlineCore.Usage;
using BurnlineStore.Database;
using BurnlineStore.Repositories;
using BurnlineStore.Schema;
using BurnlineServices.Ingestion;
using BurnlineServices.Status;
using Microsoft.Data.Sqlite;

namespace BurnlineServices.Data;

/// <summary>A file format for exported usage.</summary>
public enum ExportFormat
{
    Csv,
    Json,
}

public static class ExportFormatExtensions
{
    public static string FileExtension(this ExportFormat format) => format switch
    {
        ExportFormat.Csv => "csv",
        ExportFormat.Json => "json",
        _ => throw new ArgumentOutOfRangeException(nameof(format)),
    };
}

public static class StoreFailureExtensions
{
    /// <summary>
    /// Any error from opening or writing the store, as the interface explains
    /// it. A failure the store already classified keeps its own wording.
    /// </summary>
    public static StoreFailure FromError(this Exception error)
    {
        // SQLite's own refusal codes, as the store distinguishes them.
        const int sqliteFull = 13;
        const int sqliteCorrupt = 11;
        const int sqliteNotADatabase = 26;

        return error switch
        {
            StoreException { Failure: { } failure } => failure,
            SchemaTooNewException newer => new StoreFailure.NewerVersion(newer.FoundVersion, newer.UnderstoodVersion),
            MigrationException migration => new StoreFailure.MigrationFailed(migration.BackupPath),
            SqliteException sqlite => (int)sqlite.SqliteErrorCode switch
            {
                sqliteFull => new StoreFailure.DiskFull(),
                sqliteCorrupt or sqliteNotADatabase => new StoreFailure.Corrupt(),
                _ => new StoreFailure.Other(sqlite.Message),
            },
            StoreException store => new StoreFailure.Other(store.Message),
            SchemaException schema => new StoreFailure.Other(schema.Message),
            _ => new StoreFailure.Other($"{error.GetType().Name}: {error.Message}"),
        };
    }
}

/// <summary>What a backup is, and the restore it stages, as the user sees them.</summary>
public sealed record RestorePlan(BackupInspection Inspection, bool IncludesSettings);

/// <summary>
/// The user's control over Burnline's copy of their history: export,
/// backup and restore, deletion, repair, and diagnostics. Provider files
/// are only ever read; every operation here works on Burnline's own data.
/// </summary>
public sealed class DataService(
    BurnlineDatabase database, Reconciler reconciler, ChangeFeed changes, TimeProvider? timeProvider = null)
{
    private readonly TimeProvider clock = timeProvider ?? TimeProvider.System;

    /// <summary>A backup is a folder holding the database and the settings.</summary>
    public const string BackupDatabaseName = "burnline.sqlite";
    public const string BackupSettingsName = "settings.json";
    /// <summary>Settings waiting for the next launch, with a staged database.</summary>
    internal const string StagedSettingsName = "burnline.pending-settings.json";

    // MARK: Export

    /// <summary>
    /// Writes <paramref name="dataset"/> to <paramref name="file"/> as
    /// <paramref name="format"/>, streaming, and returns how many rows it
    /// holds. A failure leaves no partial file behind.
    /// </summary>
    public long Export(ExportDataset dataset, ExportFormat format, string file)
    {
        var writer = new ExportWriter(file, ExportRepository.Columns(dataset), format);
        try
        {
            var rows = database.Exports.Rows(dataset, writer.Write);
            writer.Finish();
            return rows;
        }
        catch
        {
            writer.Abandon();
            throw;
        }
    }

    // MARK: Backup and restore

    /// <summary>
    /// A backup folder at <paramref name="folder"/>: a consistent copy of the
    /// database, and <paramref name="settings"/>, the app's preferences,
    /// which hold no secrets.
    /// </summary>
    public void Backup(string folder, byte[] settings)
    {
        // Only a folder this attempt creates may be removed on failure.
        var existed = Directory.Exists(folder);
        try
        {
            Directory.CreateDirectory(folder);
            database.BackupTo(Path.Combine(folder, BackupDatabaseName));
            File.WriteAllBytes(Path.Combine(folder, BackupSettingsName), settings);
        }
        catch
        {
            if (!existed)
                try { Directory.Delete(folder, recursive: true); } catch (IOException) { }
            throw;
        }
    }

    /// <summary>
    /// Checks <paramref name="backup"/>, a backup folder or a bare database
    /// file, and stages it to replace the database at the next launch.
    /// Nothing changes until then; a backup that fails its check stages
    /// nothing.
    /// </summary>
    public RestorePlan StageRestore(string backup) => StageRestore(backup, database.Location);

    /// <summary>
    /// The same staging for when the database could not be opened at all,
    /// so no instance of this service exists: the app's failure surface
    /// stages a backup against a store it names itself.
    /// </summary>
    public static RestorePlan StageRestore(string backup, StoreLocation location)
    {
        var isFolder = Directory.Exists(backup);
        var file = isFolder ? Path.Combine(backup, BackupDatabaseName) : backup;
        var staged = Path.Combine(location.Directory, StagedSettingsName);
        try
        {
            var inspection = DatabaseBackups.StageRestore(file, location, SchemaBundle.LatestVersion);
            if (File.Exists(staged))
                File.Delete(staged);
            var includesSettings = isFolder && File.Exists(Path.Combine(backup, BackupSettingsName));
            if (includesSettings)
                File.Copy(Path.Combine(backup, BackupSettingsName), staged, overwrite: true);
            return new RestorePlan(inspection, includesSettings);
        }
        catch
        {
            DatabaseBackups.CancelStagedRestore(location);
            try { File.Delete(staged); } catch (IOException) { }
            throw;
        }
    }

    public void CancelRestore()
    {
        DatabaseBackups.CancelStagedRestore(database.Location);
        try { File.Delete(Path.Combine(database.Location.Directory, StagedSettingsName)); } catch (IOException) { }
    }

    /// <summary>
    /// The settings a restore staged, taken once at launch before anything
    /// reads the preferences. Null when none wait.
    /// </summary>
    public static byte[]? TakeStagedSettings(string directory)
    {
        var file = Path.Combine(directory, StagedSettingsName);
        try
        {
            if (!File.Exists(file))
                return null;
            return File.ReadAllBytes(file);
        }
        catch (IOException)
        {
            return null;
        }
        finally
        {
            try { File.Delete(file); } catch (IOException) { }
        }
    }

    // MARK: Deletion

    /// <summary>
    /// Deletes the scope's history from Burnline's store, then returns the
    /// space to the disk and tells every page to read again.
    /// </summary>
    public DeletionReport Delete(DeletionScope scope)
    {
        var report = database.Delete(scope);
        try { database.Compaction.ReclaimSpace(); } catch (SqliteException) { }
        Announce();
        return report;
    }

    // MARK: Repair

    /// <summary>Reads every provider's history again from the start.</summary>
    public async Task RescanFromStartAsync()
    {
        await reconciler.RescanFromStartAsync();
        Announce();
    }

    /// <summary>Rebuilds the quarter-hour totals of uncompacted time from its events.</summary>
    public void RebuildTotals()
    {
        database.Compaction.RebuildRollups();
        Announce();
    }

    /// <summary>
    /// Re-applies the model manifest to stored events, then re-prices them.
    /// Returns how many events changed model.
    /// </summary>
    public long ReapplyModelNames()
    {
        var moved = database.RemapModels();
        if (moved > 0)
            database.Pricing.RepriceAll();
        Announce();
        return moved;
    }

    /// <summary>
    /// Re-prices every stored event from the versioned price history, each
    /// at the price in force when it happened, never today's.
    /// </summary>
    public long RecalculatePrices()
    {
        var repriced = database.Pricing.RepriceAll();
        Announce();
        return repriced;
    }

    public DatabaseCheck Check() => database.Check();

    /// <summary>Every page reads again: the store changed under all of them.</summary>
    private void Announce()
    {
        foreach (var provider in ProviderKeys.All)
            changes.Send(new StatusChange.Usage(provider));
    }

    // MARK: Diagnostics

    /// <summary>
    /// A plain-text report for a bug report: versions, sizes, counts, sync
    /// results and failures. It holds no usage figure, project, session,
    /// path or credential, and the home folder is written as
    /// <c>~</c>.
    /// </summary>
    public string Diagnostics(string app, IReadOnlyList<string> settings)
    {
        var lines = new List<string>
        {
            "Burnline diagnostics",
            "App: " + app,
            "Windows: " + Environment.OSVersion.VersionString,
        };
        lines.AddRange(settings.Select(setting => "Setting: " + setting));
        lines.AddRange(StoreLines());
        var health = reconciler.Health();
        var latest = reconciler.Latest();
        foreach (var provider in ProviderKeys.All)
        {
            var line = $"{provider}: {Describe(health.GetValueOrDefault(provider))}";
            if (latest.TryGetValue(provider, out var result))
                line += $"; last sync read {result.FilesRead} files, {result.FilesUnchanged} unchanged, " +
                        $"{result.UnreadableFiles} unreadable, {result.EventsWritten} events written, " +
                        $"{result.Issues} issues";
            lines.Add(line);
        }
        try
        {
            var check = database.Check();
            lines.Add(check.IsHealthy ? "Check: healthy" : "Check: " + string.Join("; ", check.Problems));
        }
        catch (StoreException)
        {
        }
        return Redact(string.Join("\n", lines));
    }

    private List<string> StoreLines()
    {
        var lines = new List<string>();
        try { lines.Add("Schema: " + database.SchemaVersion()); } catch (StoreException) { lines.Add("Schema: unreadable"); }

        var bytes = 0L;
        var files = 0;
        try
        {
            foreach (var path in Directory.EnumerateFiles(database.Location.Directory))
            {
                files++;
                bytes += new FileInfo(path).Length;
            }
        }
        catch (IOException) { }
        lines.Add($"Store: {Bytes(bytes)} in {files} files, {DatabaseBackups.List(database.Location.BackupsDirectory).Count} backups");

        try
        {
            var counts = database.DiagnosticCounts();
            lines.Add("Rows: " + string.Join(", ",
                counts.OrderBy(pair => pair.Key, StringComparer.Ordinal)
                    .Select(pair => $"{pair.Key} {pair.Value}")));
        }
        catch (StoreException) { }

        try
        {
            var boundary = database.Compaction.CompactedBefore();
            if (boundary > 0)
                lines.Add("Compacted before: " +
                          DateTimeOffset.FromUnixTimeSeconds(boundary).UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ssZ"));
        }
        catch (StoreException) { }
        return lines;
    }

    private static string Describe(ProviderHealth? health) => health switch
    {
        null => "not yet synced",
        { Kind: ProviderHealthKind.Healthy } =>
            "healthy, synced " + Iso(health.LastImportSeconds!.Value),
        { Kind: ProviderHealthKind.Degraded } =>
            "degraded since " + Iso(health.SinceSeconds!.Value) + ": " + health.Reason,
        { Kind: ProviderHealthKind.NotInstalled } => "not installed",
        { Kind: ProviderHealthKind.Unavailable } => "unavailable: " + health.Reason,
        _ => "not yet synced",
    };

    private static string Iso(long seconds) =>
        DateTimeOffset.FromUnixTimeSeconds(seconds).UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ssZ");

    private static string Bytes(long value)
    {
        string[] units = ["B", "KB", "MB", "GB", "TB"];
        var unit = 0;
        double size = value;
        while (size >= 1024 && unit < units.Length - 1)
        {
            size /= 1024;
            unit++;
        }
        return unit == 0
            ? $"{value} B"
            : size.ToString("0.#", CultureInfo.InvariantCulture) + " " + units[unit];
    }

    /// <summary>The home folder as <c>~</c>, so the report does not carry the user's name.</summary>
    internal static string Redact(string text)
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (home.Length == 0 || home == "/")
            return text;
        return text.Replace(home, "~");
    }
}

/// <summary>
/// Streams rows a megabyte at a time, replacing the destination only once
/// the complete export has been written and closed.
/// </summary>
internal sealed class ExportWriter
{
    private const int FlushBytes = 1 << 20;

    private readonly string file;
    private readonly string directory;
    private readonly string staged;
    private FileStream? handle;
    private readonly string[] columns;
    private readonly ExportFormat format;
    private readonly List<byte> buffer = [];
    private bool first = true;

    public ExportWriter(string file, string[] columns, ExportFormat format)
    {
        this.file = file;
        // A sibling staging folder is on the same volume, so the final move
        // replaces an existing destination atomically.
        directory = Path.Combine(
            Path.GetDirectoryName(file) is { } parent ? parent : ".",
            $".burnline-export-{Guid.NewGuid():N}");
        staged = Path.Combine(directory, "export");
        this.columns = columns;
        this.format = format;
        try
        {
            Directory.CreateDirectory(directory);
            handle = new FileStream(staged, FileMode.CreateNew, FileAccess.Write);
        }
        catch
        {
            handle?.Dispose();
            handle = null;
            try { Directory.Delete(directory, recursive: true); } catch (IOException) { }
            throw;
        }
        switch (format)
        {
            case ExportFormat.Csv:
                Append(string.Join(",", columns) + "\n");
                break;
            case ExportFormat.Json:
                Append("[");
                break;
        }
    }

    public void Write(IReadOnlyList<ExportValue> values)
    {
        switch (format)
        {
            case ExportFormat.Csv:
                Append(string.Join(",", values.Select(Csv)) + "\n");
                break;
            case ExportFormat.Json:
                var fields = new string[columns.Length];
                for (var index = 0; index < columns.Length; index++)
                    fields[index] = $"{JsonText(columns[index])}:{JsonText(values[index])}";
                Append((first ? "\n" : ",\n") + "{" + string.Join(",", fields) + "}");
                break;
        }
        first = false;
        if (buffer.Count >= FlushBytes)
            Flush();
    }

    public void Finish()
    {
        if (format == ExportFormat.Json)
            Append(first ? "]\n" : "\n]\n");
        Flush();
        handle?.Dispose();
        handle = null;
        File.Move(staged, file, overwrite: true);
        try { Directory.Delete(directory, recursive: true); } catch (IOException) { }
    }

    public void Abandon()
    {
        handle?.Dispose();
        handle = null;
        try { Directory.Delete(directory, recursive: true); } catch (IOException) { }
    }

    private void Append(string text) => buffer.AddRange(Encoding.UTF8.GetBytes(text));

    private void Flush()
    {
        if (buffer.Count == 0 || handle is null)
            return;
        handle.Write([.. buffer]);
        buffer.Clear();
    }

    /// <summary>RFC 4180: quoted when it holds a comma, quote or line break.</summary>
    private static string Csv(ExportValue value) => value switch
    {
        ExportValue.Null => "",
        ExportValue.Integer number => number.Value.ToString(CultureInfo.InvariantCulture),
        ExportValue.Text text when text.Value.IndexOfAny([',', '"', '\n', '\r']) < 0 => text.Value,
        ExportValue.Text text => "\"" + text.Value.Replace("\"", "\"\"") + "\"",
        _ => "",
    };

    private static string JsonText(ExportValue value) => value switch
    {
        ExportValue.Null => "null",
        ExportValue.Integer number => number.Value.ToString(CultureInfo.InvariantCulture),
        ExportValue.Text text => JsonText(text.Value),
        _ => "null",
    };

    private static string JsonText(string text) =>
        JsonSerializer.Serialize(text);
}
