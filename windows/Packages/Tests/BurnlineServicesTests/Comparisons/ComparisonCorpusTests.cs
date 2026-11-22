//
//  ComparisonCorpusTests.cs
//  Burnline (Windows port)
//
//  Copyright (C) 2026 Challapalli Harshavardhan Reddy
//  Licensed under the GNU Affero General Public License v3. See LICENSE and NOTICE.
//

using System.Text.Json;
using BurnlineCore.Money;
using BurnlineServices.Comparisons;
using Xunit;

namespace BurnlineServicesTests.Comparisons;

public sealed class ComparisonCorpusTests
{
    /// <summary>A corpus small enough to hand-check: one book of one
    /// hundred tokens, five milestones against it.</summary>
    private static ComparisonCorpus Crafted()
    {
        var book = new ComparisonUnit("lit.book", ComparisonUnitKind.Unit, ComparisonMetric.Tokens,
            "the book", "copies of the book", 100, null, []);
        var milestones = new[]
        {
            new ComparisonMilestone(90, "Your first 90 tokens: {compare:lit.book}."),
            new ComparisonMilestone(100, "Your first 100 tokens: {compare:lit.book}."),
            new ComparisonMilestone(110, "Your first 110 tokens: {compare:lit.book}."),
            new ComparisonMilestone(150, "Your first 150 tokens: {compare:lit.book}."),
            new ComparisonMilestone(200, "Your first 200 tokens: {compare:lit.book}."),
        };
        return new ComparisonCorpus(4, [book], milestones);
    }

    [Theory]
    [InlineData(200.0, 100.0, "Your first 200 tokens: twice the length of the book.")]
    [InlineData(90.0, 10.0, "Your first 90 tokens: nearly the length of the book.")]
    [InlineData(100.0, 50.0, "Your first 100 tokens: about the length of the book.")]
    [InlineData(110.0, 50.0, "Your first 110 tokens: about the length of the book.")]
    [InlineData(200.0, 50.0, "Your first 200 tokens: twice the length of the book.")]
    public void a_crossed_milestone_is_worded_against_the_unit(double newTotal, double oldTotal,
        string expected)
    {
        Assert.Equal(expected, Crafted().Milestone(newTotal, oldTotal));
    }

    [Fact]
    public void the_highest_milestone_strictly_crossed_is_the_one_announced()
    {
        // From 100 to 200 crosses 110, 150 and 200: the highest says it.
        Assert.Equal("Your first 200 tokens: twice the length of the book.", Crafted().Milestone(200, 100));
        // Landing exactly on a milestone counts; starting on one does not.
        Assert.Equal("Your first 100 tokens: about the length of the book.", Crafted().Milestone(100, 99));
        Assert.Equal("Your first 110 tokens: about the length of the book.", Crafted().Milestone(110, 100));
        Assert.Null(Crafted().Milestone(110, 110));
    }

    [Fact]
    public void no_crossing_no_milestone()
    {
        Assert.Null(Crafted().Milestone(90, 90));
        Assert.Null(Crafted().Milestone(50, 100));
    }

    [Fact]
    public void a_milestone_under_half_the_unit_is_too_small_to_say()
    {
        var small = new ComparisonCorpus(4,
            [new ComparisonUnit("lit.book", ComparisonUnitKind.Unit, ComparisonMetric.Tokens,
                "the book", null, 100, null, [])],
            [new ComparisonMilestone(40, "Your first 40 tokens: {compare:lit.book}.")]);
        Assert.Null(small.Milestone(40, 10));
    }

    [Fact]
    public void a_milestone_referencing_an_unknown_unit_says_nothing()
    {
        var unknown = new ComparisonCorpus(4,
            [new ComparisonUnit("lit.book", ComparisonUnitKind.Unit, ComparisonMetric.Tokens,
                "the book", null, 100, null, [])],
            [new ComparisonMilestone(150, "Your first 150 tokens: {compare:lit.unknown}.")]);
        Assert.Null(unknown.Milestone(150, 100));
    }

    [Fact]
    public void a_milestone_referencing_a_formulaic_unit_says_nothing()
    {
        var formulaic = new ComparisonUnit("time.reading", ComparisonUnitKind.Derived, null,
            "the reading time", null, null, null, [])
        {
            Templates = new Dictionary<string, IReadOnlyList<string>>
            {
                ["dry"] = ["{count} hours of reading aloud."],
            },
        };
        var corpus = new ComparisonCorpus(4, [formulaic],
            [new ComparisonMilestone(150, "Your first 150 tokens: {compare:time.reading}.")]);
        Assert.Null(corpus.Milestone(150, 100));
    }

    [Fact]
    public void a_template_left_unfilled_says_nothing()
    {
        var corpus = new ComparisonCorpus(4,
            [new ComparisonUnit("lit.book", ComparisonUnitKind.Unit, ComparisonMetric.Tokens,
                "the book", null, 100, null, [])],
            [new ComparisonMilestone(150, "Your first 150 tokens: {compare:lit.book} and {leftover.")]);
        Assert.Null(corpus.Milestone(150, 100));
    }

