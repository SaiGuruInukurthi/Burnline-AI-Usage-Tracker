//
//  PricerTests.cs
//  Burnline (Windows port)
//
//  Copyright (C) 2026 Challapalli Harshavardhan Reddy
//  Licensed under the GNU Affero General Public License v3. See LICENSE and NOTICE.
//

using BurnlineCore.Models;
using BurnlineCore.Money;
using BurnlineCore.Pricing;
using Xunit;

namespace BurnlineCoreTests.Pricing;

public sealed class PricerTests
{
    private const long T0 = 1_700_000_000;
    private const long T1 = 1_800_000_000;

    /// <summary>$3 input, $0.30 cached, $3.75 five-minute write, $6 one-hour
    /// write, $15 output. Reasoning is free of a rate here, as providers count
    /// it inside output.</summary>
    private static TokenRates StandardRates => new(
        input: new Nanodollars(3_000_000_000L),
        cachedInput: new Nanodollars(300_000_000L),
        cacheWrite: new Nanodollars(3_750_000_000L),
        cacheWriteOneHour: new Nanodollars(6_000_000_000L),
        output: new Nanodollars(15_000_000_000L));

    private static PricingVersion Version(long id, long from, long? until = null, TokenRates? rates = null,
                                          ServiceTier tier = ServiceTier.Standard, long band = 0,
                                          string source = "bundled", PricingConfidence confidence = PricingConfidence.Exact) =>
        new(id, modelId: 1, validFromSeconds: from, validUntilSeconds: until, serviceTier: tier,
            abovePromptTokens: band, rates: rates ?? StandardRates, source: source, confidence: confidence);

    [Fact(DisplayName = "a plain event costs the sum of its components at their own rates")]
    public void a_plain_event_costs_the_sum_of_its_components_at_their_own_rates()
    {
        var cost = Pricer.Price(new TokenCounts(input: 1_000_000, cachedInput: 500_000, cacheWrite: 200_000,
                                                output: 1_000_000),
                                ServiceTier.Standard, T0 + 100, [Version(1, T0)]);

        // $3 input + $0.15 cached + $0.75 five-minute write + $15 output.
        Assert.True(cost.IsPriced);
        Assert.Equal(1, cost.PricingVersionId);
        Assert.Equal(new Nanodollars(18_900_000_000L), cost.Amount);
        Assert.Equal(PricingConfidence.Exact, cost.Confidence);
    }

    [Fact(DisplayName = "EC-R1 an event exactly on a price boundary takes the new price")]
    public void EC_R1_an_event_exactly_on_a_price_boundary_takes_the_new_price()
    {
        var old = Version(1, T0, until: T1, rates: new TokenRates(input: new Nanodollars(1_000_000_000L)));
        var updated = Version(2, T1, rates: new TokenRates(input: new Nanodollars(2_000_000_000L)));
        var tokens = new TokenCounts(input: 1_000_000);

        var before = Pricer.Price(tokens, ServiceTier.Standard, T1 - 1, [old, updated]);
        var at = Pricer.Price(tokens, ServiceTier.Standard, T1, [old, updated]);

        Assert.Equal(new Nanodollars(1_000_000_000L), before.Amount);
        Assert.Equal(new Nanodollars(2_000_000_000L), at.Amount);
    }

    [Fact(DisplayName = "a model with rows but none covering the time is a gap, not today's price")]
    public void a_model_with_rows_but_none_covering_the_time_is_a_gap_not_today_s_price()
    {
        var cost = Pricer.Price(new TokenCounts(input: 1), ServiceTier.Standard, T1 + 1,
                                 [Version(1, T0, until: T1)]);

        Assert.False(cost.IsPriced);
        Assert.Equal(UnpricedReason.NoPricingVersion, cost.Reason);
    }

    [Fact(DisplayName = "a model with no rows at all is unknown, which is not the same as a gap")]
    public void a_model_with_no_rows_at_all_is_unknown_which_is_not_the_same_as_a_gap()
    {
        var cost = Pricer.Price(new TokenCounts(input: 1), ServiceTier.Standard, T0, []);

        Assert.False(cost.IsPriced);
        Assert.Equal(UnpricedReason.UnknownModel, cost.Reason);
    }

    [Fact(DisplayName = "a tier the model has no rows for falls back to standard, marked estimated")]
    public void a_tier_the_model_has_no_rows_for_falls_back_to_standard_marked_estimated()
    {
        var cost = Pricer.Price(new TokenCounts(input: 1_000_000), ServiceTier.Priority, T0, [Version(1, T0)]);

        Assert.True(cost.IsPriced);
        Assert.Equal(new Nanodollars(3_000_000_000L), cost.Amount);
        Assert.Equal(PricingConfidence.Estimated, cost.Confidence);
    }

