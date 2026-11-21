//
//  IncomingUsage.cs
//  Burnline (Windows port)
//
//  Copyright (C) 2026 Challapalli Harshavardhan Reddy
//  Licensed under the GNU Affero General Public License v3. See LICENSE and NOTICE.
//

using BurnlineCore.Models;

namespace BurnlineStore.Ingestion;

/// <summary>A project as an adapter sees it, before it has a database row.</summary>
public sealed record ProjectCandidate
{
    public ProjectIdentity Identity { get; }
    public string DisplayName { get; }
    public string? Path { get; }
    /// <summary>False when the working directory is gone, as for an old
    /// transcript of a repository that has since moved. Its identity is then
    /// only a guess from the path, and a session that already has a project
    /// keeps it.</summary>
    public bool DirectoryExists { get; }

    public ProjectCandidate(ProjectIdentity identity, string displayName, string? path, bool directoryExists = true)
    {
        Identity = identity;
        DisplayName = displayName;
        Path = path;
        DirectoryExists = directoryExists;
    }
}

/// <summary>
/// One usage record as parsed, with identities still raw. Everything a
/// provider adapter knows, and nothing provider-specific.
/// </summary>
public sealed record IncomingUsage
{
    public string SourceEventID { get; }
    /// <summary>The provider's session id, or one synthesised from the file.</summary>
    public string SessionSourceID { get; }
    /// <summary>Null when the record had no working directory.</summary>
    public ProjectCandidate? Project { get; }
    /// <summary>Null or empty when the record had no model.</summary>
    public string? RawModel { get; }
    public long TimestampUtcSeconds { get; }
    public TokenCounts Tokens { get; }
    /// <summary>The provider's billing tier, as written; null when the record is silent.</summary>
    public string? ServiceTier { get; }
    public string SourceType { get; }
    public string File { get; }
    public string? SchemaVersion { get; }
    public long Offset { get; }

    public IncomingUsage(string sourceEventID, string sessionSourceID, ProjectCandidate? project, string? rawModel,
                         long timestampUtcSeconds, TokenCounts tokens, string? serviceTier, string sourceType,
                         string file, string? schemaVersion, long offset)
    {
        SourceEventID = sourceEventID;
        SessionSourceID = sessionSourceID;
        Project = project;
        RawModel = rawModel;
        TimestampUtcSeconds = timestampUtcSeconds;
        Tokens = tokens;
        ServiceTier = serviceTier;
        SourceType = sourceType;
        File = file;
        SchemaVersion = schemaVersion;
        Offset = offset;
    }
}

/// <summary>Why a line was skipped or patched. A reason only: the line itself
/// may hold prompt text or source code, which Burnline never stores.</summary>
public sealed record ParseIssue(string File, int Line, string Reason);
