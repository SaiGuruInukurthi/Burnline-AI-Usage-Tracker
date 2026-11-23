//
//  Landmark.cs
//  Burnline (Windows port)
//
//  Copyright (C) 2026 Challapalli Harshavardhan Reddy
//  Licensed under the GNU Affero General Public License v3. See LICENSE and NOTICE.
//

namespace BurnlineCore.Models;

/// <summary>
/// The paper stack the lifetime token count stands in for: printed pages
/// rising into landmarks. The Mac's <c>PaperStack</c>, conversions and all.
/// </summary>
public static class PaperStack
{
    /// <summary>Words per token, measured on ordinary prose.</summary>
    public const double TokensPerWord = 1.3;
    /// <summary>Words on a printed page.</summary>
    public const int WordsPerPage = 500;
    /// <summary>A sheet of paper stood on edge, in metres.</summary>
    public const double SheetMeters = 0.0001;

    /// <summary>How high the lifetime token count stacks, in metres.</summary>
    public static double Meters(long tokens) =>
        tokens / TokensPerWord / WordsPerPage * SheetMeters;

    /// <summary>The token count that stacks to <paramref name="meters"/>,
    /// rounded up: a landmark asks for a height, and a point below it does
    /// not count.</summary>
    public static long Tokens(double meters) =>
        (long)Math.Ceiling(meters * TokensPerWord * WordsPerPage / SheetMeters);
}

/// <summary>How the landmark is drawn. The names carry to the phase-5 art,
/// which maps each to its shape as the Mac's <c>LandmarkArt</c> does.</summary>
public enum Silhouette
{
    LeaningTower, Statue, Pyramid, Needle, BridgeTower, Lattice, SteppedTower,
    Pagoda, TwistedTower, Spire, Waterfall, TableMountain, Volcano, Observatory,
    HalfDome, Cone, Horn, SnowDome, Mountain, Airliner, Concorde, WeatherBalloon,
    RecordBalloon, EdgeOfSpace, Satellite, Orbit,
}

/// <summary>Which silhouettes fly at their height rather than standing
/// that tall.</summary>
public static class SilhouetteExtensions
{
    public static bool Flies(this Silhouette silhouette) => silhouette switch
    {
        Silhouette.Airliner or Silhouette.Concorde or Silhouette.WeatherBalloon
            or Silhouette.RecordBalloon or Silhouette.EdgeOfSpace
            or Silhouette.Satellite or Silhouette.Orbit => true,
        _ => false,
    };
}

/// <summary>A height worth naming, in metres of stacked paper. Shortest
/// first: the buildings, then the falls and the mountains up to Everest,
/// then what flies, out to orbit — each at most about twice the one
/// before, so every medal arrives on its own day.</summary>
public sealed record Landmark(string Id, string Name, double Meters, Silhouette Silhouette)
{
    /// <summary>The tokens that stack this high: the medal's threshold.</summary>
    public long Tokens => PaperStack.Tokens(Meters);

    public static readonly Landmark[] All =
    [
        new("pisa", "Tower of Pisa", 56, Silhouette.LeaningTower),
        new("liberty", "Statue of Liberty", 93, Silhouette.Statue),
        new("pyramid", "Great Pyramid", 139, Silhouette.Pyramid),
        new("needle", "Space Needle", 184, Silhouette.Needle),
        new("goldengate", "Golden Gate Bridge", 227, Silhouette.BridgeTower),
        new("eiffel", "Eiffel Tower", 330, Silhouette.Lattice),
        new("empire", "Empire State", 443, Silhouette.SteppedTower),
        new("taipei", "Taipei 101", 508, Silhouette.Pagoda),
        new("shanghai", "Shanghai Tower", 632, Silhouette.TwistedTower),
        new("burj", "Burj Khalifa", 828, Silhouette.Spire),
        new("angel", "Angel Falls", 979, Silhouette.Waterfall),
        new("table", "Table Mountain", 1_085, Silhouette.TableMountain),
        new("vesuvius", "Mount Vesuvius", 1_281, Silhouette.Volcano),
        new("washington", "Mount Washington", 1_917, Silhouette.Observatory),
        new("halfdome", "Half Dome", 2_696, Silhouette.HalfDome),
        new("fuji", "Mount Fuji", 3_776, Silhouette.Cone),
        new("matterhorn", "Matterhorn", 4_478, Silhouette.Horn),
        new("kilimanjaro", "Kilimanjaro", 5_895, Silhouette.SnowDome),
        new("everest", "Mount Everest", 8_849, Silhouette.Mountain),
        new("cruise", "Cruising Altitude", 10_700, Silhouette.Airliner),
        new("concorde", "Concorde", 18_300, Silhouette.Concorde),
        new("weatherballoon", "Weather Balloon", 30_000, Silhouette.WeatherBalloon),
        new("recordballoon", "Record Balloon", 53_000, Silhouette.RecordBalloon),
        new("karman", "Edge of Space", 100_000, Silhouette.EdgeOfSpace),
        new("sputnik", "Sputnik 1", 215_000, Silhouette.Satellite),
        new("iss", "Space Station", 408_000, Silhouette.Orbit),
    ];
}

/// <summary>
/// The stack's climb over every tracked day: its height as it grew, the day
/// it passed each landmark, and what is next. The Mac's <c>Climb</c>:
/// immutable, with <see cref="AsOf"/> answering how it stood at any
/// earlier instant.
/// </summary>
public sealed record Climb
{
    private const int DefaultMaximumPoints = 160;

    /// <summary>One point of the height curve: the day's start instant and
    /// the running total's height there.</summary>
    public sealed record Point(long AtSeconds, double Meters);

