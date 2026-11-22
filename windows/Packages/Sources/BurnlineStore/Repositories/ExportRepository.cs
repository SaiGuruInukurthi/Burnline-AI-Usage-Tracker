//
//  ExportRepository.cs
//  Burnline (Windows port)
//
//  Copyright (C) 2026 Challapalli Harshavardhan Reddy
//  Licensed under the GNU Affero General Public License v3. See LICENSE and NOTICE.
//

using System.Globalization;
using BurnlineCore.Models;
using BurnlineStore.Database;
using Microsoft.Data.Sqlite;

namespace BurnlineStore.Repositories;

/// <summary>
/// Normalized rows for export, streamed so a history of millions of events
/// is never held in memory. Times are UTC in ISO 8601, and money is exact
/// US dollars written from nanodollars, never through floating point.
/// </summary>
public sealed class ExportRepository(BurnlineDatabase database)
{
    public static string[] Columns(ExportDataset dataset) => dataset switch
    {
        ExportDataset.Events =>
        [
            "timestamp", "provider", "model", "project", "session", "input_tokens", "cached_input_tokens",
            "cache_write_tokens", "cache_write_1h_tokens", "output_tokens", "reasoning_tokens", "cost_usd",
            "cache_savings_usd", "pricing_confidence", "service_tier",
        ],
        ExportDataset.Totals =>
        [
            "bucket_start", "provider", "model", "project", "events", "input_tokens", "cached_input_tokens",
            "cache_write_tokens", "cache_write_1h_tokens", "output_tokens", "reasoning_tokens", "cost_usd",
            "unpriced_events", "cache_savings_usd",
        ],
        _ => throw new StoreException($"unknown export dataset '{dataset}'"),
    };

    /// <summary>
    /// Calls <paramref name="body"/> with each row's values, in
    /// <see cref="Columns"/> order, oldest first. The buffer is reused for
    /// every row, as a streaming export intends: copy what you keep.
    /// Returns how many rows there were.
    /// </summary>
    public long Rows(ExportDataset dataset, Action<IReadOnlyList<ExportValue>> body) =>
        database.Read(connection =>
        {
            using var command = new SqliteCommand(Query(dataset), connection);
            using var reader = command.ExecuteReader();
            var count = 0L;
            var values = new ExportValue[reader.FieldCount];
            while (reader.Read())
            {
                for (var column = 0; column < values.Length; column++)
                    values[column] = ValueOf(reader, column);
                body(values);
                count++;
            }
            return count;
        });

    private static ExportValue ValueOf(SqliteDataReader reader, int column)
    {
        if (reader.IsDBNull(column))
            return new ExportValue.Null();
        return reader.GetFieldType(column) switch
        {
            Type type when type == typeof(long) => new ExportValue.Integer(reader.GetInt64(column)),
            Type type when type == typeof(string) => new ExportValue.Text(reader.GetString(column)),
            Type type when type == typeof(double) =>
                new ExportValue.Text(reader.GetDouble(column).ToString(CultureInfo.InvariantCulture)),
            _ => new ExportValue.Null(),
        };
    }

    /// <summary><c>12.345678901</c> from nanodollars, exactly.</summary>
    private static string Dollars(string column) =>
        "CASE WHEN " + column + " IS NULL THEN NULL ELSE printf('%s%d.%09d', CASE WHEN " + column +
        " < 0 THEN '-' ELSE '' END, abs(" + column + " / 1000000000), abs(" + column +
        " % 1000000000)) END";

    /// <summary>
    /// A project is named as the dashboard names it: after the one it is
    /// merged into, by the user's alias where there is one.
    /// </summary>
    private const string Project = "coalesce(root.user_alias, root.display_name)";

    internal static string Query(ExportDataset dataset) => dataset switch
    {
        ExportDataset.Events => $$"""
            {{AggregationRepository.ProjectRoots}}
            SELECT strftime('%Y-%m-%dT%H:%M:%SZ', e.timestamp, 'unixepoch'), p.key, m.canonical_name,
                   {{Project}}, s.source_session_id, e.input_tokens, e.cached_input_tokens, e.cache_write_tokens,
                   e.cache_write_1h_tokens, e.output_tokens, e.reasoning_tokens, {{Dollars("e.cost_nanos")}},
                   {{Dollars("e.cache_savings_nanos")}}, e.pricing_confidence, e.service_tier
            FROM usage_events e
            JOIN providers p ON p.id = e.provider_id
            LEFT JOIN models m ON m.id = e.model_id
            LEFT JOIN roots ON roots.id = e.project_id
            LEFT JOIN projects root ON root.id = roots.root
            LEFT JOIN sessions s ON s.id = e.session_id
            ORDER BY e.timestamp, e.id
            """,
        ExportDataset.Totals => $$"""
            {{AggregationRepository.ProjectRoots}}
            SELECT strftime('%Y-%m-%dT%H:%M:%SZ', r.bucket * {{BurnlineDatabase.BucketSeconds}}, 'unixepoch'),
                   p.key, m.canonical_name, {{Project}}, r.events, r.input_tokens, r.cached_input_tokens,
                   r.cache_write_tokens, r.cache_write_1h_tokens, r.output_tokens, r.reasoning_tokens,
                   {{Dollars("r.cost_nanos")}}, r.unpriced_events, {{Dollars("r.cache_savings_nanos")}}
            FROM usage_rollups r
            JOIN providers p ON p.id = r.provider_id
            LEFT JOIN models m ON m.id = r.model_id
            LEFT JOIN roots ON roots.id = r.project_id
            LEFT JOIN projects root ON root.id = roots.root
            ORDER BY r.bucket, p.key, r.model_id, r.project_id
            """,
        _ => throw new StoreException($"unknown export dataset '{dataset}'"),
    };
}
