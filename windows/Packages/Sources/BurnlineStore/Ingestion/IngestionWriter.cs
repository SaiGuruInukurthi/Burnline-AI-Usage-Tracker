//
//  IngestionWriter.cs
//  Burnline (Windows port)
//
//  Copyright (C) 2026 Challapalli Harshavardhan Reddy
//  Licensed under the GNU Affero General Public License v3. See LICENSE and NOTICE.
//

using BurnlineCore.Pricing;
using BurnlineStore.Database;
using BurnlineStore.Repositories;
using BurnlineStore.Usage;
using Microsoft.Data.Sqlite;

namespace BurnlineStore.Ingestion;

/// <summary>What one batch changed.</summary>
public sealed record IngestionOutcome(int EventsWritten, int IssuesRecorded);

/// <summary>
/// Writes one batch in a single transaction: model and project identities,
/// sessions, events, parser errors, and how far the file has been read
/// commit together or not at all. A crash can then never leave an offset past
/// events that were not written, nor events whose offset was lost; at worst
/// the next pass re-reads lines whose events are already stored, and the
/// uniqueness constraint absorbs them.
/// </summary>
public sealed class IngestionWriter(BurnlineDatabase database)
{
    /// <summary>The records that may be stored, judged as a whole, all of one
    /// file's at once so a reply is judged whole: a record in a quarter hour
    /// holding compacted history takes with it every record sharing its id.
    /// A provider writes one reply over several lines, each with its own
    /// time, so a reply crossing into the next quarter hour would otherwise
    /// count again from the line on the open side when its file is read
    /// again.</summary>
    public IReadOnlyList<IncomingUsage> Admissible(IReadOnlyList<IncomingUsage> records, string providerKey)
    {
        var providerId = database.ProviderId(providerKey);
        return database.Write((connection, transaction) => Admissible(records, providerId, connection, transaction));
    }

    /// <summary>Writes the batch. Events already stored are recognised and
    /// not doubled; a repeat of one event replaces it only when more
    /// complete. The state, when given, is saved in the same transaction as
    /// the events it produced.</summary>
    public IngestionOutcome Ingest(IReadOnlyList<IncomingUsage> records, IReadOnlyList<ParseIssue> issues,
                                   string providerKey, SourceState? sourceState = null)
    {
        var now = database.NowEpochSeconds;
        var providerId = database.ProviderId(providerKey);
        return database.Write((connection, transaction) =>
        {
            var admissible = Admissible(records, providerId, connection, transaction);

            // A batch is nearly always one file: one session, one project, a
            // handful of models. Each is looked up once per batch, and each
            // model's pricing history read once, rather than once per event.
            var pricing = new Dictionary<long, IReadOnlyList<PricingVersion>>();
            var models = new ModelResolver(providerId, now);
            var identities = Identities(admissible, providerId, connection, transaction);

            var events = new List<EventInsert>(admissible.Count);
            foreach (var record in admissible)
            {
                var model = models.Resolve(record.RawModel, record.TimestampUtcSeconds, connection, transaction);
                var (sessionId, projectId) = identities[new SessionKey(record.SessionSourceID, record.Project)];
                var cost = CostOf(record, model, providerKey, pricing, connection, transaction);
                events.Add(new EventInsert(
                    providerId, model.ModelId, sessionId, projectId,
                    record.TimestampUtcSeconds, record.Tokens, record.ServiceTier, cost,
                    record.SourceType, record.File, record.SourceEventID, record.SchemaVersion, record.Offset));
            }
            var written = UsageRepository.Insert(database, connection, transaction, events, now);

            foreach (var issue in issues)
            {
                using var error = new SqliteCommand(
                    """
                    INSERT INTO parser_errors (provider_id, source_file, line_number, reason, occurred_at)
                    VALUES ($provider, $file, $line, $reason, $at)
                    """,
                    connection, transaction);
                error.Parameters.AddWithValue("$provider", providerId);
                error.Parameters.AddWithValue("$file", (object?)issue.File ?? DBNull.Value);
                error.Parameters.AddWithValue("$line", issue.Line);
                error.Parameters.AddWithValue("$reason", issue.Reason);
                error.Parameters.AddWithValue("$at", now);
                error.ExecuteNonQuery();
            }

            if (sourceState is not null)
                SourceStateRepository.Save(connection, transaction, providerId, sourceState);
            return new IngestionOutcome(written, issues.Count);
        });
    }

