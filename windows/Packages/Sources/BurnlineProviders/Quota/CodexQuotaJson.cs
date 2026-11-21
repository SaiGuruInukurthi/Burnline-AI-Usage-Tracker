//
//  CodexQuotaJson.cs
//  Burnline (Windows port)
//
//  Copyright (C) 2026 Challapalli Harshavardhan Reddy
//  Licensed under the GNU Affero General Public License v3. See LICENSE and NOTICE.
//

using System.Text.Json.Serialization;

namespace BurnlineProviders.Quota;

/// <summary>One window of a Codex rate-limit snapshot, before it is
/// classified by duration.</summary>
internal sealed record CodexLimitWindow(double UsedPercent, long? ResetsAt, long? WindowMinutes);

/// <summary>
/// The shapes of the two Codex quota sources. Field names follow the
/// protocol schema codex app-server generate-json-schema prints: the
/// app-server in camel case, rollout files in snake case. Only the fields
/// Burnline reads are declared; anything else a response carries is
/// skipped without complaint.
/// </summary>
internal sealed class CodexResponseEnvelope
{
    public long? Id { get; set; }
    public CodexResponseFailure? Error { get; set; }
}

internal sealed class CodexResponseFailure
{
    public string? Message { get; set; }
}

internal sealed class CodexRateLimitsResponse
{
    public CodexLimitSnapshot? RateLimits { get; set; }
    public Dictionary<string, CodexLimitSnapshot>? RateLimitsByLimitId { get; set; }
    public CodexResetCredits? RateLimitResetCredits { get; set; }
}

internal sealed class CodexLimitSnapshot
{
    public string? LimitId { get; set; }
    public string? LimitName { get; set; }
    public string? PlanType { get; set; }
    public CodexLimitWindowDto? Primary { get; set; }
    public CodexLimitWindowDto? Secondary { get; set; }
    public CodexIndividualLimitDto? IndividualLimit { get; set; }
}

internal sealed class CodexLimitWindowDto
{
    public double UsedPercent { get; set; }
    public long? ResetsAt { get; set; }
    public long? WindowDurationMins { get; set; }
}

internal sealed class CodexIndividualLimitDto
{
    public double RemainingPercent { get; set; }
    public long? ResetsAt { get; set; }
}

internal sealed class CodexResetCredits
{
    public int? AvailableCount { get; set; }
    public List<CodexResetCredit>? Credits { get; set; }
}

internal sealed class CodexResetCredit
{
    public string Id { get; set; } = "";
    public long? GrantedAt { get; set; }
    public long? ExpiresAt { get; set; }
    public string? ResetType { get; set; }
    public string? Status { get; set; }
}

internal sealed class CodexRolloutEvent
{
    public string? Timestamp { get; set; }
    public CodexRolloutPayload? Payload { get; set; }
}

internal sealed class CodexRolloutPayload
{
    public string? Type { get; set; }

    [JsonPropertyName("rate_limits")]
    public CodexRolloutLimits? RateLimits { get; set; }
}

internal sealed class CodexRolloutLimits
{
    [JsonPropertyName("limit_id")]
    public string? LimitId { get; set; }

    [JsonPropertyName("plan_type")]
    public string? PlanType { get; set; }

    public CodexRolloutWindow? Primary { get; set; }
    public CodexRolloutWindow? Secondary { get; set; }
}

internal sealed class CodexRolloutWindow
{
    [JsonPropertyName("used_percent")]
    public double UsedPercent { get; set; }

    [JsonPropertyName("resets_at")]
    public long? ResetsAt { get; set; }

    [JsonPropertyName("window_minutes")]
    public long? WindowMinutes { get; set; }
}

[JsonSourceGenerationOptions(PropertyNameCaseInsensitive = true)]
[JsonSerializable(typeof(CodexResponseEnvelope))]
[JsonSerializable(typeof(CodexRateLimitsResponse))]
[JsonSerializable(typeof(CodexRolloutEvent))]
internal sealed partial class CodexEnvelopeJsonContext : JsonSerializerContext;
