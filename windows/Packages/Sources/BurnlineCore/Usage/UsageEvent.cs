//
//  UsageEvent.cs
//  Burnline (Windows port)
//
//  Copyright (C) 2026 Challapalli Harshavardhan Reddy
//  Licensed under the GNU Affero General Public License v3. See LICENSE and NOTICE.
//

using BurnlineCore.Money;

namespace BurnlineCore.Usage;

/// <summary>
/// One usage event as stored, the canonical shape every provider's
/// records normalise into. Token counts are facts; the cost is derived
/// and may be unknown, which is null here — never zero, because zero
/// would say the usage was free when the truth is that it was never
/// priced.
/// </summary>
public sealed record UsageEvent(
    long Id,
    string ProviderKey,
    long ProviderId,
    long? ModelId,
    long? SessionId,
    long? ProjectId,
    long TimestampUtcSeconds,
    long InputTokens,
    long CachedInputTokens,
    long CacheWriteTokens,
    long CacheWrite1hTokens,
    long OutputTokens,
    long ReasoningTokens,
    string? ServiceTier,
    long? PricingVersionId,
    Nanodollars? Cost,
    string? PricingConfidence,
    Nanodollars? CacheSavings,
    long SourceFileId,
    string SourceEventId,
    string? SourceSchemaVersion,
    long? SourceOffset);