    [Fact(DisplayName = "a tier the model prices is used as recorded, exactly")]
    public void a_tier_the_model_prices_is_used_as_recorded_exactly()
    {
        var priority = Version(2, T0, tier: ServiceTier.Priority,
                               rates: new TokenRates(input: new Nanodollars(6_000_000_000L)));
        var cost = Pricer.Price(new TokenCounts(input: 1_000_000), ServiceTier.Priority, T0,
                                [Version(1, T0), priority]);

        Assert.True(cost.IsPriced);
        Assert.Equal(2, cost.PricingVersionId);
        Assert.Equal(new Nanodollars(6_000_000_000L), cost.Amount);
        Assert.Equal(PricingConfidence.Exact, cost.Confidence);
    }

    [Fact(DisplayName = "an unstated tier prices at standard, marked estimated because it was guessed")]
    public void an_unstated_tier_prices_at_standard_marked_estimated_because_it_was_guessed()
    {
        var cost = Pricer.Price(new TokenCounts(input: 1_000_000), recorded: null, atSeconds: T0,
                                versions: [Version(1, T0)]);

        Assert.True(cost.IsPriced);
        Assert.Equal(PricingConfidence.Estimated, cost.Confidence);
    }

    [Fact(DisplayName = "the longest band the prompt exceeds wins, and the base band serves the rest")]
    public void the_longest_band_the_prompt_exceeds_wins_and_the_base_band_serves_the_rest()
    {
        var baseBand = Version(1, T0, rates: new TokenRates(input: new Nanodollars(3_000_000_000L)));
        var longBand = Version(2, T0, band: 272_000,
                               rates: new TokenRates(input: new Nanodollars(6_000_000_000L)));
        var versions = new[] { baseBand, longBand };

        // The prompt is input plus cache reads plus cache writes, so a mostly
        // cached prompt is a long prompt too.
        var atBand = Pricer.Price(new TokenCounts(input: 272_001), ServiceTier.Standard, T0, versions);
        var exactlyBelow = Pricer.Price(new TokenCounts(input: 272_000), ServiceTier.Standard, T0, versions);
        var cachedPrompt = Pricer.Price(new TokenCounts(input: 1, cachedInput: 272_000), ServiceTier.Standard,
                                        T0, versions);

        Assert.Equal(2, atBand.PricingVersionId);
        Assert.Equal(new Nanodollars(272_001L * 6_000_000_000L / 1_000_000), atBand.Amount);
        Assert.Equal(1, exactlyBelow.PricingVersionId);
        Assert.Equal(2, cachedPrompt.PricingVersionId);
    }

    [Fact(DisplayName = "a user's price outranks a newer price from another source on the same band")]
    public void a_user_s_price_outranks_a_newer_price_from_another_source_on_the_same_band()
    {
        var userPrice = Version(1, T0, source: PricingVersion.UserSource,
                                rates: new TokenRates(input: new Nanodollars(1_000_000_000L)));
        var newer = Version(2, T1, source: "litellm",
                             rates: new TokenRates(input: new Nanodollars(9_000_000_000L)));

        var cost = Pricer.Price(new TokenCounts(input: 1_000_000), ServiceTier.Standard, T1, [userPrice, newer]);

        Assert.Equal(1, cost.PricingVersionId);
        Assert.Equal(new Nanodollars(1_000_000_000L), cost.Amount);
    }

    [Fact(DisplayName = "a cache component without its own rate is costed as input and marked estimated")]
    public void a_cache_component_without_its_own_rate_is_costed_as_input_and_marked_estimated()
    {
        var rates = new TokenRates(input: new Nanodollars(3_000_000_000L), output: new Nanodollars(15_000_000_000L));
        var cost = Pricer.Price(new TokenCounts(input: 1_000_000, cachedInput: 500_000),
                                ServiceTier.Standard, T0, [Version(1, T0, rates: rates)]);

        // Cached read at the input rate: $1.50, and the guess shows in the confidence.
        Assert.True(cost.IsPriced);
        Assert.Equal(new Nanodollars(4_500_000_000L), cost.Amount);
        Assert.Equal(PricingConfidence.Estimated, cost.Confidence);
    }

    [Fact(DisplayName = "a price missing the output rate gives no cost rather than an understated one")]
    public void a_price_missing_the_output_rate_gives_no_cost_rather_than_an_understated_one()
    {
        var rates = new TokenRates(input: new Nanodollars(3_000_000_000L));
        var cost = Pricer.Price(new TokenCounts(input: 1_000_000, output: 1_000_000), ServiceTier.Standard, T0,
                                [Version(1, T0, rates: rates)]);

        Assert.False(cost.IsPriced);
        Assert.Equal(UnpricedReason.NoPricingVersion, cost.Reason);
    }

