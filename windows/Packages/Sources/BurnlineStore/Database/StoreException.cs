//
//  StoreException.cs
//  Burnline (Windows port)
//
//  Copyright (C) 2026 Challapalli Harshavardhan Reddy
//  Licensed under the GNU Affero General Public License v3. See LICENSE and NOTICE.
//

namespace BurnlineStore.Database;

/// <summary>A request the store refused: a provider it does not know, a
/// database it cannot honour. The message carries the reason and never any
/// provider content.</summary>
public sealed class StoreException(string message) : Exception(message);
