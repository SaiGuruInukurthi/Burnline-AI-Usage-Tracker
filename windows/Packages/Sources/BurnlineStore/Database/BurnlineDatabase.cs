//
//  BurnlineDatabase.cs
//  Burnline (Windows port)
//
//  Copyright (C) 2026 Challapalli Harshavardhan Reddy
//  Licensed under the GNU Affero General Public License v3. See LICENSE and NOTICE.
//

using BurnlineCore.Providers;
using BurnlineStore.Compaction;
using BurnlineStore.Ingestion;
using BurnlineStore.Repositories;
using BurnlineStore.Schema;
using Microsoft.Data.Sqlite;

namespace BurnlineStore.Database;

/// <summary>
/// The open database: one connection, the clock, and the provider rows. The
/// version is probed before anything opens the file for real, so a database
/// from a newer build is never touched at all (EC-D6); a restore the user
/// chose is applied while nothing holds the file; the migration then runs,
/// and the providers are seeded so a batch never creates its own.
///
/// Writes are transactions the caller closes; one instance is meant to be
/// owned by one actor, exactly as the app's ingestion actor owns the store on
/// the Mac. Reads and writes share the connection, so callers serialise.
/// </summary>
public sealed class BurnlineDatabase : IDisposable
{
    /// <summary>Seconds per rollup bucket. A boundary is always a multiple of it.</summary>
    public const long BucketSeconds = 900;

    /// <summary>The schema version that added per-event cache savings.</summary>
    private const int CacheSavingsVersion = 9;

    /// <summary>The schema version that queues interrupted pricing recalculations.</summary>
    private const int PendingRepricingVersion = 11;

    private readonly SqliteConnection connection;
    private readonly TimeProvider clock;
    private readonly Dictionary<string, long> providerIds;

    private BurnlineDatabase(
        SqliteConnection connection, TimeProvider clock, Dictionary<string, long> providerIds, StoreLocation location)
    {
        this.connection = connection;
        this.clock = clock;
        this.providerIds = providerIds;
        Location = location;
    }

    /// <summary>Where the database, its lock and its backups live.</summary>
    public StoreLocation Location { get; }

    /// <summary>Opens and migrates the database at
    /// <paramref name="databasePath"/>, creating it when absent, and returns
    /// the live store.</summary>
    public static BurnlineDatabase Open(string databasePath, TimeProvider clock) =>
        Open(new StoreLocation(
                 string.IsNullOrEmpty(Path.GetDirectoryName(databasePath))
                     ? "."
                     : Path.GetDirectoryName(databasePath)!,
                 Path.GetFileName(databasePath)),
             clock);

    /// <summary>Opens and migrates the database at the location, creating it
    /// when absent, and returns the live store.</summary>
    public static BurnlineDatabase Open(StoreLocation location, TimeProvider clock)
    {
        Directory.CreateDirectory(location.Directory);
        // A restore the user chose waits for this moment: nothing has the
        // file open yet.
        DatabaseBackups.ApplyStagedRestore(location, clock);

        var databaseFile = location.DatabaseFile;
        // The probe opens the file plainly: no journal switch, no pragmas, so
        // a newer file (EC-D6) is refused before anything writes to it, and a
        // file that is not SQLite fails here rather than mid-migration.
        var foundVersion = ProbeVersion(databaseFile, SchemaBundle.LatestVersion);

        new SchemaRunner(SchemaBundle.Default(), clock).Migrate(databaseFile, location.BackupsDirectory);

        var connection = BurnlineConnection.Open(databaseFile, creating: false);
        try
        {
            var now = clock.GetUtcNow().ToUnixTimeSeconds();
            foreach (var (key, displayName) in new[]
                     {
                         (ProviderKeys.ClaudeCode, "Claude Code"),
                         (ProviderKeys.Codex, "Codex"),
                     })
            {
                using var seed = new SqliteCommand(
                    """
                    INSERT INTO providers (key, display_name, created_at) VALUES ($key, $display, $now)
                    ON CONFLICT (key) DO NOTHING
                    """,
                    connection);
                seed.Parameters.AddWithValue("$key", key);
                seed.Parameters.AddWithValue("$display", displayName);
                seed.Parameters.AddWithValue("$now", now);
                seed.ExecuteNonQuery();
            }

            var ids = new Dictionary<string, long>();
            using (var load = new SqliteCommand("SELECT id, key FROM providers", connection))
            using (var reader = load.ExecuteReader())
            {
                while (reader.Read())
                    ids[reader.GetString(1)] = reader.GetInt64(0);
            }
            var database = new BurnlineDatabase(connection, clock, ids, location);

            // Schema 9 keeps cache savings per event, which only the pricer
            // can compute; events stored before it get theirs once, here.
            if (foundVersion is > 0 and < CacheSavingsVersion && SchemaBundle.LatestVersion >= CacheSavingsVersion)
            {
                database.Pricing.RepriceAll();
                if (SchemaBundle.LatestVersion >= PendingRepricingVersion)
                {
                    // The full pass already covered every queued version. Clear
                    // only after success, so a failed or interrupted pass
                    // retries.
                    database.Write((c, t) => new SqliteCommand("DELETE FROM pending_repricing", c, t).ExecuteNonQuery());
                }
            }
            return database;
        }
        catch
        {
            connection.Dispose();
            throw;
        }
    }

