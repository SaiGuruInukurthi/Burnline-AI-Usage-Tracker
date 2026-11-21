//
//  SourceFiles.cs
//  Burnline (Windows port)
//
//  Copyright (C) 2026 Challapalli Harshavardhan Reddy
//  Licensed under the GNU Affero General Public License v3. See LICENSE and NOTICE.
//

using Microsoft.Data.Sqlite;

namespace BurnlineStore.Ingestion;

/// <summary>Source file ids for one transaction, looked up or created once
/// each: a batch is nearly always one file.</summary>
internal sealed class SourceFiles
{
    private sealed record Key(long ProviderId, string Type, string? Path);

    private readonly Dictionary<Key, long> ids = new();

    public long Id(SqliteConnection connection, SqliteTransaction transaction,
                   long providerId, string type, string? path)
    {
        var key = new Key(providerId, type, path);
        if (ids.TryGetValue(key, out var id))
            return id;

        using (var find = new SqliteCommand(
                   "SELECT id FROM source_files WHERE provider_id = $provider AND source_type = $type AND path IS $path",
                   connection, transaction))
        {
            find.Parameters.AddWithValue("$provider", providerId);
            find.Parameters.AddWithValue("$type", type);
            find.Parameters.AddWithValue("$path", (object?)path ?? DBNull.Value);
            var found = find.ExecuteScalar();
            if (found is not null and not DBNull)
                id = Convert.ToInt64(found);
            else
            {
                using var insert = new SqliteCommand(
                    "INSERT INTO source_files (provider_id, source_type, path) VALUES ($provider, $type, $path)",
                    connection, transaction);
                insert.Parameters.AddWithValue("$provider", providerId);
                insert.Parameters.AddWithValue("$type", type);
                insert.Parameters.AddWithValue("$path", (object?)path ?? DBNull.Value);
                insert.ExecuteNonQuery();
                using var last = new SqliteCommand("SELECT last_insert_rowid()", connection, transaction);
                id = Convert.ToInt64(last.ExecuteScalar());
            }
        }
        ids[key] = id;
        return id;
    }
}
