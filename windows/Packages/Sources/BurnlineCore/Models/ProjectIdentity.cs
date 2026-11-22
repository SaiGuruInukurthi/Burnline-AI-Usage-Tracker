//
//  ProjectIdentity.cs
//  Burnline (Windows port)
//
//  Copyright (C) 2026 Challapalli Harshavardhan Reddy
//  Licensed under the GNU Affero General Public License v3. See LICENSE and NOTICE.
//

namespace BurnlineCore.Models;

/// <summary>How a project was identified. The kinds have different stability:
/// a git remote survives the directory moving, a path hash does not, which is
/// why resolution tries them in this order.</summary>
public enum ProjectIdentityKind
{
    GitRemote,
    GitRoot,
    Path,
}

public sealed record ProjectIdentity
{
    public ProjectIdentityKind Kind { get; }
    /// <summary>The identity's other half: the normalised remote, or the
    /// hash the kinds built on paths carry.</summary>
    public string Key { get; }

    private ProjectIdentity(ProjectIdentityKind kind, string key)
    {
        Kind = kind;
        Key = key;
    }

    /// <summary>Normalised to <c>host/owner/repo</c>.</summary>
    public static ProjectIdentity GitRemote(string normalisedRemote) => new(ProjectIdentityKind.GitRemote, normalisedRemote);

    /// <summary>SHA-256 of the repository root, for repositories without a remote.</summary>
    public static ProjectIdentity GitRoot(string pathHash) => new(ProjectIdentityKind.GitRoot, pathHash);

    /// <summary>SHA-256 of the working directory, outside any repository.</summary>
    public static ProjectIdentity Path(string pathHash) => new(ProjectIdentityKind.Path, pathHash);

    /// <summary>The projects.identity_kind column.</summary>
    public string KindColumn => Kind switch
    {
        ProjectIdentityKind.GitRemote => "git_remote",
        ProjectIdentityKind.GitRoot => "git_root",
        _ => "path",
    };

    /// <summary>
    /// The identity the columns describe. The kind column is trusted only
    /// in the three spellings the kinds themselves write; anything else
    /// reads as a plain path identity.
    /// </summary>
    public static ProjectIdentity FromColumn(string kindColumn, string key) => kindColumn switch
    {
        "git_remote" => GitRemote(key),
        "git_root" => GitRoot(key),
        _ => Path(key),
    };
}
