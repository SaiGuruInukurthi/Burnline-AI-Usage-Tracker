//
//  StoreException.cs
//  Burnline (Windows port)
//
//  Copyright (C) 2026 Challapalli Harshavardhan Reddy
//  Licensed under the GNU Affero General Public License v3. See LICENSE and NOTICE.
//

using BurnlineCore.Models;

namespace BurnlineStore.Database;

/// <summary>A request the store refused: a provider it does not know, a
/// database it cannot honour. The message carries the reason and never any
/// provider content. A failure-carrying construction hands the interface its
/// exact wording, so a classified refusal keeps the explanation it earned.</summary>
public sealed class StoreException(string message, StoreFailure? failure = null) : Exception(message)
{
    /// <summary>
    /// The failure as the interface explains it, when the store already knows
    /// which one it is; null leaves the classification to the mapper.
    /// </summary>
    public StoreFailure? Failure { get; } = failure;
}
