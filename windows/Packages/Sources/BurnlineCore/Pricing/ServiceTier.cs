//
//  ServiceTier.cs
//  Burnline (Windows port)
//
//  Copyright (C) 2026 Challapalli Harshavardhan Reddy
//  Licensed under the GNU Affero General Public License v3. See LICENSE and NOTICE.
//

namespace BurnlineCore.Pricing;

/// <summary>The billing tier a request ran at. Providers charge some tiers a
/// multiple of the standard rate (OpenAI's priority processing, Anthropic's
/// fast mode) and others less (OpenAI's flex).</summary>
public enum ServiceTier
{
    Standard,
    Priority,
    Flex,
    Ultrafast,
    Fast,
}

public static class ServiceTierExtensions
{
    /// <summary>The service_tier column's spelling.</summary>
    public static string ColumnValue(this ServiceTier tier) => tier switch
    {
        ServiceTier.Priority => "priority",
        ServiceTier.Flex => "flex",
        ServiceTier.Ultrafast => "ultrafast",
        ServiceTier.Fast => "fast",
        _ => "standard",
    };

    /// <summary>The tier a recorded value bills at, or null for a value
    /// Burnline does not know, which prices at standard rates with estimated
    /// confidence. Absent and the providers' names for their default tier are
    /// standard. Codex calls OpenAI's priority processing "fast"; Claude's
    /// "fast" is Anthropic's own fast mode, so the same recorded word maps by
    /// provider.</summary>
    public static ServiceTier? FromRecorded(string? recorded, string providerKey)
    {
        switch (recorded?.ToLowerInvariant())
        {
            case null:
            case "":
            case "default":
            case "standard":
            case "auto":
                return ServiceTier.Standard;
            case "priority":
                return ServiceTier.Priority;
            case "fast":
                return providerKey == Providers.ProviderKeys.Codex
                    ? ServiceTier.Priority
                    : ServiceTier.Fast;
            case "flex":
                return ServiceTier.Flex;
            case "ultrafast":
                return ServiceTier.Ultrafast;
            default:
                return null;
        }
    }

    /// <summary>The column read back; anything unrecognised bills at standard
    /// with estimated confidence, as an unstated tier does.</summary>
    public static ServiceTier ParseTier(string? column) => column switch
    {
        "priority" => ServiceTier.Priority,
        "flex" => ServiceTier.Flex,
        "ultrafast" => ServiceTier.Ultrafast,
        "fast" => ServiceTier.Fast,
        _ => ServiceTier.Standard,
    };
}
