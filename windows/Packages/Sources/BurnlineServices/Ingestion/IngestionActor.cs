//
//  IngestionActor.cs
//  Burnline (Windows port)
//
//  Copyright (C) 2026 Challapalli Harshavardhan Reddy
//  Licensed under the GNU Affero General Public License v3. See LICENSE and NOTICE.
//

using BurnlineCore.Models;
using BurnlineCore.Providers;
using BurnlineCore.Usage;
using BurnlineProviders.Adapter;
using BurnlineStore;
using BurnlineStore.Database;
using BurnlineStore.Ingestion;
using BurnlineStore.Repositories;

namespace BurnlineServices.Ingestion;

/// <summary>The single writer of usage data, as the reconciler drives
/// it. The real actor is <see cref="IngestionActor"/>; tests drive the
/// reconciler with a fake.</summary>
public interface IIngestion
{
    /// <summary>Forgets where every file was read to, between syncs, so the
    /// next pass reads each from the start.</summary>
    void ForgetSources();

    /// <summary>Brings the adapter's files up to date.</summary>
    ImportResult Sync(IUsageProviderAdapter adapter);
}

/// <summary>
/// The single writer of usage data. Every import goes through here, so writes
/// never interleave and a write failure has one place to be handled.
///
/// Each file is read from where the last pass stopped. The first pass over a
/// history reads everything; later ones stat each file and read only what was
/// appended, so a sync after one new line costs one short read.
/// </summary>
public sealed class IngestionActor : IIngestion
{
    /// <summary>Records written per transaction. Large enough to amortise the
    /// commit, small enough that one failure does not discard much work.</summary>
    public const int BatchSize = 1_000;

    private readonly BurnlineDatabase database;
    private readonly TimeProvider clock;
    /// <summary>One sync at a time, exactly the actor this mirrors.</summary>
    private readonly object gate = new();

    public IngestionActor(BurnlineDatabase database, TimeProvider clock)
    {
        this.database = database;
        this.clock = clock;
    }

    public void ForgetSources()
    {
        lock (gate)
            database.SourceStates.RemoveAll();
    }

    /// <summary>
    /// Brings <paramref name="adapter"/>'s files up to date. A file that
    /// cannot be read is counted and skipped; it does not stop the rest. Store
    /// failures, such as a full disk, stop the sync and are thrown, because
    /// continuing would only fail again.
    /// </summary>
    public ImportResult Sync(IUsageProviderAdapter adapter)
    {
        lock (gate)
            return SyncLocked(adapter);
    }

    private ImportResult SyncLocked(IUsageProviderAdapter adapter)
    {
        var result = new ImportResult(adapter.Provider, adapter.Detect());
        if (result.Detection.Kind != ProviderDetectionKind.Installed)
            return result;

        List<string> files;
        try
        {
            files = [.. adapter.SourceFiles()];
        }
        catch
        {
            result.UnreadableFiles++;
            return result;
        }

        adapter.PrepareForSync();
        var states = database.SourceStates.States(adapter.Provider);
        // Which files need reading, and from where, is decided before any is read.
        var reads = new List<FileRead>();
        foreach (var file in files)
        {
            states.Remove(file, out var saved);
            if (!FileFacts.TryOpen(file, out var facts))
            {
                result.UnreadableFiles++;
                continue;
            }
            var start = ResumePoint.From(saved, facts, file);
            if (start is null)
            {
                result.FilesUnchanged++;
                continue;
            }
            reads.Add(new FileRead(file, facts, saved, start));
        }

        // Parsing touches no database, so a group of files is parsed in
        // parallel; writing stays one file at a time, in the listed order.
        var parallel = Environment.ProcessorCount * 2;
        for (var start = 0; start < reads.Count; start += parallel)
        {
            var group = reads.GetRange(start, Math.Min(parallel, reads.Count - start));
            var outputs = new ParseOutput?[group.Count];
            Parallel.For(0, group.Count, index =>
            {
                try
                {
                    outputs[index] = adapter.Parse(group[index].File, group[index].Start.Offset,
                                                   group[index].Start.State);
                }
                catch
                {
                    outputs[index] = null;
                }
            });
            for (var index = 0; index < group.Count; index++)
            {
                var output = outputs[index];
                if (output is null)
                {
                    result.UnreadableFiles++;
                    continue;
                }
                var read = group[index];
                result.FilesRead++;
                result.LinesRead += output.LinesRead;
                result.RecordsParsed += output.Records.Count;
                result.Issues += output.IssueCount;

                // The size is the one seen before reading. If the file grew
                // while it was read, the next pass sees a new size and resumes
                // from the end offset, so nothing appended meanwhile is missed.
                var state = new SourceState(
                    providerKey: adapter.Provider, identifier: read.File,
                    inode: read.Facts.Inode, fileSize: read.Facts.Size,
                    lastModifiedAtSeconds: read.Facts.ModifiedAtSeconds,
                    lastOffset: output.EndOffset,
                    lastEventIdentifier: output.Records.Count > 0 ? output.Records[^1].SourceEventID
                                                                 : read.Saved?.LastEventIdentifier,
                    lastScanAtSeconds: clock.GetUtcNow().ToUnixTimeSeconds(),
                    resumeState: output.EndState,
                    lastModifiedNanoseconds: read.Facts.ModifiedNanoseconds);
                result.EventsWritten += Write(output, adapter.Provider, state);
            }
        }

        // What is left belongs to files the provider no longer lists.
        if (states.Count > 0)
            database.SourceStates.Remove(adapter.Provider, states.Keys);
        return result;
    }

    /// <summary>Writes a file's records in batches. Issues travel with the
    /// first batch and the new offset with the last, so the offset only moves
    /// once every event before it is stored. A crash between batches leaves
    /// the old offset, and the next pass re-reads lines whose events are
    /// already stored, which the uniqueness constraint absorbs.</summary>
    private int Write(ParseOutput output, string providerKey, SourceState state)
    {
        // Judged for the whole file, so one reply is never split across batches.
        var admissible = database.Ingestion.Admissible(output.Records, providerKey);
        var batches = admissible.Count == 0 ? 1 : (admissible.Count + BatchSize - 1) / BatchSize;
        var written = 0;
        // A file with nothing new still commits once, to advance its offset.
        for (var index = 0; index < batches; index++)
        {
            var from = index * BatchSize;
            var to = Math.Min(from + BatchSize, admissible.Count);
            var batch = new List<IncomingUsage>(Math.Max(to - from, 0));
            for (var record = from; record < to; record++)
                batch.Add(admissible[record]);
            written += database.Ingestion
                .Ingest(batch, index == 0 ? output.Issues : [], providerKey,
                        index == batches - 1 ? state : null)
                .EventsWritten;
        }
        return written;
    }
}

/// <summary>A file that needs reading, from where, and what was known of it.</summary>
public sealed record FileRead(string File, FileFacts Facts, SourceState? Saved, ResumePoint Start);
