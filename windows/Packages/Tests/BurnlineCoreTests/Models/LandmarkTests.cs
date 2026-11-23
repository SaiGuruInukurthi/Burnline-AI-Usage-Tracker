//
//  LandmarkTests.cs
//  Burnline (Windows port)
//
//  Copyright (C) 2026 Challapalli Harshavardhan Reddy
//  Licensed under the GNU Affero General Public License v3. See LICENSE and NOTICE.
//

using BurnlineCore.Money;
using BurnlineCore.Models;
using BurnlineCore.Time;
using BurnlineCore.Usage;
using Xunit;

namespace BurnlineCoreTests.Models;

public sealed class LandmarkTests
{
    private static readonly long Base = new DateTimeOffset(2026, 6, 1, 0, 0, 0, TimeSpan.Zero)
        .ToUnixTimeSeconds();

    private static ActivityDay Day(int index, long processed)
    {
        var start = Base + (long)index * 86_400;
        var day = new LocalDay(DateOnly.FromDateTime(DateTime.UnixEpoch.AddSeconds(start)), start, start + 86_400);
        var tokens = new TokenCounts(input: processed);
        return new ActivityDay(day, new TimeWindow(start, start + 86_400),
            new UsageTotals(processed > 0 ? 1 : 0, tokens, Nanodollars.Zero, 0, default),
            0, new Dictionary<string, UsageTotals>(), 0);
    }

    private static IReadOnlyList<ActivityDay> Days(params long[] processed) =>
        processed.Select((value, index) => Day(index, value)).ToList();

    [Fact(DisplayName = "A token count and a height round trip through the paper stack")]
    public void PaperStackRoundTrip()
    {
        Assert.Equal(56, PaperStack.Meters(PaperStack.Tokens(56)), 6);
        // 56 metres of paper: 56 × 6,500,000 tokens exactly.
        Assert.Equal(364_000_000, PaperStack.Tokens(56));
    }

    [Fact(DisplayName = "The roster climbs shortest first and tops out at orbit")]
    public void RosterClimbsShortestFirst()
    {
        Assert.Equal(26, Landmark.All.Length);
        Assert.Equal("pisa", Landmark.All[0].Id);
        Assert.Equal(56, Landmark.All[0].Meters, 6);
        Assert.Equal("iss", Landmark.All[^1].Id);
        Assert.Equal(408_000, Landmark.All[^1].Meters, 6);
        for (var i = 1; i < Landmark.All.Length; i++)
            Assert.True(Landmark.All[i].Meters > Landmark.All[i - 1].Meters,
                $"{Landmark.All[i].Id} should stand above {Landmark.All[i - 1].Id}");
        Assert.Equal(7, Landmark.All.Count(landmark => landmark.Silhouette.Flies()));
    }

    [Fact(DisplayName = "The climb passes a landmark the day the stack first stands past it")]
    public void PassingIsDatedToTheDay()
    {
        var climb = new Climb(Days(400_000_000, 100));

        Assert.Single(climb.Passed);
        Assert.True(climb.Passed.ContainsKey("pisa"));
        Assert.Equal(climb.Points[0].AtSeconds, climb.Passed["pisa"]);
        Assert.Equal("liberty", climb.Next?.Id);
    }

    [Fact(DisplayName = "A long history is thinned with both ends kept")]
    public void ThinningKeepsTheEnds()
    {
        var days = Enumerable.Range(0, 300).Select(i => Day(i, (long)i * 1_000_000)).ToList();
        var climb = new Climb(days);

        Assert.True(climb.Points.Count <= 161);
        Assert.Equal(days[0].Window.StartUtcSeconds, climb.Points[0].AtSeconds);
        Assert.Equal(days[^1].Window.StartUtcSeconds, climb.Points[^1].AtSeconds);
    }

    [Fact(DisplayName = "The climb as it stood at an instant interpolates and never unpasses")]
    public void AsOfInterpolates()
    {
        var climb = new Climb(Days(100_000_000, 500_000_000, 700_000_000));
        // Halfway between the second and third day: 92.3 m and 138.5 m
        // straddle no landmark, but both stand past Pisa's 56 m.
        var between = climb.Points[1].AtSeconds
                      + (climb.Points[2].AtSeconds - climb.Points[1].AtSeconds) / 2;
        var stood = climb.AsOf(between);

        Assert.Equal(3, stood.Points.Count);
        Assert.True(stood.Meters > climb.Points[1].Meters);
        Assert.True(stood.Meters < climb.Points[2].Meters);
        // Pisa passed on the second day; shown at the instant asked, the
        // stored day being earlier.
        Assert.Equal(climb.Points[1].AtSeconds, stood.Passed["pisa"]);
    }

    [Fact(DisplayName = "The recent climb needs a week and something climbed")]
    public void ClimbedNeedsAWeekAndSomethingClimbed()
    {
        Assert.Null(new Climb(Days(0, 0, 0, 0, 0, 0, 300_000_000)).Climbed());
        Assert.Null(new Climb(Days(400_000_000, 400_000_000, 400_000_000, 400_000_000,
            400_000_000, 400_000_000, 400_000_000)).Climbed(30));
        var rising = new Climb(Days(0, 0, 0, 0, 400_000_000, 500_000_000, 600_000_000,
            700_000_000));
        var climbed = rising.Climbed();
        Assert.NotNull(climbed);
        Assert.True(climbed.Value.Meters > 0);
        Assert.NotNull(rising.Pace());
    }

    [Fact(DisplayName = "The arrival is an instant, never beyond a hundred years")]
    public void ArrivalIsAnInstantWithinAHundredYears()
    {
        var climb = new Climb(Days(400_000_000, 400_000_000, 400_000_000, 400_000_000,
            400_000_000, 400_000_000, 400_000_000, 400_000_000));
        var pace = climb.Pace();
        Assert.NotNull(pace);
        var arrival = climb.Arrival(pace ?? 0);
        Assert.NotNull(arrival);
        Assert.True(arrival > climb.Points[^1].AtSeconds);

        var crawl = new Climb(Days(400_000_000, 0, 0, 0, 0, 0, 0, 0));
        // Half a metre a day takes some sixty-three thousand days to the
        // next landmark: beyond a century, so no arrival is promised.
        Assert.Null(crawl.Arrival(0.0005));
    }

    [Fact(DisplayName = "Toward next runs from the last landmark to the next")]
    public void TowardNextRunsBetweenLandmarks()
    {
        var climb = new Climb(Days(400_000_000));
        var toward = climb.TowardNext;
        Assert.True(toward > 0 && toward < 1);

        var past = new Climb(Days(3_000_000_000_000));
        Assert.Equal(1, past.TowardNext, 6);
    }
}
