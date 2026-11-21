//
//  EventInsert.cs
//  Burnline (Windows port)
//
//  Copyright (C) 2026 Challapalli Harshavardhan Reddy
//  Licensed under the GNU Affero General Public License v3. See LICENSE and NOTICE.
//

using BurnlineCore.Models;
using BurnlineCore.Pricing;

namespace BurnlineStore.Ingestion;

/// <summary>One event ready for its row: identities resolved, cost decided.
/// Internal to the store, because it exists only for the hop from the batch
/// to the insert; everything lasting reads back through the public usage
/// model.</summary>
internal sealed record EventInsert(
    long ProviderId,
    long? ModelId,
    long SessionId,
    long? ProjectId,
    long TimestampSeconds,
    TokenCounts Tokens,
    string? ServiceTier,
    CostAttribution Cost,
    string SourceType,
    string? File,
    string EventId,
    string? SchemaVersion,
    long Offset);
