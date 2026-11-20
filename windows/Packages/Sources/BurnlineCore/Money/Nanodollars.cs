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

    public int CompareTo(Nanodollars other) => Value.CompareTo(other.Value);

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