    public IReadOnlyList<Point> Points { get; }
    /// <summary>The height the stack stands at now, in metres.</summary>
    public double Meters { get; }
    /// <summary>When the stack first stood past each landmark, by its id.</summary>
    public IReadOnlyDictionary<string, long> Passed { get; }

    public Climb(IReadOnlyList<ActivityDay> days, int maximumPoints = DefaultMaximumPoints)
    {
        long total = 0;
        var heights = new List<Point>();
        var passed = new Dictionary<string, long>();
        var remaining = 0;
        foreach (var day in days)
        {
            total = total > long.MaxValue - day.Totals.Tokens.Processed
                ? long.MaxValue
                : total + day.Totals.Tokens.Processed;
            // The landmarks stand shortest first; each is passed the day
            // the stack first stood past it.
            while (remaining < Landmark.All.Length && total >= Landmark.All[remaining].Tokens)
            {
                passed[Landmark.All[remaining].Id] = day.Window.StartUtcSeconds;
                remaining += 1;
            }
            heights.Add(new Point(day.Window.StartUtcSeconds, PaperStack.Meters(total)));
        }

        // Thin the curve so a long history draws as cheaply as a short
        // one: the ends always kept.
        var stride = Math.Max(1, (int)Math.Ceiling(
            heights.Count / (double)Math.Max(2, maximumPoints)));
        var thinned = new List<Point>();
        for (var i = 0; i < heights.Count; i += stride)
            thinned.Add(heights[i]);
        if (heights.Count > 0 && thinned[^1] != heights[^1])
            thinned.Add(heights[^1]);

        Points = thinned;
        Meters = PaperStack.Meters(total);
        Passed = passed;
    }

    private Climb(IReadOnlyList<Point> points, double meters, IReadOnlyDictionary<string, long> passed)
    {
        Points = points;
        Meters = meters;
        Passed = passed;
    }

    /// <summary>The climb as it stood at <paramref name="at"/>: the days up
    /// to it, the height part way between the two days around it, and the
    /// landmarks passed by then. The Activity page's replay draws one each
    /// frame.</summary>
    public Climb AsOf(long at)
    {
        if (Points.Count == 0)
            return this;
        at = Math.Max(at, Points[0].AtSeconds);
        var before = 0;
        for (var i = 0; i < Points.Count; i++)
            if (Points[i].AtSeconds <= at)
                before = i;

        var height = Points[before].Meters;
        if (before + 1 < Points.Count)
        {
            var from = Points[before];
            var to = Points[before + 1];
            var share = (at - from.AtSeconds) / (double)(to.AtSeconds - from.AtSeconds);
            height = from.Meters + (to.Meters - from.Meters) * share;
        }

        var shown = new List<Point>();
        for (var i = 0; i <= before; i++)
            shown.Add(Points[i]);
        if (at > Points[before].AtSeconds)
            shown.Add(new Point(at, height));

        // By height, so a landmark the height has reached is always
        // passed, on its day or, between thinned points, at the latest now.
        var passedThen = new Dictionary<string, long>();
        foreach (var landmark in Landmark.All)
            if (landmark.Meters <= height && Passed.TryGetValue(landmark.Id, out var dayStart))
                passedThen[landmark.Id] = Math.Min(dayStart, at);
        return new Climb(shown, height, passedThen);
    }

    /// <summary>The next landmark up, null above them all.</summary>
    public Landmark? Next => Landmark.All.FirstOrDefault(landmark => landmark.Meters > Meters);

    /// <summary>The last landmark passed, null below the first.</summary>
    public Landmark? LastPassed
    {
        get
        {
            Landmark? last = null;
            foreach (var landmark in Landmark.All)
                if (landmark.Meters <= Meters)
                    last = landmark;
            return last;
        }
    }

    /// <summary>The metres climbed over the last <paramref name="days"/> of
    /// the climb and the days that span covers; null with under a week of
    /// history in it, or nothing climbed.</summary>
    public (double Meters, double Days)? Climbed(int days = 30)
    {
        if (Points.Count == 0)
            return null;
        var last = Points[^1];
        Point? from = null;
        for (var i = 0; i < Points.Count; i++)
            if (Points[i].AtSeconds >= last.AtSeconds - (long)days * 86_400)
            {
                from = Points[i];
                break;
            }
        if (from is null)
            return null;
        var elapsed = (last.AtSeconds - from.AtSeconds) / 86_400.0;
        var climbed = last.Meters - from.Meters;
        if (elapsed < 7 || climbed <= 0)
            return null;
        return (climbed, elapsed);
    }

    /// <summary>Metres a day over the last <paramref name="days"/> of the
    /// climb.</summary>
    public double? Pace(int days = 30) =>
        Climbed(days) is (var meters, var span) ? meters / span : null;

    /// <summary>When the stack would reach the next landmark at
    /// <paramref name="pace"/> metres a day, or null when there is no next
    /// landmark, no pace, or the arrival is beyond a hundred years.</summary>
    public long? Arrival(double pace)
    {
        var next = Next;
        if (next is null || Points.Count == 0 || pace <= 0)
            return null;
        var days = (next.Meters - Meters) / pace;
        if (days >= 36_500)
            return null;
        return Points[^1].AtSeconds + (long)(days * 86_400);
    }

    /// <summary>How far from the last landmark passed to the next, 0 to 1.</summary>
    public double TowardNext
    {
        get
        {
            var next = Next;
            if (next is null)
                return 1;
            var floor = LastPassed?.Meters ?? 0;
            return Math.Clamp((Meters - floor) / (next.Meters - floor), 0, 1);
        }
    }
}
