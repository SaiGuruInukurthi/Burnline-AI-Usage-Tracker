//
//  UsageTotalsTests.cs
//  Burnline (Windows port)
//
//  Copyright (C) 2026 Challapalli Harshavardhan Reddy
//  Licensed under the GNU Affero General Public License v3. See LICENSE and NOTICE.
//

using BurnlineCore.Money;
using BurnlineCore.Time;
using BurnlineCore.Usage;
using Xunit;

namespace BurnlineCoreTests.Usage;

public sealed class UsageTotalsTests
{
    private static UsageEvent Event(
        long timestamp, Nanodollars? cost,
        long input = 0, long cached = 0, long cacheWrite = 0, long output = 0) => new(
        Id: 0, ProviderKey: "claude_code", ProviderId: 1, ModelId: null, SessionId: null, ProjectId: null,
        TimestampUtcSeconds: timestamp, InputTokens: input, CachedInputTokens: cached,
        CacheWriteTokens: cacheWrite, CacheWrite1hTokens: 0, OutputTokens: output, ReasoningTokens: 0,
        ServiceTier: null, PricingVersionId: null, Cost: cost, PricingConfidence: null, CacheSavings: null,
        SourceFileId: 1, SourceEventId: "test", SourceSchemaVersion: null, SourceOffset: null);

    [Fact(DisplayName = "an unknown cost is counted beside the sum, never folded in as zero")]
    public void an_unknown_cost_is_counted_beside_the_sum()
    {
        var totals = UsageTotals.Sum(new[]
        {
            Event(100, new Nanodollars(1_000_000), input: 10, output: 20),
            Event(200, null, input: 30, output: 40),
        });

        Assert.Equal(new Nanodollars(1_000_000), totals.Cost);
        Assert.Equal(2, totals.Events);
        Assert.Equal(1, totals.PricedEvents);
        Assert.Equal(1, totals.UnpricedEvents);
        Assert.Equal(40, totals.InputTokens);
        Assert.Equal(60, totals.OutputTokens);
    }

    [Fact(DisplayName = "a set with no prices costs zero and says how much it does not know")]
    public void a_set_with_no_prices_costs_zero_and_says_so()
    {
        var totals = UsageTotals.Sum(new[] { Event(100, null), Event(200, null) });

        Assert.Equal(Nanodollars.Zero, totals.Cost);
        Assert.Equal(0, totals.PricedEvents);
        Assert.Equal(2, totals.UnpricedEvents);
    }

    [Fact(DisplayName = "a total that overflows is an error, never a wrapped figure")]
    public void a_total_that_overflows_is_an_error()
    {
        var huge = new Nanodollars[] { new(long.MaxValue), new(1) };

        Assert.Throws<OverflowException>(() => UsageTotals.Sum(
            huge.Select(cost => Event(100, cost))));
    }

    [Fact(DisplayName = "events group into local days, and a day with none is absent, not zero")]
    public void events_group_into_local_days_and_empty_days_are_absent()
    {
        var calendar = new LocalCalendar(TestZones.Eastern());
        var events = new[]
        {
            // Two events late on 31 October, one on the 25-hour day, and
            // one two days later: 2 November appears, 3 November never does.
            Event(TestZones.Unix(2026, 10, 31, 20, 0, TimeSpan.FromHours(-4)), new Nanodollars(100), input: 7),
            Event(TestZones.Unix(2026, 10, 31, 21, 0, TimeSpan.FromHours(-4)), new Nanodollars(200), input: 3),
            Event(TestZones.Unix(2026, 11, 1, 1, 30, TimeSpan.FromHours(-4)), new Nanodollars(300), input: 5),
            Event(TestZones.Unix(2026, 11, 2, 9, 0, TimeSpan.FromHours(-5)), new Nanodollars(400), input: 11),
        };

        var days = UsageFigures.ByLocalDay(events, calendar);

        Assert.Equal(3, days.Count);
        Assert.Equal(new DateOnly(2026, 10, 31), days[0].Day.Date);
        Assert.Equal(new Nanodollars(300), days[0].Totals.Cost);
        Assert.Equal(10, days[0].Totals.InputTokens);
        Assert.Equal(new DateOnly(2026, 11, 1), days[1].Day.Date);
        Assert.Equal(25 * 60 * 60, days[1].Day.LengthSeconds);
        Assert.Equal(new Nanodollars(300), days[1].Totals.Cost);
        Assert.Equal(new DateOnly(2026, 11, 2), days[2].Day.Date);
        Assert.Equal(11, days[2].Totals.InputTokens);
    }

    [Fact(DisplayName = "events out of timestamp order are refused rather than grouped wrongly")]
    public void events_out_of_timestamp_order_are_refused()
    {
        var calendar = new LocalCalendar(TimeZoneInfo.Utc);
        var events = new[]
        {
            Event(200, new Nanodollars(1)),
            Event(100, new Nanodollars(1)),
        };

        Assert.Throws<ArgumentException>(() => UsageFigures.ByLocalDay(events, calendar));
    }
}
