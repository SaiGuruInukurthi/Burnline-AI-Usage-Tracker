//
//  JsonLines.cs
//  Burnline (Windows port)
//
//  Copyright (C) 2026 Challapalli Harshavardhan Reddy
//  Licensed under the GNU Affero General Public License v3. See LICENSE and NOTICE.
//

using System.Globalization;
using System.Text.Json;

namespace BurnlineProviders.Reading;

/// <summary>
/// What every JSONL transcript parser shares: timestamps in the providers'
/// common format, and decoding failures reduced to reasons that quote nothing.
/// </summary>
public static class JsonLines
{
    /// <summary><c>2026-10-30T12:34:56.789Z</c>, with or without the fraction,
    /// as whole epoch seconds. A millisecond timestamp is truncated toward the
    /// past, so it never lands in the following second's bucket.</summary>
    public static long? Timestamp(string? text)
    {
        if (text is null) return null;
        if (!TryParse(text, out var moment)) return null;
        var milliseconds = moment.ToUnixTimeMilliseconds();
        return FloorMillisecondsToSeconds(milliseconds);
    }

    /// <summary>The same, in epoch milliseconds, for gaps finer than a second.</summary>
    public static long? Milliseconds(string? text)
    {
        if (text is null) return null;
        if (!TryParse(text, out var moment)) return null;
        return moment.ToUnixTimeMilliseconds();
    }

    private static bool TryParse(string text, out DateTimeOffset moment) =>
        DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out moment);

    internal static long FloorMillisecondsToSeconds(long milliseconds)
    {
        var quotient = Math.DivRem(milliseconds, 1000L, out var remainder);
        return remainder < 0 ? quotient - 1 : quotient;
    }

    /// <summary>A decoding failure as a short reason, naming the field but
    /// quoting no content. A failure at the root names no field, so it stays
    /// generic.</summary>
    public static string Describe(JsonException error) =>
        error.Path is { Length: > 1 } path ? $"unexpected value at {path}" : "unreadable JSON";
}
