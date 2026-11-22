//
//  ComparisonCorpus.cs
//  Burnline (Windows port)
//
//  Copyright (C) 2026 Challapalli Harshavardhan Reddy
//  Licensed under the GNU Affero General Public License v3. See LICENSE and NOTICE.
//

using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using BurnlineCore.Money;

namespace BurnlineServices.Comparisons;

/// <summary>The kind of unit a corpus entry is.</summary>
public enum ComparisonUnitKind
{
    /// <summary>A thing with a size: the King James Bible, a copy of Dune.</summary>
    Unit,
    /// <summary>The figure expressed through a formula: time to read aloud.</summary>
    Derived,
    /// <summary>A line about something beside the figure: a burn pace.</summary>
    Composite,
}

/// <summary>What a unit measures.</summary>
public enum ComparisonMetric
{
    Tokens,
    Cost,
}

/// <summary>A landmark a derived unit can name against itself.</summary>
public sealed record ComparisonLandmark(string Name, double Meters);

/// <summary>
/// One corpus unit, resolved at load: the quantity it stands for is
/// computed from the corpus's conversions, so the conversion ratio lives
/// in exactly one place. Formulaic units carry no value of their own.
/// </summary>
public sealed record ComparisonUnit(
    string Id,
    ComparisonUnitKind Kind,
    ComparisonMetric? Metric,
    /// <summary>The unit as a noun phrase with its article: "the King James Bible".</summary>
    string Label,
    /// <summary>Its plural for counting: "copies of Dune". Null where it has none.</summary>
    string? Many,
    /// <summary>The unit's size in tokens, for units that measure tokens.</summary>
    double? TokenValue,
    /// <summary>The unit's size at API prices, from the corpus's own constants only.</summary>
    Nanodollars? CostValue,
    IReadOnlyList<ComparisonLandmark> Landmarks)
{
    /// <summary>Every template the unit says, by tone. The tone selection
    /// itself is the dashboard engine's business, not the corpus's.</summary>
    public IReadOnlyDictionary<string, IReadOnlyList<string>> Templates { get; init; } =
        new Dictionary<string, IReadOnlyList<string>>();
}

/// <summary>A lifetime-token figure worth announcing, with its wording.</summary>
public sealed record ComparisonMilestone(double Tokens, string Text);

/// <summary>Why a corpus could not be loaded, with the message the interface shows.</summary>
public enum ComparisonCorpusError
{
    Unreadable,
    Malformed,
    UnsupportedSchema,
    Empty,
}

/// <summary>Carries the reason a corpus could not be loaded, so provider
/// health can tell a missing file from a corrupt one from a version
/// mismatch.</summary>
public sealed class ComparisonCorpusException(
    ComparisonCorpusError kind, string message) : Exception(message)
{
    public ComparisonCorpusError Kind { get; } = kind;
}

