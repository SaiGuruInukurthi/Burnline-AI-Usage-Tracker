//
//  Format.cs
//  Burnline (Windows port)
//
//  Copyright (C) 2026 Challapalli Harshavardhan Reddy
//  Licensed under the GNU Affero General Public License v3. See LICENSE and NOTICE.
//

using System.Globalization;
using BurnlineCore.Money;
using BurnlineCore.Providers;

namespace BurnlineUI;

/// <summary>
/// Figures as the tray and the dashboard write them. Ported from the Mac's
/// <c>Format.swift</c>, so both platforms speak the same figures.
/// </summary>
public static class Format
{
    /// <summary>"842", "12.4K", "18.6M", "1.2B": one decimal place, dropped
    /// when it is a .0.</summary>
    public static string Tokens(long count)
    {
        var value = (double)count;
        string Scaled(double divisor, string unit)
        {
            var text = (value / divisor).ToString("0.0", CultureInfo.InvariantCulture);
            return (text.EndsWith(".0", StringComparison.Ordinal) ? text[..^2] : text) + unit;
        }

        return Math.Abs(value) switch
        {
            < 1_000 => $"{count}",
            < 999_950 => Scaled(1_000, "K"),
            < 999_950_000 => Scaled(1_000_000, "M"),
            _ => Scaled(1_000_000_000, "B"),
        };
    }

    /// <summary>"$12.84", "$1,240.00", in the user's locale, USD always.</summary>
    public static string Cost(Nanodollars amount, CultureInfo? culture = null)
    {
        culture ??= CultureInfo.CurrentCulture;
        return amount.DecimalDollars.ToString("C", culture);
    }

    /// <summary>"842", "44.4K", "1.54M", "135M", "5.98B": up to three
    /// significant figures, as the dashboard's figures read, without
    /// trailing zeros.</summary>
    public static string Figure(long count)
    {
        var value = (double)count;
        if (Math.Abs(value) < 1_000)
            return $"{count}";

        (double Divisor, string Unit)[] units =
            [(1, ""), (1e3, "K"), (1e6, "M"), (1e9, "B"), (1e12, "T")];
        for (var index = 1; index < units.Length; index++)
        {
            var (divisor, unit) = units[index];
            var scaled = value / divisor;
            var decimals = Math.Abs(scaled) < 10 ? 2 : Math.Abs(scaled) < 100 ? 1 : 0;
            var text = scaled.ToString($"0.{new string('#', decimals)}", CultureInfo.InvariantCulture);
            // 999.6K rounds to 1000K, which reads as the next unit.
            if (double.Parse(text, CultureInfo.InvariantCulture) >= 1_000 && index < units.Length - 1)
                continue;
            // "7K", not "7.00K".
            return Trimmed(text) + unit;
        }
        return $"{count}";
    }

    private static string Trimmed(string text)
    {
        if (!text.Contains('.', StringComparison.Ordinal))
            return text;
        return text.TrimEnd('0').TrimEnd('.');
    }

    /// <summary>"78%".</summary>
    public static string Percent(double value) => $"{(long)Math.Round(value)}%";

    /// <summary>"26.3%", "&lt;0.1%", "0%": a share of a whole, from a fraction.</summary>
    public static string Share(double fraction)
    {
        if (fraction <= 0)
            return "0%";
        if (fraction < 0.001)
            return "<0.1%";
        return (fraction * 100).ToString("0.0", CultureInfo.InvariantCulture) + "%";
    }

    /// <summary>An axis label: "$150", "$2.50", "300M".</summary>
    public static string AxisCost(double dollars)
    {
        if (dollars == 0)
            return "0";
        return dollars < 10 && Math.Round(dollars) != dollars
            ? $"${dollars.ToString("0.00", CultureInfo.InvariantCulture)}"
            : "$" + Figure((long)Math.Round(dollars));
    }

    /// <summary>Claude's quota covers the whole account, so it is named for it.</summary>
    public static string QuotaLabel(string provider) =>
        provider == ProviderKeys.ClaudeCode ? "Claude" : ProviderKeys.DisplayName(provider);
}