    [Fact(DisplayName = "reasoning is never priced separately, because both providers count it in output")]
    public void reasoning_is_never_priced_separately_because_both_providers_count_it_in_output()
    {
        var cost = Pricer.Price(new TokenCounts(input: 1_000_000, reasoning: 5_000_000),
                                ServiceTier.Standard, T0, [Version(1, T0)]);

        Assert.True(cost.IsPriced);
        Assert.Equal(new Nanodollars(3_000_000_000L), cost.Amount);
        Assert.Equal(PricingConfidence.Exact, cost.Confidence);
    }

    [Fact(DisplayName = "the cache-write split is priced per duration")]
    public void the_cache_write_split_is_priced_per_duration()
    {
        var cost = Pricer.Price(new TokenCounts(cacheWrite: 1_000_000, cacheWriteOneHour: 400_000),
                                ServiceTier.Standard, T0, [Version(1, T0)]);

        // 600k at $3.75 plus 400k at $6: $2.25 + $2.40.
        Assert.True(cost.IsPriced);
        Assert.Equal(new Nanodollars(4_650_000_000L), cost.Amount);
    }

    [Fact(DisplayName = "a cost that cannot be computed exactly is not approximated")]
    public void a_cost_that_cannot_be_computed_exactly_is_not_approximated()
    {
        var rates = new TokenRates(input: new Nanodollars(1_000_000_000_000_000L));
        var cost = Pricer.Price(new TokenCounts(input: 4_000_000_000_000_000_000L), ServiceTier.Standard, T0,
                                [Version(1, T0, rates: rates)]);

        Assert.False(cost.IsPriced);
        Assert.Equal(UnpricedReason.NoPricingVersion, cost.Reason);
    }

    [Fact(DisplayName = "cache savings are what caching cost less than plain input would have")]
    public void cache_savings_are_what_caching_cost_less_than_plain_input_would_have()
    {
        var savings = Pricer.CacheSavings(
            new TokenCounts(cachedInput: 500_000, cacheWrite: 200_000), StandardRates);

        // Reads save $2.70 per million less than input; writes cost $0.75 more.
        Assert.Equal(new Nanodollars(1_200_000_000L), savings);
    }

    [Fact(DisplayName = "an event that only writes cache saves a negative amount")]
    public void an_event_that_only_writes_cache_saves_a_negative_amount()
    {
        var savings = Pricer.CacheSavings(new TokenCounts(cacheWrite: 1_000_000), StandardRates);

        Assert.Equal(new Nanodollars(-750_000_000L), savings);
    }

    [Fact(DisplayName = "cache savings are unknown when a cache component has no rate of its own")]
    public void cache_savings_are_unknown_when_a_cache_component_has_no_rate_of_its_own()
    {
        var savings = Pricer.CacheSavings(new TokenCounts(cachedInput: 1_000_000),
                                          new TokenRates(input: new Nanodollars(3_000_000_000L)));

        Assert.Null(savings);
    }

    [Fact(DisplayName = "the recorded tier names map by provider, because two providers share a word")]
    public void the_recorded_tier_names_map_by_provider_because_two_providers_share_a_word()
    {
        Assert.Equal(ServiceTier.Standard, ServiceTierExtensions.FromRecorded(null, "codex"));
        Assert.Equal(ServiceTier.Standard, ServiceTierExtensions.FromRecorded("", "codex"));
        Assert.Equal(ServiceTier.Standard, ServiceTierExtensions.FromRecorded("default", "claude_code"));
        Assert.Equal(ServiceTier.Standard, ServiceTierExtensions.FromRecorded("AUTO", "codex"));
        Assert.Equal(ServiceTier.Priority, ServiceTierExtensions.FromRecorded("priority", "codex"));
        Assert.Equal(ServiceTier.Priority, ServiceTierExtensions.FromRecorded("fast", "codex"));
        Assert.Equal(ServiceTier.Fast, ServiceTierExtensions.FromRecorded("fast", "claude_code"));
        Assert.Equal(ServiceTier.Flex, ServiceTierExtensions.FromRecorded("flex", "codex"));
        Assert.Equal(ServiceTier.Ultrafast, ServiceTierExtensions.FromRecorded("ultrafast", "codex"));
        Assert.Null(ServiceTierExtensions.FromRecorded("batch", "codex"));
    }
}