/// <summary>
/// The comparison corpus: the units lifetime figures are said in, and the
/// milestones worth announcing. This port carries what notifications
/// need — the milestone wording — and the unit magnitudes it resolves
/// against; the dashboard's rotation engine builds on it in a later phase.
/// </summary>
public sealed partial record ComparisonCorpus(
    int SchemaVersion,
    IReadOnlyList<ComparisonUnit> Units,
    IReadOnlyList<ComparisonMilestone> Milestones)
{
    /// <summary>The schema this build reads.</summary>
    public const int SupportedSchemaVersion = 4;

    /// <summary>
    /// Throws rather than returning null, so a diagnostics pane can tell a
    /// missing file from a corrupt one from a version mismatch.
    /// </summary>
    public static ComparisonCorpus Load(string path)
    {
        byte[] data;
        try
        {
            data = File.ReadAllBytes(path);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            throw new ComparisonCorpusException(ComparisonCorpusError.Unreadable,
                $"Comparison corpus could not be read at {Path.GetFileName(path)}: {error.Message}");
        }

        Document dto;
        try
        {
            dto = JsonSerializer.Deserialize<Document>(data,
                    new JsonSerializerOptions { PropertyNameCaseInsensitive = true })
                ?? throw new JsonException("the file holds no document");
        }
        catch (JsonException error)
        {
            throw new ComparisonCorpusException(ComparisonCorpusError.Malformed,
                $"Comparison corpus is not valid JSON for this schema: {error.Message}");
        }

        if (dto.SchemaVersion != SupportedSchemaVersion)
            throw new ComparisonCorpusException(ComparisonCorpusError.UnsupportedSchema,
                $"Comparison corpus is schema v{dto.SchemaVersion}; this build understands v{SupportedSchemaVersion}.");

        var tokensPerWord = dto.Conversions?.TokensPerWord ?? 0.0;
        var tokensPerCodeLine = dto.Conversions?.TokensPerCodeLine ?? 0.0;
        var units = new List<ComparisonUnit>();
        foreach (var unit in dto.Units ?? [])
        {
            var resolved = Resolve(unit, tokensPerWord, tokensPerCodeLine);
            if (resolved is not null) units.Add(resolved);
        }
        if (units.Count == 0)
            throw new ComparisonCorpusException(ComparisonCorpusError.Empty,
                "Comparison corpus contains no units.");

        var milestones = (dto.Milestones ?? [])
            .Select(milestone => new ComparisonMilestone(milestone.Tokens, milestone.Text)).ToList();
        return new ComparisonCorpus(dto.SchemaVersion, units, milestones);
    }

    /// <summary>
    /// The highest milestone strictly crossed going from
    /// <paramref name="oldTotal"/> to <paramref name="newTotal"/> tokens,
    /// worded, or null. Pure, so the notification service can word one off
    /// its own lock.
    /// </summary>
    public string? Milestone(double newTotal, double oldTotal)
    {
        if (!double.IsFinite(newTotal) || !double.IsFinite(oldTotal) || newTotal <= oldTotal)
            return null;
        ComparisonMilestone? crossed = null;
        foreach (var milestone in Milestones)
        {
            if (milestone.Tokens > oldTotal && milestone.Tokens <= newTotal
                && (crossed is null || milestone.Tokens > crossed.Tokens))
                crossed = milestone;
        }
        if (crossed is null) return null;

        var text = crossed.Text;
        while (true)
        {
            var match = ComparePlaceholder().Match(text);
            if (!match.Success) break;
            var unit = Units.FirstOrDefault(unit => unit.Id == match.Groups[1].Value);
            if (unit?.TokenValue is not double unitValue || unitValue <= 0) return null;
            var ratio = crossed.Tokens / unitValue;
            if (!double.IsFinite(ratio) || ratio < 0.5) return null;
            text = text[..match.Index] + Spoken.Length(ratio, unit.Label)
                   + text[(match.Index + match.Length)..];
        }
        return text.Contains('{') ? null : Spoken.CapitalisingFirst(text);
    }

    [GeneratedRegex(@"\{compare:([A-Za-z0-9._-]+)\}")]
    private static partial Regex ComparePlaceholder();

    private static ComparisonUnit? Resolve(Unit unit, double tokensPerWord, double tokensPerCodeLine)
    {
        var kind = unit.Kind switch
        {
            "unit" => ComparisonUnitKind.Unit,
            "derived" => ComparisonUnitKind.Derived,
            "composite" => ComparisonUnitKind.Composite,
            _ => (ComparisonUnitKind?)null,
        };
        if (kind is null) return null;

        double? tokenValue = null;
        Nanodollars? costValue = null;
        if (kind == ComparisonUnitKind.Unit)
        {
            // The corpus stores the underlying quantity, never a
            // precomputed token count, so the conversion ratio lives in
            // exactly one place.
            if (unit.Words is double words) tokenValue = words * tokensPerWord;
            else if (unit.CodeLines is double lines) tokenValue = lines * tokensPerCodeLine;
            else if (unit.Tokens is double tokens) tokenValue = tokens;
            else if (unit.Dollars is double dollars)
                costValue = new Nanodollars(
                    checked((long)Math.Round(dollars * Nanodollars.PerDollar, MidpointRounding.AwayFromZero)));
            else return null;
        }
        else
        {
            // A formula with nothing to say it with is corrupt.
            if ((unit.Templates?.Count ?? 0) == 0) return null;
        }

        var templates = (unit.Templates ?? new Dictionary<string, IReadOnlyList<string>>())
            .Where(entry => entry.Value.Count > 0)
            .ToDictionary(entry => entry.Key, entry => (IReadOnlyList<string>)entry.Value);
        return new ComparisonUnit(
            unit.Id, kind.Value, ParseMetric(unit.Metric), unit.Label ?? unit.Id, unit.Many,
            tokenValue, costValue,
            (unit.Landmarks ?? []).Select(l => new ComparisonLandmark(l.Name ?? "", l.Meters)).ToList())
        {
            Templates = templates,
        };
    }

    private static ComparisonMetric? ParseMetric(string? metric) => metric switch
    {
        "tokens" => ComparisonMetric.Tokens,
        "cost" => ComparisonMetric.Cost,
        _ => null,
    };

    private sealed record Document(
        int SchemaVersion,
        ConversionsDocument? Conversions = null,
        IReadOnlyList<Unit>? Units = null,
        IReadOnlyList<MilestoneDocument>? Milestones = null);

    private sealed record ConversionsDocument(double TokensPerWord, double TokensPerCodeLine);

    private sealed record MilestoneDocument(double Tokens, string Text);

    private sealed record Unit(
        string Id,
        string? Kind,
        string? Metric,
        string? Label,
        string? Many,
        double? Words,
        double? CodeLines,
        double? Tokens,
        double? Dollars,
        IReadOnlyList<LandmarkDocument>? Landmarks = null,
        IReadOnlyDictionary<string, IReadOnlyList<string>>? Templates = null);

    private sealed record LandmarkDocument(string? Name, double Meters);
}