    public void Dispose() => connection.Dispose();

    public ModelRepository Models => new(this);
    public PricingRepository Pricing => new(this);
    public SourceStateRepository SourceStates => new(this);
    public ProjectRepository Projects => new(this);
    public SessionRepository Sessions => new(this);
    public IngestionWriter Ingestion => new(this);
    public QuotaRepository Quota => new(this);
    public NotificationRepository Notifications => new(this);

    /// <summary>The medals on the shelves, earned, announced and
    /// celebrated once each.</summary>
    public AchievementRepository Achievements => new(this);

    public Compactor Compaction => new(this);
    public Maintenance Maintenance => new(this);
    public ExportRepository Exports => new(this);

    /// <summary>The schema version recorded in the file.</summary>
    public int SchemaVersion() =>
        Convert.ToInt32(new SqliteCommand("PRAGMA user_version", connection).ExecuteScalar());

    /// <summary>
    /// A consistent copy of the whole database at <paramref name="file"/>,
    /// taken while ingestion keeps writing: SQLite copies a snapshot.
    /// </summary>
    public void BackupTo(string file)
    {
        using var destination = new SqliteConnection(
            new SqliteConnectionStringBuilder { DataSource = file, Mode = SqliteOpenMode.ReadWriteCreate, Pooling = false }
                .ToString());
        destination.Open();
        connection.BackupDatabase(destination);
    }

    /// <summary>
    /// The narrow reads the notification service lives on: a window's cost
    /// and processed tokens. The aggregation repository below answers
    /// everything the dashboard asks.
    /// </summary>
    internal AggregationReads TotalsRead => new(this);

    /// <summary>
    /// The aggregation queries: series, breakdowns, session counts, the
    /// figures every chart and table shows.
    /// </summary>
    public AggregationRepository Aggregation => new(this);

    /// <summary>The provider keys by their row ids, as seeded at open.</summary>
    internal IReadOnlyDictionary<string, long> ProviderIds => providerIds;

    /// <summary>The provider row ids by their keys, as seeded at open.</summary>
    internal IReadOnlyDictionary<long, string> ProvidersById =>
        providerIds.ToDictionary(pair => pair.Value, pair => pair.Key);

    /// <summary>The live connection, for the file-level statements SQLite
    /// refuses inside a transaction (VACUUM, the planner-statistics
    /// refresh). Only the store's own maintenance code uses it.</summary>
    internal SqliteConnection Connection => connection;

    /// <summary>The clock's current instant, in whole UTC seconds. Every row a
    /// transaction stamps takes it once, so one batch has one timestamp.</summary>
    public long NowEpochSeconds => clock.GetUtcNow().ToUnixTimeSeconds();

    /// <summary>The row id of <paramref name="providerKey"/>. Seeded at open,
    /// so a missing id is a programming error rather than data loss.</summary>
    public long ProviderId(string providerKey)
    {
        if (providerIds.TryGetValue(providerKey, out var id))
            return id;
        throw new StoreException($"no provider '{providerKey}' exists in this database");
    }

    /// <summary>One transaction: everything in <paramref name="body"/> commits,
    /// or none of it does.</summary>
    public T Write<T>(Func<SqliteConnection, SqliteTransaction, T> body)
    {
        using var transaction = connection.BeginTransaction();
        try
        {
            var result = body(connection, transaction);
            transaction.Commit();
            return result;
        }
        catch
        {
            transaction.Rollback();
            throw;
        }
    }

    /// <summary>One transaction that writes and returns nothing.</summary>
    public void Write(Action<SqliteConnection, SqliteTransaction> body) =>
        Write<object?>((connection, transaction) =>
        {
            body(connection, transaction);
            return null;
        });

    /// <summary>One read, no transaction: a single query's consistent view.</summary>
    public T Read<T>(Func<SqliteConnection, T> body) => body(connection);

    /// <summary>Reads the version recorded in the file without opening it for
    /// use: a plain connection that changes nothing, so a refusal never
    /// touches the file it refuses. Returns 0 for a file that is not there
    /// yet.</summary>
    private static int ProbeVersion(string databasePath, int understoodVersion)
    {
        if (!File.Exists(databasePath))
            return 0;
        using var probe = new SqliteConnection(
            new SqliteConnectionStringBuilder { DataSource = databasePath, Pooling = false }.ToString());
        probe.Open();
        try
        {
            // Reads the schema, which is what fails on a file that is not a
            // database.
            using (new SqliteCommand("SELECT COUNT(*) FROM sqlite_master", probe).ExecuteReader()) { }
            using var version = new SqliteCommand("PRAGMA user_version", probe);
            var found = Convert.ToInt32(version.ExecuteScalar());
            if (found > understoodVersion)
                throw new SchemaTooNewException(found, understoodVersion);
            return found;
        }
        catch (SchemaTooNewException)
        {
            throw;
        }
        catch (SqliteException error)
        {
            throw new SchemaException($"the file at '{databasePath}' is not a SQLite database: {error.Message}");
        }
    }
}
