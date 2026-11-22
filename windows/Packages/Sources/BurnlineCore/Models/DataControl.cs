//
//  DataControl.cs
//  Burnline (Windows port)
//
//  Copyright (C) 2026 Challapalli Harshavardhan Reddy
//  Licensed under the GNU Affero General Public License v3. See LICENSE and NOTICE.
//

using BurnlineCore.Time;

namespace BurnlineCore.Models;

// The vocabulary of the user's control over Burnline's copy of their
// history, shared by the store that carries it out and the interface that
// asks for it.

/// <summary>
/// What the user asked to delete from Burnline's own copy of their history.
/// Provider files are never touched: Burnline deletes only what it stored.
/// </summary>
public abstract record DeletionScope
{
    public sealed record ProviderScope(string ProviderKey) : DeletionScope;

    /// <summary>The project and every project merged into it.</summary>
    public sealed record ProjectScope(long ProjectId) : DeletionScope;

    /// <summary>
    /// Usage inside the window. Compacted history is kept in 15-minute
    /// totals, so there only whole quarter hours inside the window go.
    /// </summary>
    public sealed record RangeScope(TimeWindow Window) : DeletionScope;

    public sealed record EverythingScope : DeletionScope;

    public static DeletionScope Everything => new EverythingScope();
}

public sealed record DeletionReport(long Events, long Sessions);

/// <summary>What a database check found. Empty problems is a healthy store.</summary>
public sealed record DatabaseCheck(IReadOnlyList<string> Problems)
{
    public bool IsHealthy => Problems.Count == 0;
}

/// <summary>What a backup holds, read before anything is replaced with it.</summary>
public sealed record BackupInspection(
    int SchemaVersion, long Events, long? EarliestSeconds, long? LatestSeconds);

/// <summary>
/// What an export holds. Usage metadata only: Burnline stores no prompt,
/// reply or code, so none can be exported.
/// </summary>
public enum ExportDataset
{
    /// <summary>Every event still kept in full, inside the detail window.</summary>
    Events,
    /// <summary>The 15-minute totals per provider, model and project, for all
    /// of history, compacted time included.</summary>
    Totals,
}

/// <summary>One exported value: text, a whole number, or nothing.</summary>
public abstract record ExportValue
{
    public sealed record Text(string Value) : ExportValue;
    public sealed record Integer(long Value) : ExportValue;
    public sealed record Null : ExportValue;
}
