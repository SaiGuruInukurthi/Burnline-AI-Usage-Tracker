//
//  AggregationRepository.cs
//  Burnline (Windows port)
//
//  Copyright (C) 2026 Challapalli Harshavardhan Reddy
//  Licensed under the GNU Affero General Public License v3. See LICENSE and NOTICE.
//

using System.Text.Json;
using BurnlineCore.Models;
using BurnlineCore.Money;
using BurnlineCore.Providers;
using BurnlineCore.Time;
using BurnlineCore.Usage;
using BurnlineStore.Database;
using Microsoft.Data.Sqlite;

namespace BurnlineStore.Repositories;

/// <summary>Where a query's sums come from.</summary>
public enum AggregationSource
{
    /// <summary>15-minute rollups: any range, edges rounded to quarter hours.</summary>
    Rollups,

    /// <summary>Events: exact edges, but only since the compaction boundary.</summary>
    Events,
}

/// <summary>
/// The aggregation queries. Bucketing happens in SQL: the caller passes
/// the bucket edges, worked out on the user's calendar, as a JSON list that
/// each query joins against an index, so a day of 23 hours or an hour
/// starting at half past is exact and nothing is grouped in C#.
///
/// Rollups answer everything at 15-minute resolution, compacted history
/// included. Events answer what rollups cannot: minute buckets and
/// sessions, both only for history still within the detail window.
/// </summary>
public sealed class AggregationRepository(BurnlineDatabase database)
{
    /// <summary>
    /// Totals per bucket and group, one dictionary per bucket. A bucket or
    /// group without usage is absent from its dictionary. The dictionaries
    /// are the caller's to fold together, as the aggregation service does
    /// when it merges part-quarter edges into whole-quarter reads.
    /// </summary>
    public IReadOnlyList<Dictionary<GroupKey, UsageTotals>> Series(
        IReadOnlyList<TimeWindow> buckets, Grouping grouping, UsageFilters filters, AggregationSource source)
    {
        if (buckets.Count == 0)
            return Array.Empty<Dictionary<GroupKey, UsageTotals>>();
        var effective = filters.Sessions.Count == 0 ? source : AggregationSource.Events;
        var edges = new long[buckets.Count][];
        for (var index = 0; index < buckets.Count; index++)
        {
            edges[index] = effective == AggregationSource.Rollups
                ? [index, BucketAtOrAfter(buckets[index].StartUtcSeconds), BucketAtOrAfter(buckets[index].EndUtcSeconds)]
                : [index, buckets[index].StartUtcSeconds, buckets[index].EndUtcSeconds];
        }
        var query = Query(effective, grouping, bySession: false, filters, edges);

        return database.Read(connection =>
        {
            var result = new Dictionary<GroupKey, UsageTotals>[buckets.Count];
            for (var index = 0; index < buckets.Count; index++)
                result[index] = new Dictionary<GroupKey, UsageTotals>();

            using var command = connection.CreateCommand();
            command.CommandText = query.Sql;
            Bind(command, query.Parameters);
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                var index = (int)reader.GetInt64(0);
                result[index][Key(grouping, reader.GetInt64(1))] = TotalsFrom(reader, 2);
            }
            return result;
        });
    }

    /// <summary>
    /// One row per group over the window, largest cost first, named for
    /// display. Sessions always read events; other groupings read
    /// <paramref name="source"/>.
    /// </summary>
    public IReadOnlyList<BreakdownRow> Breakdown(
        TimeWindow window, BreakdownKey by, UsageFilters filters, AggregationSource source = AggregationSource.Rollups)
    {
        var effective = by == BreakdownKey.Session || filters.Sessions.Count > 0
            ? AggregationSource.Events
            : source;
        long[] edge = effective == AggregationSource.Rollups
            ? [0L, BucketAtOrAfter(window.StartUtcSeconds), BucketAtOrAfter(window.EndUtcSeconds)]
            : [0L, window.StartUtcSeconds, window.EndUtcSeconds];
        var query = Query(effective, by.GroupingOf(), bySession: by == BreakdownKey.Session, filters, [edge]);

        return database.Read(connection =>
        {
            var names = NamesFor(by, connection);
            var rows = new List<BreakdownRow>();
            using var command = connection.CreateCommand();
            command.CommandText = query.Sql;
            Bind(command, query.Parameters);
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                var group = by == BreakdownKey.Session
                    ? new GroupKey.OfSession(reader.GetInt64(1))
                    : Key(by.GroupingOf(), reader.GetInt64(1));
                var lastUsed = reader.IsDBNull(13) ? (long?)null : reader.GetInt64(13);
                rows.Add(new BreakdownRow(
                    group,
                    NameOf(group, names),
                    ProviderOf(group, names),
                    IsModel(group, names),
                    TotalsFrom(reader, 2),
                    lastUsed));
            }
            rows.Sort((left, right) =>
            {
                var byCost = right.Totals.Cost.Value.CompareTo(left.Totals.Cost.Value);
                return byCost != 0 ? byCost : right.Totals.Tokens.Processed.CompareTo(left.Totals.Tokens.Processed);
            });
            return rows;
        });
    }

    /// <summary>
    /// The cost of each span-second stretch of the window that holds priced
    /// usage, in no particular order: how hard the history worked when it
    /// worked, for judging how hard the present is. Reads events, so
    /// compacted history adds none.
    /// </summary>
    public IReadOnlyList<long> BusySpanCosts(TimeWindow window, long spanSeconds)
    {
        if (window.StartUtcSeconds >= window.EndUtcSeconds || spanSeconds <= 0)
            return Array.Empty<long>();
        return database.Read(connection =>
        {
            using var command = connection.CreateCommand();
            command.CommandText =
                """
                SELECT sum(cost_nanos) AS cost FROM usage_events
                WHERE timestamp >= $start AND timestamp < $end AND cost_nanos IS NOT NULL
                GROUP BY timestamp / $span HAVING cost > 0
                """;
            command.Parameters.AddWithValue("$start", window.StartUtcSeconds);
            command.Parameters.AddWithValue("$end", window.EndUtcSeconds);
            command.Parameters.AddWithValue("$span", spanSeconds);

            var costs = new List<long>();
            using var reader = command.ExecuteReader();
            while (reader.Read())
                costs.Add(reader.GetInt64(0));
            return (IReadOnlyList<long>)costs;
        });
    }

    /// <summary>
    /// Sessions active at some point in the window. Under a model filter,
    /// the sessions that used one of the models in it, which only events
    /// know, so compacted history counts none.
    /// </summary>
    public long Sessions(TimeWindow window, UsageFilters filters)
    {
        if (window.StartUtcSeconds >= window.EndUtcSeconds) return 0;

        var sql =
            $"""
             {ProjectRoots}
             SELECT count(*) FROM sessions s LEFT JOIN roots ON roots.id = s.project_id
             WHERE s.started_at < $end AND coalesce(s.ended_at, s.started_at) >= $start
             """;
        var parameters = new List<(string Name, object Value)>
        {
            ("$start", window.StartUtcSeconds),
            ("$end", window.EndUtcSeconds),
        };
        if (filters.Providers.Count > 0)
        {
            sql += " AND s.provider_id IN (SELECT value FROM json_each($providers))";
            parameters.Add(("$providers", Json(filters.Providers.Select(database.ProviderId).ToArray())));
        }
        if (filters.Projects.Count > 0)
        {
            sql += " AND coalesce(roots.root, s.project_id, 0) IN (SELECT value FROM json_each($projects))";
            parameters.Add(("$projects", Json(filters.Projects.ToArray())));
        }
        if (filters.Sessions.Count > 0)
        {
            sql += " AND s.id IN (SELECT value FROM json_each($sessions))";
            parameters.Add(("$sessions", Json(filters.Sessions.ToArray())));
        }
        if (filters.Models.Count > 0)
        {
            sql +=
                """
                 AND s.id IN (SELECT e.session_id FROM usage_events e WHERE e.timestamp >= $start AND e.timestamp < $end
                     AND coalesce(e.model_id, 0) IN (SELECT value FROM json_each($models)))
                """;
            parameters.Add(("$models", Json(filters.Models.ToArray())));
        }

        return database.Read(connection =>
        {
            using var command = connection.CreateCommand();
            command.CommandText = sql;
            Bind(command, parameters);
            return (long)command.ExecuteScalar()!;
        });
    }

    /// <summary>Sessions active at some point in each window, unfiltered, in one read.</summary>
    public IReadOnlyList<long> SessionCounts(IReadOnlyList<TimeWindow> windows)
    {
        if (windows.Count == 0) return Array.Empty<long>();
        return database.Read(connection =>
        {
            using var command = connection.CreateCommand();
            command.CommandText =
                """
                WITH w(i, lo, hi) AS (
                  SELECT key, json_extract(value, '$[0]'), json_extract(value, '$[1]') FROM json_each($windows))
                SELECT w.i, count(s.id) FROM w
                JOIN sessions s ON s.started_at < w.hi AND coalesce(s.ended_at, s.started_at) >= w.lo
                GROUP BY w.i
                """;
            command.Parameters.AddWithValue("$windows", Json(Bounds(windows)));

            var counts = new long[windows.Count];
            using var reader = command.ExecuteReader();
            while (reader.Read())
                counts[(int)reader.GetInt64(0)] = reader.GetInt64(1);
            return counts;
        });
    }

    /// <summary>
    /// Each window's processed tokens by project, merged projects counted
    /// under the one they joined, from the rollups so compacted history
    /// counts. Windows are whole quarter hours, as local days are.
    /// </summary>
    public IReadOnlyList<IReadOnlyDictionary<long, long>> ProjectTokens(IReadOnlyList<TimeWindow> windows)
    {
        if (windows.Count == 0) return Array.Empty<IReadOnlyDictionary<long, long>>();
        return database.Read(connection =>
        {
            using var command = connection.CreateCommand();
            command.CommandText =
                $"""
                 {ProjectRoots},
                 w(i, lo, hi) AS (
                   SELECT key, json_extract(value, '$[0]'), json_extract(value, '$[1]') FROM json_each($windows))
                 SELECT w.i, coalesce(roots.root, r.project_id),
                        sum(r.input_tokens + r.cached_input_tokens + r.output_tokens)
                 FROM w JOIN usage_rollups r ON r.bucket >= w.lo AND r.bucket < w.hi
                 LEFT JOIN roots ON roots.id = r.project_id
                 WHERE r.project_id != 0
                 GROUP BY w.i, coalesce(roots.root, r.project_id)
                 """;
            command.Parameters.AddWithValue("$windows", Json(BucketBounds(windows)));

            var result = new Dictionary<long, long>[windows.Count];
            for (var index = 0; index < windows.Count; index++)
                result[index] = new Dictionary<long, long>();
            using var reader = command.ExecuteReader();
            while (reader.Read())
                result[(int)reader.GetInt64(0)][reader.GetInt64(1)] = reader.GetInt64(2);
            return result;
        });
    }

    /// <summary>The different models, not tools, used in each window.</summary>
    public IReadOnlyList<long> ModelCounts(IReadOnlyList<TimeWindow> windows)
    {
        if (windows.Count == 0) return Array.Empty<long>();
        return database.Read(connection =>
        {
            using var command = connection.CreateCommand();
            command.CommandText =
                """
                WITH w(i, lo, hi) AS (
                  SELECT key, json_extract(value, '$[0]'), json_extract(value, '$[1]') FROM json_each($windows))
                SELECT w.i, count(DISTINCT r.model_id)
                FROM w JOIN usage_rollups r ON r.bucket >= w.lo AND r.bucket < w.hi
                JOIN models m ON m.id = r.model_id
                WHERE m.kind = 'model'
                GROUP BY w.i
                """;
            command.Parameters.AddWithValue("$windows", Json(BucketBounds(windows)));

            var counts = new long[windows.Count];
            using var reader = command.ExecuteReader();
            while (reader.Read())
                counts[(int)reader.GetInt64(0)] = reader.GetInt64(1);
            return counts;
        });
    }

    /// <summary>
    /// When each model and each project was first used, from the rollups so
    /// compacted history counts.
    /// </summary>
    public (IReadOnlyList<long> Models, IReadOnlyList<long> Projects) FirstUses()
    {
        return database.Read(connection =>
        {
            var models = new List<long>();
            using (var command = connection.CreateCommand())
            {
                command.CommandText =
                    """
                    SELECT MIN(r.bucket) * 900 FROM usage_rollups r JOIN models m ON m.id = r.model_id
                    WHERE m.kind = 'model' GROUP BY r.model_id
                    """;
                using var reader = command.ExecuteReader();
                while (reader.Read())
                    models.Add(reader.GetInt64(0));
            }

            var projects = new List<long>();
            using (var command = connection.CreateCommand())
            {
                command.CommandText =
                    $"""
                     {ProjectRoots}
                     SELECT MIN(r.bucket) * 900 FROM usage_rollups r LEFT JOIN roots ON roots.id = r.project_id
                     WHERE r.project_id != 0 GROUP BY coalesce(roots.root, r.project_id)
                     """;
                using var reader = command.ExecuteReader();
                while (reader.Read())
                    projects.Add(reader.GetInt64(0));
            }
            return (models, (IReadOnlyList<long>)projects);
        });
    }

    /// <summary>
    /// The quarter hours with any usage in each window, read from the
    /// rollups so compacted history counts. Windows are whole quarter hours,
    /// as local days are, and in order.
    /// </summary>
    public IReadOnlyList<long> ActiveQuarterHours(IReadOnlyList<TimeWindow> windows)
    {
        if (windows.Count == 0) return Array.Empty<long>();
        var first = windows[0];
        var last = windows[^1];
        var seconds = BurnlineDatabase.BucketSeconds;

        var buckets = database.Read(connection =>
        {
            using var command = connection.CreateCommand();
            command.CommandText =
                "SELECT DISTINCT bucket FROM usage_rollups WHERE bucket >= $low AND bucket < $high ORDER BY bucket";
            command.Parameters.AddWithValue("$low", first.StartUtcSeconds / seconds);
            command.Parameters.AddWithValue(
                "$high", (last.EndUtcSeconds + seconds - 1) / seconds);
            var list = new List<long>();
            using var reader = command.ExecuteReader();
            while (reader.Read())
                list.Add(reader.GetInt64(0));
            return list;
        });

        var counts = new long[windows.Count];
        var index = 0;
        foreach (var bucket in buckets)
        {
            var at = bucket * seconds;
            while (index < windows.Count && at >= windows[index].EndUtcSeconds)
                index++;
            if (index >= windows.Count) break;
            if (at >= windows[index].StartUtcSeconds)
                counts[index]++;
        }
        return counts;
    }

    /// <summary>The oldest instant with usage, compacted history included.</summary>
    public long? Earliest()
    {
        return database.Read(connection =>
        {
            using var command = connection.CreateCommand();
            command.CommandText = "SELECT min(bucket) FROM usage_rollups";
            var value = command.ExecuteScalar();
            return value is long bucket ? (long?)(bucket * BurnlineDatabase.BucketSeconds) : null;
        });
    }

    /// <summary>Windows as second ranges, start inclusive and end exclusive.</summary>
    private static long[][] Bounds(IReadOnlyList<TimeWindow> windows) =>
        windows.Select(window => new[] { window.StartUtcSeconds, window.EndUtcSeconds }).ToArray();

    /// <summary>Windows as rollup bucket ranges, start inclusive and end exclusive.</summary>
    private static long[][] BucketBounds(IReadOnlyList<TimeWindow> windows)
    {
        var seconds = BurnlineDatabase.BucketSeconds;
        return windows
            .Select(window => new[]
            {
                window.StartUtcSeconds / seconds,
                (window.EndUtcSeconds + seconds - 1) / seconds,
            })
            .ToArray();
    }

    /// <summary>
    /// Every project mapped to the one it is merged into, through any chain
    /// of merges. Merging never makes a loop, so the recursion ends.
    /// </summary>
    internal const string ProjectRoots =
        """
        WITH RECURSIVE roots(id, root) AS (
          SELECT id, id FROM projects WHERE merged_into_id IS NULL
          UNION ALL
          SELECT p.id, roots.root FROM projects p JOIN roots ON p.merged_into_id = roots.id)
        """;

    /// <summary>
    /// The rollups of each edge, as <c>r</c>: whole UTC days from
    /// <c>daily_rollups</c>, and the partial days at either end, or an edge
    /// shorter than a day, from <c>usage_rollups</c>. A tenth of the rows
    /// for a long range, and exact to the quarter hour. <c>last</c> is the
    /// latest bucket each row covers. 96 is the quarter hours in a day.
    /// </summary>
    private const string DailySplit =
        """
        parts(i, lo, head, first, past, tail, hi) AS MATERIALIZED (
          SELECT i, lo, CASE WHEN (lo + 95) / 96 < hi / 96 THEN (lo + 95) / 96 * 96 ELSE hi END,
                 (lo + 95) / 96, hi / 96,
                 CASE WHEN (lo + 95) / 96 < hi / 96 THEN hi / 96 * 96 ELSE hi END, hi
          FROM edges),
        r AS (
          SELECT p.i, x.bucket AS last, x.provider_id, x.model_id, x.project_id, x.events, x.input_tokens,
                 x.cached_input_tokens, x.cache_write_tokens, x.cache_write_1h_tokens, x.output_tokens,
                 x.reasoning_tokens, x.cost_nanos, x.unpriced_events, x.cache_savings_nanos,
                 x.cache_savings_tokens
            FROM parts p JOIN usage_rollups x ON x.bucket >= p.lo AND x.bucket < p.head
          UNION ALL
          SELECT p.i, x.last_bucket, x.provider_id, x.model_id, x.project_id, x.events, x.input_tokens,
                 x.cached_input_tokens, x.cache_write_tokens, x.cache_write_1h_tokens, x.output_tokens,
                 x.reasoning_tokens, x.cost_nanos, x.unpriced_events, x.cache_savings_nanos,
                 x.cache_savings_tokens
            FROM parts p JOIN daily_rollups x ON x.day >= p.first AND x.day < p.past
          UNION ALL
          SELECT p.i, x.bucket, x.provider_id, x.model_id, x.project_id, x.events, x.input_tokens,
                 x.cached_input_tokens, x.cache_write_tokens, x.cache_write_1h_tokens, x.output_tokens,
                 x.reasoning_tokens, x.cost_nanos, x.unpriced_events, x.cache_savings_nanos,
                 x.cache_savings_tokens
            FROM parts p JOIN usage_rollups x ON x.bucket >= p.tail AND x.bucket < p.hi)
        """;

    /// <summary>One query's text with its named parameters, ready to bind.</summary>
    private (string Sql, List<(string Name, object Value)> Parameters) Query(
        AggregationSource source, Grouping grouping, bool bySession, UsageFilters filters, long[][] edges)
    {
        var rollups = source == AggregationSource.Rollups;
        var table = rollups ? "r" : "e";
        var model = rollups ? "r.model_id" : "coalesce(e.model_id, 0)";
        var project = rollups ? "coalesce(roots.root, r.project_id)" : "coalesce(roots.root, e.project_id, 0)";
        var group = bySession ? "e.session_id" : grouping switch
        {
            Grouping.Total => "0",
            Grouping.Provider => $"{table}.provider_id",
            Grouping.Model => model,
            Grouping.Project => project,
            _ => throw new ArgumentOutOfRangeException(nameof(grouping)),
        };
        var sums = rollups
            ? """
              sum(r.events) AS events, sum(r.input_tokens) AS input, sum(r.cached_input_tokens) AS cached,
              sum(r.cache_write_tokens) AS write, sum(r.cache_write_1h_tokens) AS write1h,
              sum(r.output_tokens) AS output, sum(r.reasoning_tokens) AS reasoning, sum(r.cost_nanos) AS cost,
              sum(r.unpriced_events) AS unpriced, sum(r.cache_savings_nanos) AS saved,
              sum(r.cache_savings_tokens) AS covered, (max(r.last) + 1) * 900 - 1 AS last_used
              """
            : """
              count(*) AS events, sum(e.input_tokens) AS input, sum(e.cached_input_tokens) AS cached,
              sum(e.cache_write_tokens) AS write, sum(e.cache_write_1h_tokens) AS write1h,
              sum(e.output_tokens) AS output, sum(e.reasoning_tokens) AS reasoning,
              coalesce(sum(e.cost_nanos), 0) AS cost, sum(e.cost_nanos IS NULL) AS unpriced,
              coalesce(sum(e.cache_savings_nanos), 0) AS saved,
              sum(CASE WHEN e.cache_savings_nanos IS NULL THEN 0 ELSE e.cached_input_tokens + e.cache_write_tokens END)
                AS covered, max(e.timestamp) AS last_used
              """;
        var from = rollups
            ? $",\n{DailySplit}\nSELECT r.i AS edge, {group} AS grp, {sums} FROM r"
            : $"""
              SELECT edges.i AS edge, {group} AS grp, {sums} FROM edges
              JOIN usage_events e ON e.timestamp >= edges.lo AND e.timestamp < edges.hi
              """;

        // Merges matter only to a project grouping or filter; joining them
        // otherwise costs a lookup per row.
        var merges = !bySession && grouping == BurnlineCore.Models.Grouping.Project || filters.Projects.Count > 0;
        var sql =
            $$"""
            {{(merges ? ProjectRoots + "," : "WITH")}}
            edges(i, lo, hi) AS MATERIALIZED (
              SELECT json_extract(value, '$[0]'), json_extract(value, '$[1]'), json_extract(value, '$[2]')
              FROM json_each($edges)){{from}}
            {{(merges ? $"LEFT JOIN roots ON roots.id = {table}.project_id" : "")}}
            WHERE 1
            """;
        var parameters = new List<(string Name, object Value)> { ("$edges", Json(edges)) };
        if (filters.Providers.Count > 0)
        {
            sql += $" AND {table}.provider_id IN (SELECT value FROM json_each($providers))";
            parameters.Add(("$providers", Json(filters.Providers.Select(database.ProviderId).ToArray())));
        }
        if (filters.Models.Count > 0)
        {
            sql += $" AND {model} IN (SELECT value FROM json_each($models))";
            parameters.Add(("$models", Json(filters.Models.ToArray())));
        }
        if (filters.Projects.Count > 0)
        {
            sql += $" AND {project} IN (SELECT value FROM json_each($projects))";
            parameters.Add(("$projects", Json(filters.Projects.ToArray())));
        }
        if (filters.Sessions.Count > 0)
        {
            if (rollups)
                throw new InvalidOperationException("rollups do not know their session");
            sql += " AND e.session_id IN (SELECT value FROM json_each($sessions))";
            parameters.Add(("$sessions", Json(filters.Sessions.ToArray())));
        }
        sql += " GROUP BY edge, grp";
        return (sql, parameters);
    }

    /// <summary>The first rollup bucket starting at or after the instant.</summary>
    internal static long BucketAtOrAfter(long utcSeconds) =>
        utcSeconds / BurnlineDatabase.BucketSeconds + (utcSeconds % BurnlineDatabase.BucketSeconds > 0 ? 1 : 0);

    internal static string Json(object value) => JsonSerializer.Serialize(value);

    private static void Bind(SqliteCommand command, List<(string Name, object Value)> parameters)
    {
        foreach (var (name, value) in parameters)
            command.Parameters.AddWithValue(name, value);
    }

    private GroupKey Key(Grouping grouping, long value) => grouping switch
    {
        Grouping.Total => GroupKey.Total,
        Grouping.Provider => database.ProvidersById.TryGetValue(value, out var key)
            ? new GroupKey.OfProvider(key)
            : GroupKey.Total,
        Grouping.Model => new GroupKey.OfModel(value == 0 ? null : value),
        Grouping.Project => new GroupKey.OfProject(value == 0 ? null : value),
        _ => throw new ArgumentOutOfRangeException(nameof(grouping)),
    };

    /// <summary>
    /// A row's totals, read from the twelve columns every query's sums
    /// produce in the same order: events, input, cached, write, write1h,
    /// output, reasoning, cost, unpriced, saved, covered, last_used.
    /// </summary>
    private static UsageTotals TotalsFrom(SqliteDataReader reader, int column)
    {
        long Field(int index) => reader.IsDBNull(column + index) ? 0 : reader.GetInt64(column + index);
        var tokens = new TokenCounts(
            input: Field(1),
            cachedInput: Field(2),
            cacheWrite: Field(3),
            cacheWriteOneHour: Field(4),
            output: Field(5),
            reasoning: Field(6));
        long cacheTokens;
        try
        {
            cacheTokens = checked(tokens.CachedInput + tokens.CacheWrite);
        }
        catch (OverflowException)
        {
            throw new TokenCountException("the cache token total overflows");
        }
        return new UsageTotals(
            Field(0),
            tokens,
            new Nanodollars(Field(7)),
            Field(8),
            new CacheSavings(new Nanodollars(Field(9)), Field(10), cacheTokens));
    }

    /// <summary>A row's name, the provider it belongs to where it has one, and whether a model row is a model at all.</summary>
    private sealed record NameEntry(string Name, long? Provider, bool IsModel);

    private static Dictionary<long, NameEntry> NamesFor(BreakdownKey by, SqliteConnection connection)
    {
        // A project reads as its alias, else the derived name made
        // readable. A model's name is its own. A session is named for the
        // project its session's project merged into, else its own source id.
        var sql = by switch
        {
            BreakdownKey.Provider => null,
            BreakdownKey.Model =>
                "SELECT id, display_name, NULL, NULL, provider_id, kind = 'model' FROM models",
            BreakdownKey.Project =>
                "SELECT id, user_alias, display_name, last_known_path, NULL, 1 FROM projects",
            BreakdownKey.Session =>
                $"""
                 {ProjectRoots}
                 SELECT s.id, p.user_alias, p.display_name, p.last_known_path, s.provider_id, 1, s.source_session_id
                 FROM sessions s LEFT JOIN roots ON roots.id = s.project_id
                 LEFT JOIN projects p ON p.id = roots.root
                 """,
            _ => throw new ArgumentOutOfRangeException(nameof(by)),
        };
        if (sql is null) return new Dictionary<long, NameEntry>();

        var names = new Dictionary<long, NameEntry>();
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            var id = reader.GetInt64(0);
            var alias = reader.IsDBNull(1) ? null : reader.GetString(1);
            var stored = reader.IsDBNull(2) ? null : reader.GetString(2);
            var path = reader.IsDBNull(3) ? null : reader.GetString(3);
            var provider = reader.IsDBNull(4) ? (long?)null : reader.GetInt64(4);
            var isModel = by == BreakdownKey.Model
                ? !reader.IsDBNull(5) && reader.GetBoolean(5)
                : true;
            var name = by == BreakdownKey.Model
                ? alias
                : alias ?? (stored is null ? null : ProjectName.Readable(stored, path));
            if (name is null && by == BreakdownKey.Session && !reader.IsDBNull(6))
                name = reader.GetString(6);
            names[id] = new NameEntry(name ?? "", provider, isModel);
        }
        return names;
    }

    private static string NameOf(GroupKey key, Dictionary<long, NameEntry> names) => key switch
    {
        GroupKey.OfProvider(var provider) => ProviderKeys.DisplayName(provider),
        GroupKey.OfModel(var id) => id is null || !names.TryGetValue(id.Value, out var entry)
            ? "No model"
            : entry.Name,
        GroupKey.OfProject(var id) => id is null || !names.TryGetValue(id.Value, out var entry)
            ? "No project"
            : entry.Name,
        GroupKey.OfSession(var id) => names.TryGetValue(id, out var session) ? session.Name : $"Session {id}",
        _ => "Total",
    };

    /// <summary>
    /// Values such as <c>&lt;synthetic&gt;</c> stand in the model field
    /// without being models; they stay visible but out of model-share
    /// arithmetic.
    /// </summary>
    private static bool IsModel(GroupKey key, Dictionary<long, NameEntry> names) =>
        key is GroupKey.OfModel(long id) && names.TryGetValue(id, out var entry) ? entry.IsModel : true;

    private string? ProviderOf(GroupKey key, Dictionary<long, NameEntry> names) => key switch
    {
        GroupKey.OfProvider(var provider) => provider,
        GroupKey.OfModel(var id) => id is not null && names.TryGetValue(id.Value, out var entry) && entry.Provider is long modelProvider
            ? database.ProvidersById.GetValueOrDefault(modelProvider)
            : null,
        GroupKey.OfSession(var id) => names.TryGetValue(id, out var entry) && entry.Provider is long sessionProvider
            ? database.ProvidersById.GetValueOrDefault(sessionProvider)
            : null,
        _ => null,
    };
}
