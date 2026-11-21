//
//  TokenCounts.cs
//  Burnline (Windows port)
//
//  Copyright (C) 2026 Challapalli Harshavardhan Reddy
//  Licensed under the GNU Affero General Public License v3. See LICENSE and NOTICE.
//

namespace BurnlineCore.Models;

/// <summary>
/// Token counts for one usage event. These are facts: everything else about an
/// event is derived from them.
///
/// Construction validates, so every value in circulation is non-negative and
/// its processed total fits in 64 bits.
/// </summary>
public sealed record TokenCounts
{
    public long Input { get; }
    public long CachedInput { get; }
    public long CacheWrite { get; }
    /// <summary>The part of <see cref="CacheWrite"/> cached for an hour rather
    /// than five minutes. A subset, never added to <see cref="CacheWrite"/>,
    /// because the two durations are priced differently.</summary>
    public long CacheWriteOneHour { get; }
    public long Output { get; }
    public long Reasoning { get; }

    /// <summary>Input + cached input + output. Cached reads are counted.
    /// Reasoning is reported separately and not added, because some providers
    /// already fold it into output and double-counting would be invisible.</summary>
    public long Processed { get; }

    public static TokenCounts Zero { get; } = new();

    public TokenCounts(long input = 0, long cachedInput = 0, long cacheWrite = 0,
                       long cacheWriteOneHour = 0, long output = 0, long reasoning = 0)
    {
        var fields = new (string Name, long Value)[]
        {
            ("input", input), ("cachedInput", cachedInput), ("cacheWrite", cacheWrite),
            ("cacheWriteOneHour", cacheWriteOneHour), ("output", output), ("reasoning", reasoning),
        };
        foreach (var (name, value) in fields)
        {
            if (value < 0)
                throw new TokenCountException($"{name} is negative");
        }
        if (cacheWriteOneHour > cacheWrite)
            throw new TokenCountException("cacheWriteOneHour exceeds cacheWrite");

        try
        {
            checked
            {
                Processed = input + cachedInput + output;
            }
        }
        catch (OverflowException)
        {
            throw new TokenCountException("the processed total overflows");
        }

        Input = input;
        CachedInput = cachedInput;
        CacheWrite = cacheWrite;
        CacheWriteOneHour = cacheWriteOneHour;
        Output = output;
        Reasoning = reasoning;
    }
}

/// <summary>Why a token count was refused. Carries a reason only: never any
/// provider content.</summary>
public sealed class TokenCountException(string message) : Exception(message);
