//
//  Nanodollars.cs
//  Burnline (Windows port)
//
//  Copyright (C) 2026 Challapalli Harshavardhan Reddy
//  Licensed under the GNU Affero General Public License v3. See LICENSE and NOTICE.
//

namespace BurnlineCore.Money;

/// <summary>
/// Money in integer nanodollars: US dollars times 10^9 in a signed 64-bit
/// integer, covering about ±9.2 billion dollars. The contracts forbid a
/// float anywhere on the cost path; this type is that rule.
/// </summary>
public readonly record struct Nanodollars(long Value) : IComparable<Nanodollars>
{
    /// <summary>Nanodollars in one dollar.</summary>
    public const long PerDollar = 1_000_000_000;

    public static readonly Nanodollars Zero = new(0);

    /// <summary>The amount in dollars as a decimal, for the currency
    /// formatter. Exact decimal arithmetic; money never touches a float.</summary>
    public decimal DecimalDollars => Value / (decimal)PerDollar;

    public int CompareTo(Nanodollars other) => Value.CompareTo(other.Value);

    /// <summary>
    /// Parses a plain decimal dollar amount such as "15", "0.30" or "-1.5".
    /// Null for anything else, for more than nine fractional digits (which
    /// would need rounding), and for amounts out of range: a price enters the
    /// system only through this exact path, never through a float.
    /// </summary>
    public static Nanodollars? FromDecimalString(string text)
    {
        var span = text.AsSpan();
        var negative = false;
        if (!span.IsEmpty && span[0] == '-')
        {
            negative = true;
            span = span[1..];
        }

        long whole = 0;
        var position = 0;
        for (; position < span.Length && char.IsAsciiDigit(span[position]); position++)
        {
            var digit = span[position] - '0';
            if (whole > (long.MaxValue - digit) / 10)
                return null;
            whole = whole * 10 + digit;
        }
        // The whole part has at least one digit; a bare sign or "." is not a number.
        if (position == 0)
            return null;

        long fraction = 0;
        if (position < span.Length)
        {
            // A fraction is optional, but when the point is there, digits follow it.
            if (span[position] != '.')
                return null;
            position++;
            var digits = 0;
            for (; position < span.Length && char.IsAsciiDigit(span[position]); position++)
            {
                // A tenth fractional digit would need rounding, which would make the price inexact.
                if (digits == 9)
                    return null;
                var digit = span[position] - '0';
                if (fraction > (long.MaxValue - digit) / 10)
                    return null;
                fraction = fraction * 10 + digit;
                digits++;
            }
            if (digits == 0)
                return null;
            for (var pad = digits; pad < 9; pad++)
            {
                if (fraction > long.MaxValue / 10)
                    return null;
                fraction *= 10;
            }
        }
        // Nothing may follow the number.
        if (position != span.Length)
            return null;

        if (whole > (long.MaxValue - fraction) / PerDollar)
            return null;
        var magnitude = whole * PerDollar + fraction;
        return new Nanodollars(negative ? -magnitude : magnitude);
    }

    /// <summary>
    /// Dollars and cents, truncated toward zero, exact for any value the
    /// type can hold.
    /// </summary>
    public string FormatUsd()
    {
        var sign = Value < 0 ? "-" : "";
        // Int128 so the most negative value can be negated safely.
        Int128 absolute = Value < 0 ? -(Int128)Value : Value;
        var dollars = absolute / PerDollar;
        var cents = (absolute % PerDollar) / (PerDollar / 100);
        return $"{sign}${dollars}.{cents:D2}";
    }

    public static Nanodollars operator +(Nanodollars left, Nanodollars right) => new(checked(left.Value + right.Value));
    public static Nanodollars operator -(Nanodollars left, Nanodollars right) => new(checked(left.Value - right.Value));
    public static bool operator <(Nanodollars left, Nanodollars right) => left.Value < right.Value;
    public static bool operator >(Nanodollars left, Nanodollars right) => left.Value > right.Value;
    public static bool operator <=(Nanodollars left, Nanodollars right) => left.Value <= right.Value;
    public static bool operator >=(Nanodollars left, Nanodollars right) => left.Value >= right.Value;

    public override string ToString() => FormatUsd();
}
