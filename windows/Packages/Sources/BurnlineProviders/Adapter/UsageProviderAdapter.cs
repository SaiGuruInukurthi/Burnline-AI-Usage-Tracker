//
//  UsageProviderAdapter.cs
//  Burnline (Windows port)
//
//  Copyright (C) 2026 Challapalli Harshavardhan Reddy
//  Licensed under the GNU Affero General Public License v3. See LICENSE and NOTICE.
//

using BurnlineCore.Models;
using BurnlineCore.Providers;
using BurnlineStore.Ingestion;

namespace BurnlineProviders.Adapter;

/// <summary>
/// One provider's local history: where it lives and how to read it.
///
/// Adapters only read and parse. They never write: ingestion owns the
/// database, so one adapter misbehaving cannot corrupt another's data, and a
/// throwing adapter is recorded as that provider's health rather than
/// propagated. Provider-specific structure stops here; what leaves is
/// <see cref="IncomingUsage"/>.
/// </summary>
public interface IUsageProviderAdapter
{
    /// <summary>The provider key, as the schema stores it.</summary>
    string Provider { get; }

    /// <summary>Clears filesystem-derived context before a new scan.</summary>
    void PrepareForSync() { }

    ProviderDetection Detect();

    /// <summary>The directories to watch for changes: every place this
    /// provider's history lives that exists now.</summary>
    IReadOnlyList<string> WatchedDirectories()
    {
        var detection = Detect();
        return detection.Kind == ProviderDetectionKind.Installed ? [detection.DataDirectory!] : [];
    }

    /// <summary>Every history file, in a stable order.</summary>
    IReadOnlyList<string> SourceFiles();

    /// <summary>
    /// Parses <paramref name="file"/> from byte <paramref name="offset"/> to
    /// its last complete line. <paramref name="state"/> is the end state of
    /// the earlier pass that ended at that offset, or null when starting from
    /// the beginning. An adapter that needs state to resume and is given none
    /// starts the file over, which costs time but never counts.
    /// </summary>
    ParseOutput Parse(string file, long offset, string? state);
}

/// <summary>What one pass over a file produced.</summary>
public sealed class ParseOutput
{
    public List<IncomingUsage> Records { get; } = [];
    public List<ParseIssue> Issues { get; } = [];
    /// <summary>Lines that failed or were patched, including those beyond the
    /// issue cap, so the total is honest even when the details are not all kept.</summary>
    public int IssueCount { get; private set; }
    public int LinesRead { get; set; }
    /// <summary>Just past the last complete line, where the next pass resumes.
    /// A final line without its newline may still be being written, so it is
    /// left for the next pass rather than read half-finished.</summary>
    public long EndOffset { get; set; }
    /// <summary>What the adapter needs to resume at the end offset, such as
    /// the model in force there. Stored with the offset and handed back
    /// unchanged.</summary>
    public string? EndState { get; set; }

    /// <summary>Most issues recorded in detail per file. A file of a million
    /// bad lines must not become a million rows.</summary>
    public const int IssueCap = 20;

    public void Record(string reason, string file, int line)
    {
        IssueCount++;
        if (Issues.Count < IssueCap)
            Issues.Add(new ParseIssue(file, line, reason));
    }

    /// <summary>A token count as a fact: an absent or negative value becomes
    /// zero and is recorded.</summary>
    public long Count(long? value, string name, string file, int line)
    {
        if (value is null)
        {
            Record($"{name} absent; counted as zero", file, line);
            return 0;
        }
        if (value < 0)
        {
            Record($"{name} negative; counted as zero", file, line);
            return 0;
        }
        return value.Value;
    }
}