/// <summary>
/// Numbers as a person says them: "twice", "eight and a half times",
/// "nearly nine", "about 1,200". A count of things is never a decimal, and
/// a big one is never more precise than the estimate behind it.
/// </summary>
internal static class Spoken
{
    private static readonly string[] Words =
        ["zero", "one", "two", "three", "four", "five", "six", "seven", "eight", "nine"];

    /// <summary>How many of a unit: "eight and a half", "nearly nine", "41".
    /// A discrete unit counts whole things, floored.</summary>
    internal static string Count(double ratio, bool discrete, CultureInfo? culture = null)
    {
        culture ??= CultureInfo.CurrentCulture;
        if (discrete) return Number(Math.Floor(ratio), culture);
        if (ratio >= 10) return Number(RoundAway(ratio), culture);
        var whole = Math.Floor(ratio);
        return (ratio - whole) switch
        {
            < 0.1 => Number(whole, culture),
            < 0.35 => $"a little more than {Number(whole, culture)}",
            < 0.65 => $"{Number(whole, culture)} and a half",
            < 0.9 => $"nearly {Number(whole + 1, culture)}",
            _ => Number(whole + 1, culture),
        };
    }

    /// <summary>The multiplier as an adverb: "twice", "nearly three times".</summary>
    internal static string Times(double ratio, bool discrete, CultureInfo? culture = null)
    {
        var count = Count(ratio, discrete, culture);
        foreach (var (word, adverb) in new[] { ("two", "twice"), ("one", "once") })
            if (count == word || count.EndsWith(" " + word, StringComparison.Ordinal))
                return count[..(count.Length - word.Length)] + adverb;
        return count + " times";
    }

    /// <summary>A milestone's length against a unit, near one or many times over.</summary>
    internal static string Length(double ratio, string label, CultureInfo? culture = null) => ratio switch
    {
        < 0.95 => $"nearly the length of {label}",
        < 1.15 => $"about the length of {label}",
        < 1.6 => $"a little longer than {label}",
        _ => $"{Times(ratio, discrete: false, culture)} the length of {label}",
    };

    /// <summary>
    /// Words under ten, then digits; from a hundred, two significant
    /// figures with "about" when that rounded anything away.
    /// </summary>
    internal static string Number(double value, CultureInfo? culture = null)
    {
        culture ??= CultureInfo.CurrentCulture;
        if (value < 10 && value >= 0) return Words[(int)value];
        if (value >= 1_000_000)
            return $"about {Significant(value / 1_000_000, 2).ToString("0.###", culture)} million";
        if (value >= 100)
        {
            var rounded = Significant(value, 2);
            return (rounded == value ? "" : "about ") + ((long)rounded).ToString("N0", culture);
        }
        return ((long)value).ToString("N0", culture);
    }

    /// <summary>Keeps <paramref name="digits"/> significant figures of a positive number.</summary>
    internal static double Significant(double value, int digits)
    {
        if (value <= 0 || !double.IsFinite(value)) return value;
        var scale = Math.Pow(10, digits - Math.Floor(Math.Log10(value)) - 1);
        return RoundAway(value * scale) / scale;
    }

    private static double RoundAway(double value) => Math.Round(value, MidpointRounding.AwayFromZero);

    internal static string CapitalisingFirst(string text) =>
        string.IsNullOrEmpty(text) ? text : char.ToUpperInvariant(text[0]) + text[1..];
}