    [Fact]
    public void a_missing_corpus_names_the_file()
    {
        var error = Assert.Throws<ComparisonCorpusException>(
            () => ComparisonCorpus.Load(Path.Combine(Path.GetTempPath(), "burnline-no-such-corpus.json")));
        Assert.Equal(ComparisonCorpusError.Unreadable, error.Kind);
        Assert.Contains("burnline-no-such-corpus.json", error.Message);
    }

    [Fact]
    public void a_corpus_that_is_not_json_is_malformed()
    {
        using var scratch = new TestDirectory();
        var path = Path.Combine(scratch.Root, "comparisons.json");
        File.WriteAllText(path, "{ this is not a corpus");
        var error = Assert.Throws<ComparisonCorpusException>(() => ComparisonCorpus.Load(path));
        Assert.Equal(ComparisonCorpusError.Malformed, error.Kind);
    }

    [Fact]
    public void a_corpus_from_a_future_schema_says_so()
    {
        using var scratch = new TestDirectory();
        var path = Path.Combine(scratch.Root, "comparisons.json");
        File.WriteAllText(path, JsonSerializer.Serialize(new { schemaVersion = 5 }));
        var error = Assert.Throws<ComparisonCorpusException>(() => ComparisonCorpus.Load(path));
        Assert.Equal(ComparisonCorpusError.UnsupportedSchema, error.Kind);
        Assert.Equal("Comparison corpus is schema v5; this build understands v4.", error.Message);
    }

    [Fact]
    public void a_corpus_with_no_resolvable_units_is_empty()
    {
        using var scratch = new TestDirectory();
        var path = Path.Combine(scratch.Root, "comparisons.json");
        File.WriteAllText(path, """
            {"schemaVersion": 4, "units": [{"id": "x", "kind": "mystery"}]}
            """);
        var error = Assert.Throws<ComparisonCorpusException>(() => ComparisonCorpus.Load(path));
        Assert.Equal(ComparisonCorpusError.Empty, error.Kind);
        Assert.Equal("Comparison corpus contains no units.", error.Message);
    }

    [Fact]
    public void loading_resolves_each_unit_through_the_corpus_conversions()
    {
        using var scratch = new TestDirectory();
        var path = Path.Combine(scratch.Root, "comparisons.json");
        File.WriteAllText(path, """
            {
              "schemaVersion": 4,
              "conversions": {"tokensPerWord": 1.3, "tokensPerCodeLine": 9.0},
              "units": [
                {"id": "lit.words", "kind": "unit", "metric": "tokens", "label": "the novel",
                 "words": 100},
                {"id": "code.lines", "kind": "unit", "metric": "tokens", "label": "the project",
                 "codeLines": 20},
                {"id": "flat.tokens", "kind": "unit", "metric": "tokens", "label": "the batch",
                 "tokens": 7},
                {"id": "money.coffee", "kind": "unit", "metric": "cost", "label": "the coffee",
                 "dollars": 6.5},
                {"id": "time.aloud", "kind": "derived", "templates": {"dry": ["{count} hours"]}},
                {"id": "broken.derived", "kind": "derived"}
              ]
            }
            """);
        var corpus = ComparisonCorpus.Load(path);

        Assert.Equal(5, corpus.Units.Count);
        var words = corpus.Units.Single(unit => unit.Id == "lit.words");
        Assert.Equal(130.0, words.TokenValue);
        var lines = corpus.Units.Single(unit => unit.Id == "code.lines");
        Assert.Equal(180.0, lines.TokenValue);
        var tokens = corpus.Units.Single(unit => unit.Id == "flat.tokens");
        Assert.Equal(7.0, tokens.TokenValue);
        var coffee = corpus.Units.Single(unit => unit.Id == "money.coffee");
        Assert.Null(coffee.TokenValue);
        Assert.True(coffee.CostValue is Nanodollars(6_500_000_000L));
        // A derived unit with nothing to say it with is dropped, not kept
        // half-alive.
        Assert.DoesNotContain(corpus.Units, unit => unit.Id == "broken.derived");
    }

    [Fact]
    public void the_shipped_corpus_loads_and_words_the_billion_token_milestone()
    {
        var corpus = ComparisonCorpus.Load(RepoPaths.ComparisonsFile);

        Assert.Equal(4, corpus.SchemaVersion);
        Assert.Equal(76, corpus.Units.Count);
        Assert.Equal(5, corpus.Milestones.Count);

        var text = corpus.Milestone(1_000_000_000, 500_000_000);
        Assert.NotNull(text);
        Assert.StartsWith("A billion tokens: ", text);
        // Nothing the corpus writes is left as a placeholder.
        Assert.DoesNotContain("{", text);
    }
}