    private static IReadOnlyList<IncomingUsage> Admissible(IReadOnlyList<IncomingUsage> records, long providerId,
                                                           SqliteConnection connection, SqliteTransaction transaction)
    {
        var late = new LateHistory(connection, transaction);
        var refused = new HashSet<string>();
        foreach (var record in records)
        {
            if (!late.Accepts(record.TimestampUtcSeconds, providerId))
                refused.Add(record.SourceEventID);
        }
        if (refused.Count == 0)
            return records;
        return records.Where(record => !refused.Contains(record.SourceEventID)).ToList();
    }

    /// <summary>The record's cost at the rates of its own time. The columns
    /// keep null for an unpriced event and the reason is derived on
    /// read.</summary>
    private static CostAttribution CostOf(IncomingUsage record, ModelResolution model, string providerKey,
                                          Dictionary<long, IReadOnlyList<PricingVersion>> pricing,
                                          SqliteConnection connection, SqliteTransaction transaction)
    {
        if (model.Kind != ModelKind.Model)
            return CostAttribution.Unpriced(UnpricedReason.NonModel);
        if (model.ModelId is null)
            return CostAttribution.Unpriced(UnpricedReason.UnknownModel);
        var modelId = model.ModelId.Value;
        if (!pricing.TryGetValue(modelId, out var versions))
        {
            versions = PricingRepository.Versions(connection, transaction, modelId);
            pricing.Add(modelId, versions);
        }
        return Pricer.Price(record.Tokens, ServiceTierExtensions.FromRecorded(record.ServiceTier, providerKey),
                            record.TimestampUtcSeconds, versions);
    }

    /// <summary>A session and the project its records name. Records sharing
    /// one share both rows, so the rows are written once per batch.</summary>
    private readonly record struct SessionKey(string Session, ProjectCandidate? Project);

    /// <summary>The session and project rows for every distinct session in
    /// <paramref name="records"/>, created or extended to cover the records'
    /// time span. Writing the earliest and the latest time is what writing
    /// every record's time would leave, since the rows keep only the minimum
    /// and maximum.</summary>
    private static Dictionary<SessionKey, (long SessionId, long? ProjectId)> Identities(
        IReadOnlyList<IncomingUsage> records, long providerId,
        SqliteConnection connection, SqliteTransaction transaction)
    {
        var spans = new Dictionary<SessionKey, (long First, long Last)>();
        var order = new List<SessionKey>();
        foreach (var record in records)
        {
            var key = new SessionKey(record.SessionSourceID, record.Project);
            if (spans.TryGetValue(key, out var span))
                spans[key] = (Math.Min(span.First, record.TimestampUtcSeconds),
                              Math.Max(span.Last, record.TimestampUtcSeconds));
            else
            {
                spans[key] = (record.TimestampUtcSeconds, record.TimestampUtcSeconds);
                order.Add(key);
            }
        }

        var identities = new Dictionary<SessionKey, (long, long?)>();
        foreach (var key in order)
        {
            var span = spans[key];
            long? projectId = null;
            var sessionId = 0L;
            var seenAts = span.First == span.Last
                ? new[] { span.First }
                : new[] { span.First, span.Last };
            foreach (var seenAt in seenAts)
            {
                projectId = ProjectIdFor(key.Project, key.Session, providerId, seenAt, connection, transaction);
                sessionId = SessionRepository.FindOrCreate(connection, transaction, providerId, key.Session,
                                                           projectId, seenAt);
            }
            identities[key] = (sessionId, projectId);
        }
        return identities;
    }

    /// <summary>The record's project. A record whose directory no longer
    /// exists joins its session's existing project instead of creating one
    /// from a stale path, so re-reading history after a repository moved does
    /// not split it.</summary>
    private static long? ProjectIdFor(ProjectCandidate? candidate, string session, long providerId,
                                       long seenAt, SqliteConnection connection, SqliteTransaction transaction)
    {
        if (candidate is null)
            return null;
        if (candidate.DirectoryExists)
            return ProjectRepository.FindOrCreate(connection, transaction, candidate, seenAt);

        using (var existing = new SqliteCommand(
                   "SELECT project_id FROM sessions WHERE provider_id = $provider AND source_session_id = $session",
                   connection, transaction))
        {
            existing.Parameters.AddWithValue("$provider", providerId);
            existing.Parameters.AddWithValue("$session", session);
            var found = existing.ExecuteScalar();
            if (found is not null and not DBNull)
            {
                var projectId = Convert.ToInt64(found);
                using var refresh = new SqliteCommand(
                    "UPDATE projects SET last_seen_at = max(last_seen_at, $seen) WHERE id = $project",
                    connection, transaction);
                refresh.Parameters.AddWithValue("$seen", seenAt);
                refresh.Parameters.AddWithValue("$project", projectId);
                refresh.ExecuteNonQuery();
                return projectId;
            }
        }
        return ProjectRepository.FindOrCreate(connection, transaction, candidate, seenAt);
    }
}
