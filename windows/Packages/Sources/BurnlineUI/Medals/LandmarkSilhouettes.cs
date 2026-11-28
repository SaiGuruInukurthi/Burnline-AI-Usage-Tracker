//
//  LandmarkSilhouettes.cs
//  Burnline (Windows port)
//
//  Copyright (C) 2026 Challapalli Harshavardhan Reddy
//  Licensed under the GNU Affero General Public License v3. See LICENSE and NOTICE.
//

using System.Collections.Immutable;
using BurnlineCore.Models;

namespace BurnlineUI.Medals;

/// <summary>
/// Each landmark drawn as itself, in a unit square written y up as the Mac's
/// art is, then turned y down for drawing: the leaning tower with its
/// galleries, the statue with her torch, the pyramids, the Eiffel Tower's
/// legs and arch, the setbacks of the Empire State, Taipei 101's stacked
/// pagoda, the Shanghai Tower's twist, the Burj Khalifa's spire, Angel Falls
/// off its tepui, Table Mountain's plateau, Vesuvius's crater, Fuji's
/// snow-capped cone, the Matterhorn's horn, Kilimanjaro's glaciers, Everest
/// with its snow line, a rocket crossing into space and the station with its
/// solar wings.
/// </summary>
public static class LandmarkSilhouettes
{
    /// <summary>Width over height, so the art keeps its proportions in any
    /// frame.</summary>
    public static double Aspect(Silhouette silhouette) => silhouette switch
    {
        Silhouette.LeaningTower => 0.5,
        Silhouette.Statue => 0.46,
        Silhouette.Pyramid => 1.7,
        Silhouette.Needle => 0.42,
        Silhouette.BridgeTower => 0.9,
        Silhouette.Observatory => 2.2,
        Silhouette.HalfDome => 1.6,
        Silhouette.Airliner => 3,
        Silhouette.Concorde => 3.6,
        Silhouette.WeatherBalloon => 0.5,
        Silhouette.RecordBalloon => 0.42,
        Silhouette.Satellite => 1.5,
        Silhouette.Lattice => 0.62,
        Silhouette.SteppedTower => 0.42,
        Silhouette.Pagoda => 0.36,
        Silhouette.TwistedTower => 0.34,
        Silhouette.Spire => 0.3,
        Silhouette.Waterfall => 1.3,
        Silhouette.TableMountain => 2.6,
        Silhouette.Volcano => 2.2,
        Silhouette.Cone => 2.4,
        Silhouette.Horn => 1.25,
        Silhouette.SnowDome => 3.2,
        Silhouette.Mountain => 1.7,
        Silhouette.EdgeOfSpace => 0.46,
        Silhouette.Orbit => 1.8,
        _ => 1,
    };

    /// <summary>Where across its frame the landmark's highest point stands,
    /// 0 to 1.</summary>
    public static double Peak(Silhouette silhouette) => silhouette switch
    {
        Silhouette.Mountain => 0.56,
        Silhouette.Horn => 0.6,
        Silhouette.Volcano => 0.68,
        Silhouette.TableMountain => 0.55,
        Silhouette.SnowDome => 0.52,
        Silhouette.HalfDome => 0.6,
        _ => 0.5,
    };

    /// <summary>The whole drawing, in a unit square with y down.</summary>
    public static LandmarkDrawing Build(Silhouette silhouette)
    {
        var parts = Parts(silhouette);
        var (cutsFilled, cutsStroked) = Cuts(silhouette);
        var relief = ReliefOf(silhouette);
        var shear = silhouette == Silhouette.LeaningTower ? 0.14 : 0;

        static MedalPath Turn(MedalPath path, double shear) => path with
        {
            Verbs = path.Verbs.Select(verb => (PathVerb)(verb switch
            {
                MoveTo m => new MoveTo(m.X + shear * (m.Y - 0.5), 1 - m.Y),
                LineTo l => new LineTo(l.X + shear * (l.Y - 0.5), 1 - l.Y),
                QuadraticTo q => new QuadraticTo(q.ControlX + shear * (q.ControlY - 0.5), 1 - q.ControlY,
                                                 q.X + shear * (q.Y - 0.5), 1 - q.Y),
                CubicTo c => new CubicTo(c.Control1X + shear * (c.Control1Y - 0.5), 1 - c.Control1Y,
                                         c.Control2X + shear * (c.Control2Y - 0.5), 1 - c.Control2Y,
                                         c.X + shear * (c.Y - 0.5), 1 - c.Y),
                ClosePath => new ClosePath(),
                _ => verb,
            })).ToImmutableArray(),
        };

        static MedalPath? TurnOptional(MedalPath? path, double shear) =>
            path is null ? null : Turn(path, shear);

        return new LandmarkDrawing(
            Filled: [.. parts.Filled.Select(path => Turn(path, shear))],
            Stroked: [.. parts.Stroked.Select(entry => (Turn(entry.Path, shear), entry.LineWidth))],
            CutFilled: [.. cutsFilled.Select(path => Turn(path, shear))],
            CutStroked: [.. cutsStroked.Select(entry => (Turn(entry.Path, shear), entry.LineWidth))],
            Snow: TurnOptional(relief?.Snow, shear),
            Shade: TurnOptional(relief?.Shade, shear),
            Aspect: Aspect(silhouette),
            Peak: Peak(silhouette));
    }

    private sealed record Assembly(
        List<MedalPath> Filled, List<(MedalPath Path, double LineWidth)> Stroked)
    {
        public static Assembly New() => new([], []);
        public Assembly With(params MedalPath[] paths)
        {
            Filled.AddRange(paths);
            return this;
        }
        public Assembly Line(MedalPath path, double width)
        {
            Stroked.Add((path, width));
            return this;
        }
    }

    private static Assembly Parts(Silhouette silhouette)
    {
        var parts = Assembly.New();
        switch (silhouette)
        {
            case Silhouette.LeaningTower:
            {
                // A base, five arcaded galleries each with its ledge, the
                // belfry.
                parts.With(Centered(0.34, 0, 0.16));
                for (var gallery = 0; gallery < 5; gallery++)
                {
                    var low = 0.16 + gallery * 0.13;
                    parts.With(Centered(0.31, low, low + 0.13), Centered(0.39, low, low + 0.022));
                }
                parts.With(Centered(0.39, 0.81, 0.832), Centered(0.25, 0.81, 0.94),
                           Centered(0.3, 0.94, 0.96), MedalPath.Ellipse(0.5, 0.96, 0.09, 0.04));
                break;
            }
            case Silhouette.Statue:
                parts.With(
                    Box(0.14, 0, 0.86, 0.05),
                    Polygon((0.27, 0.05), (0.73, 0.05), (0.68, 0.38), (0.32, 0.38)),
                    Box(0.29, 0.38, 0.71, 0.41),
                    Polygon((0.38, 0.41), (0.62, 0.41), (0.58, 0.70), (0.42, 0.70)),
                    Box(0.32, 0.52, 0.4, 0.63),
                    MedalPath.Ellipse(0.5, 0.745, 0.065, 0.045),
                    Polygon((0.41, 0.77), (0.43, 0.83), (0.465, 0.785), (0.5, 0.845), (0.535, 0.785),
                            (0.57, 0.83), (0.59, 0.77)),
                    Polygon((0.55, 0.67), (0.6, 0.68), (0.665, 0.915), (0.625, 0.925)),
                    Box(0.6, 0.915, 0.69, 0.945),
                    MedalPath.Ellipse(0.645, 0.97, 0.035, 0.035));
                break;
            case Silhouette.Pyramid:
                parts.With(
                    Polygon((0, 0), (0.4, 1), (0.8, 0)),
                    Polygon((0.62, 0), (0.82, 0.52), (1, 0)));
                break;
            case Silhouette.Needle:
                // Three legs pinched at the waist, the column, the saucer,
                // the spire.
                parts.With(
                    Polygon((0.28, 0), (0.38, 0), (0.47, 0.45), (0.53, 0.45), (0.62, 0), (0.72, 0),
                            (0.55, 0.5), (0.45, 0.5)),
                    Polygon((0.45, 0.45), (0.55, 0.45), (0.535, 0.72), (0.465, 0.72)),
                    Polygon((0.06, 0.765), (0.28, 0.72), (0.72, 0.72), (0.94, 0.765), (0.8, 0.81),
                            (0.2, 0.81)),
                    Box(0.38, 0.81, 0.62, 0.86),
                    Polygon((0.3, 0.86), (0.7, 0.86), (0.6, 0.89), (0.4, 0.89)),
                    Centered(0.025, 0.89, 1));
                break;
            case Silhouette.BridgeTower:
                // One of the towers: two legs under portal beams, the deck,
                // and the main cables sweeping down either side.
                parts.With(
                    Polygon((0.38, 0), (0.45, 0), (0.445, 1), (0.405, 1)),
                    Polygon((0.55, 0), (0.62, 0), (0.595, 1), (0.555, 1)),
                    Box(0, 0.2, 1, 0.24));
                foreach (var y in new[] { 0.38, 0.6, 0.8, 0.95 })
                    parts.With(Box(0.42, y, 0.58, y + 0.04));
                parts
                    .Line(MedalPath.Of(new MoveTo(0.41, 0.99),
                                       new QuadraticTo(0.2, 0.3, 0, 0.3)), 0.014)
                    .Line(MedalPath.Of(new MoveTo(0.59, 0.99),
                                       new QuadraticTo(0.8, 0.3, 1, 0.3)), 0.014);
                break;
            case Silhouette.Lattice:
            {
                var tower = MedalPath.Of(
                    new MoveTo(0.04, 0),
                    new QuadraticTo(0.3, 0.16, 0.42, 0.58),
                    new LineTo(0.455, 0.87),
                    new LineTo(0.5, 1),
                    new LineTo(0.545, 0.87),
                    new LineTo(0.58, 0.58),
                    new QuadraticTo(0.7, 0.16, 0.96, 0),
                    new LineTo(0.75, 0),
                    // The great arch between the legs.
                    new QuadraticTo(0.5, 0.32, 0.25, 0),
                    new ClosePath());
                parts.With(tower, Box(0.17, 0.2, 0.83, 0.235), Box(0.37, 0.56, 0.63, 0.585),
                           Box(0.43, 0.86, 0.57, 0.875));
                break;
            }
            case Silhouette.SteppedTower:
                parts.With(
                    Box(0.1, 0, 0.9, 0.12), Centered(0.62, 0.12, 0.5), Centered(0.46, 0.5, 0.62),
                    Centered(0.34, 0.62, 0.7), Centered(0.24, 0.7, 0.76),
                    Polygon((0.39, 0.76), (0.61, 0.76), (0.55, 0.83), (0.45, 0.83)),
                    Centered(0.06, 0.83, 0.94), Centered(0.02, 0.94, 1));
                break;
            case Silhouette.Pagoda:
            {
                // Eight flared sections, each wider at its top, over a
                // tapered base.
                parts.With(Polygon((0.18, 0), (0.82, 0), (0.75, 0.2), (0.25, 0.2)));
                for (var section = 0; section < 8; section++)
                {
                    var low = 0.2 + section * 0.075;
                    var high = low + 0.075;
                    parts.With(Polygon((0.3, low), (0.7, low), (0.79, high), (0.21, high)));
                }
                parts.With(Centered(0.3, 0.8, 0.86), Centered(0.16, 0.86, 0.9),
                           Centered(0.035, 0.9, 1));
                break;
            }
            case Silhouette.TwistedTower:
                parts.With(MedalPath.Of(
                    new MoveTo(0.12, 0),
                    new CubicTo(0.16, 0.5, 0.26, 0.8, 0.34, 0.95),
                    new LineTo(0.66, 1),
                    new CubicTo(0.76, 0.72, 0.86, 0.4, 0.88, 0),
                    new ClosePath()));
                break;
            case Silhouette.Spire:
            {
                // Setbacks stepping in, alternately from each side, to the
                // spire.
                double[,] tiers =
                {
                    { 0.1, 0, 0.9, 0.06 }, { 0.16, 0.06, 0.84, 0.16 }, { 0.2, 0.16, 0.78, 0.26 },
                    { 0.26, 0.26, 0.74, 0.36 }, { 0.29, 0.36, 0.69, 0.46 }, { 0.34, 0.46, 0.65, 0.55 },
                    { 0.37, 0.55, 0.61, 0.63 }, { 0.41, 0.63, 0.58, 0.7 },
                };
                for (var i = 0; i < tiers.GetLength(0); i++)
                    parts.With(Box(tiers[i, 0], tiers[i, 1], tiers[i, 2], tiers[i, 3]));
                parts.With(Polygon((0.44, 0.7), (0.56, 0.7), (0.505, 1)));
                break;
            }
            case Silhouette.TableMountain:
                // The plateau, with Devil's Peak at its left shoulder.
                parts.With(Polygon((0, 0), (0.06, 0.2), (0.1, 0.42), (0.12, 0.6), (0.15, 0.86),
                                   (0.18, 0.8), (0.22, 0.9), (0.26, 0.97), (0.3, 1), (0.8, 0.995),
                                   (0.84, 0.95), (0.87, 0.78), (0.9, 0.56), (0.95, 0.28), (1, 0)));
                break;
            case Silhouette.Waterfall:
                // Auyán-tepui: sheer walls under a flat, ragged top.
                parts.With(Polygon((0, 0), (0.04, 0.18), (0.08, 0.4), (0.1, 0.7), (0.12, 0.9),
                                   (0.16, 0.97), (0.3, 1), (0.55, 0.985), (0.8, 1), (0.86, 0.96),
                                   (0.88, 0.86), (0.9, 0.6), (0.93, 0.36), (0.97, 0.16), (1, 0)));
                break;
            case Silhouette.Airliner:
                // In profile: fuselage, tail fin and tailplane, swept wing,
                // an engine.
                parts.With(
                    Polygon((0.03, 0.5), (0.08, 0.6), (0.86, 0.6), (0.95, 0.56), (0.99, 0.5),
                            (0.95, 0.44), (0.86, 0.4), (0.12, 0.4)),
                    Polygon((0.04, 0.58), (0.07, 1), (0.14, 1), (0.22, 0.58)),
                    Polygon((0.02, 0.52), (0.18, 0.5), (0.14, 0.46), (0.03, 0.47)),
                    Polygon((0.4, 0.45), (0.6, 0.45), (0.44, 0.22), (0.38, 0.22)),
                    MedalPath.RoundedRectangle(0.5, 0.3, 0.63, 0.41, 0.03));
                break;
            case Silhouette.Concorde:
                // In profile: the slender fuselage, the drooped needle nose,
                // the tall fin, the engines under the delta.
                parts.With(
                    Polygon((0.02, 0.5), (0.06, 0.56), (0.8, 0.57), (0.9, 0.54), (1, 0.44),
                            (0.9, 0.48), (0.8, 0.46), (0.06, 0.45)),
                    Polygon((0.03, 0.55), (0.1, 1), (0.16, 1), (0.24, 0.56)),
                    Polygon((0.14, 0.46), (0.6, 0.46), (0.22, 0.3), (0.14, 0.3)),
                    Box(0.2, 0.2, 0.44, 0.31));
                break;
            case Silhouette.WeatherBalloon:
                parts.With(
                    MedalPath.Ellipse(0.5, 0.74, 0.46, 0.23),
                    Polygon((0.46, 0.52), (0.54, 0.52), (0.52, 0.48), (0.48, 0.48)),
                    Centered(0.02, 0.1, 0.49),
                    Box(0.4, 0, 0.6, 0.1));
                break;
            case Silhouette.RecordBalloon:
                // A zero-pressure balloon at float: a tall teardrop of film.
                parts.With(
                    MedalPath.Of(
                        new MoveTo(0.5, 0.3),
                        new CubicTo(0.02, 0.5, 0, 0.98, 0.5, 1),
                        new CubicTo(1, 0.98, 0.98, 0.5, 0.5, 0.3),
                        new ClosePath()),
                    Centered(0.024, 0.08, 0.31),
                    Box(0.38, 0, 0.62, 0.08));
                break;
            case Silhouette.Satellite:
                // Sputnik 1: the polished sphere and its four trailing
                // antennas.
                parts.With(MedalPath.Ellipse(0.32, 0.62, 0.17, 0.255));
                foreach (var (x, y) in new[] { (1.0, 0.18), (0.96, 0.04), (0.88, 0.0), (0.98, 0.32) })
                    parts.Line(MedalPath.Of(new MoveTo(0.4, 0.56), new LineTo(x, y)), 0.018);
                break;
            case Silhouette.EdgeOfSpace:
            {
                // A rocket crossing into space.
                var nose = MedalPath.Of(
                    new MoveTo(0.36, 0.74),
                    new QuadraticTo(0.36, 0.93, 0.5, 1),
                    new QuadraticTo(0.64, 0.93, 0.64, 0.74),
                    new ClosePath());
                parts.With(
                    Box(0.36, 0.24, 0.64, 0.74), nose,
                    Polygon((0.36, 0.42), (0.12, 0.2), (0.12, 0.08), (0.36, 0.26)),
                    Polygon((0.64, 0.42), (0.88, 0.2), (0.88, 0.08), (0.64, 0.26)),
                    Box(0.42, 0.17, 0.58, 0.24),
                    Polygon((0.42, 0.15), (0.5, 0), (0.58, 0.15)));
                break;
            }
            case Silhouette.Orbit:
            {
                // The station: a long truss, four pairs of solar wings,
                // modules.
                parts.With(Box(0.03, 0.47, 0.97, 0.53), Box(0.41, 0.36, 0.59, 0.64),
                           Box(0.47, 0.18, 0.53, 0.36));
                foreach (var x in new[] { 0.11, 0.25, 0.75, 0.89 })
                    parts.With(Box(x - 0.05, 0.57, x + 0.05, 0.98), Box(x - 0.05, 0.02, x + 0.05, 0.43),
                               Box(x - 0.008, 0.43, x + 0.008, 0.57));
                break;
            }
            case Silhouette.Mountain:
            case Silhouette.Cone:
            case Silhouette.Horn:
            case Silhouette.SnowDome:
            case Silhouette.Volcano:
            case Silhouette.Observatory:
            case Silhouette.HalfDome:
                // The reliefs below: the outline plus its details.
                parts.With(ReliefShape(silhouette));
                break;
            default:
                parts.With(Box(0.2, 0, 0.8, 1));
                break;
        }
        return parts;
    }

    private static (List<MedalPath> Filled, List<(MedalPath Path, double LineWidth)> Stroked) Cuts(
        Silhouette silhouette)
    {
        var filled = new List<MedalPath>();
        var stroked = new List<(MedalPath, double)>();
        var relief = ReliefOf(silhouette);
        if (relief?.SnowEdge is { } edge)
        {
            stroked.Add((MedalPath.Polyline(edge), 0.022));
            if (relief.Ridge is { } ridge)
                stroked.Add((MedalPath.Polyline(ridge), 0.014));
            return (filled, stroked);
        }
        switch (silhouette)
        {
            case Silhouette.TwistedTower:
                stroked.Add((MedalPath.Of(
                    new MoveTo(0.7, 0),
                    new CubicTo(0.62, 0.4, 0.48, 0.7, 0.5, 0.97)), 0.05));
                break;
            case Silhouette.Waterfall:
                // The falls: a ribbon off the lip, widening into spray below.
                filled.Add(Polygon((0.455, 0.985), (0.475, 0.985), (0.48, 0.6), (0.5, 0.22),
                                   (0.53, 0.06), (0.41, 0.06), (0.44, 0.22), (0.452, 0.6)));
                break;
            case Silhouette.TableMountain:
                stroked.Add((MedalPath.Polyline(
                    new (double, double)[] { (0.27, 0.86), (0.4, 0.855), (0.55, 0.865), (0.7, 0.855), (0.83, 0.86) }),
                    0.012));
                break;
            case Silhouette.EdgeOfSpace:
                filled.Add(MedalPath.Ellipse(0.5, 0.58, 0.07, 0.07 * 0.46));
                break;
        }
        return (filled, stroked);
    }

    private sealed record ReliefData(
        MedalPath Outline, List<(double X, double Y)>? SnowTop, List<(double X, double Y)>? SnowEdge,
        List<(double X, double Y)>? Ridge, List<(double X, double Y)>? ShadePoints);

    private sealed record Relief(MedalPath Outline, MedalPath? Snow, MedalPath? Shade,
                                 List<(double X, double Y)>? SnowEdge, List<(double X, double Y)>? Ridge);

    private static MedalPath ReliefShape(Silhouette silhouette) => ReliefOf(silhouette)?.Outline
        ?? MedalPath.Polygon([]);

    private static Relief? ReliefOf(Silhouette silhouette)
    {
        var data = Data(silhouette);
        if (data is null)
            return null;
        MedalPath? snow = null;
        if (data.SnowTop is { } top && data.SnowEdge is { } edge)
            snow = Polygon([.. top, .. edge.AsEnumerable().Reverse()]);
        var shade = data.ShadePoints is { } shadePoints ? Polygon(shadePoints) : null;
        return new Relief(data.Outline, snow, shade, data.SnowEdge, data.Ridge);
    }

    private static ReliefData? Data(Silhouette silhouette) => silhouette switch
    {
        Silhouette.Mountain => Massif(),
        Silhouette.Cone => Fuji(),
        Silhouette.Horn => Matterhorn(),
        Silhouette.SnowDome => Kilimanjaro(),
        Silhouette.Volcano => Vesuvius(),
        Silhouette.Observatory => Washington(),
        Silhouette.HalfDome => HalfDome(),
        _ => null,
    };

    /// <summary>Everest from the south: Nuptse's shoulder on the left, the
    /// summit pyramid, the col and Lhotse to the right, falling to a broad
    /// base.</summary>
    private static ReliefData Massif()
    {
        (double, double)[] ridge =
        {
            (0.6, 0.91), (0.64, 0.84), (0.68, 0.8), (0.72, 0.74), (0.75, 0.77), (0.78, 0.8),
        };
        var outline = Polygon(
            new (double, double)[]
            {
                (0, 0), (0.06, 0.08), (0.12, 0.17), (0.17, 0.22), (0.22, 0.34), (0.27, 0.42),
                (0.31, 0.46), (0.35, 0.44), (0.4, 0.55), (0.45, 0.66), (0.49, 0.76), (0.53, 0.9),
                (0.56, 1),
            }
            .Concat(ridge)
            .Concat(new (double, double)[]
            {
                (0.82, 0.68), (0.86, 0.54), (0.9, 0.4), (0.94, 0.22), (0.97, 0.1), (1, 0),
            }));
        return new ReliefData(
            outline,
            SnowTop: [.. new (double, double)[] { (0.455, 0.675), (0.49, 0.76), (0.53, 0.9), (0.56, 1) },
                       .. ridge, (0.805, 0.72)],
            SnowEdge:
            [
                (0.455, 0.675), (0.48, 0.69), (0.51, 0.64), (0.55, 0.69), (0.58, 0.62), (0.62, 0.7),
                (0.66, 0.63), (0.7, 0.69), (0.74, 0.66), (0.77, 0.7), (0.805, 0.72),
            ],
            Ridge: [(0.56, 0.97), (0.585, 0.8), (0.6, 0.68)],
            ShadePoints:
            [
                (0.56, 1), .. ridge, (0.82, 0.68), (0.86, 0.54), (0.9, 0.4), (0.94, 0.22), (0.97, 0.1),
                (1, 0), (0.76, 0), (0.7, 0.3), (0.64, 0.55), (0.59, 0.78),
            ]);
    }

    /// <summary>Fuji: a near-perfect cone whose flanks steepen toward the
    /// crater, its snow reaching down in fingers.</summary>
    private static ReliefData Fuji()
    {
        static double Flank(double h) => 0.41 * (1 - Math.Pow(1 - h, 1.5));
        var heights = Enumerable.Range(0, 11).Select(i => i / 10.0).ToArray();
        (double, double)[] summit = { (0.45, 1), (0.5, 0.985), (0.55, 1) };
        const double snowLine = 0.64;
        var upper = heights.Where(h => h > snowLine).ToArray();
        var edge = Enumerable.Range(0, 11).Select(i =>
        {
            var x = Flank(snowLine) + (1 - 2 * Flank(snowLine)) * i / 10.0;
            var y = i is 0 or 10 ? snowLine : i % 2 == 0 ? 0.66 : 0.56;
            return (x, y);
        }).ToList();
        return new ReliefData(
            Polygon(heights.Select(h => (Flank(h), h))
                .Concat(summit)
                .Concat(heights.Reverse().Select(h => (1 - Flank(h), h)))),
            SnowTop:
            [
                (Flank(snowLine), snowLine), .. upper.Select(h => (Flank(h), h)), .. summit,
                .. upper.Reverse().Select(h => (1 - Flank(h), h)), (1 - Flank(snowLine), snowLine),
            ],
            SnowEdge: edge,
            Ridge: null,
            ShadePoints:
            [
                summit[^1], .. heights.Reverse().Select(h => (1 - Flank(h), h)), (0.62, 0),
            ]);
    }

    /// <summary>The Matterhorn: a crooked horn, its summit hooked toward the
    /// east.</summary>
    private static ReliefData Matterhorn()
    {
        (double, double)[] east = { (0.66, 0.97), (0.67, 0.9), (0.72, 0.76), (0.78, 0.62) };
        (double, double)[] below = { (0.82, 0.56), (0.87, 0.42), (0.93, 0.22), (1, 0) };
        return new ReliefData(
            Polygon(new (double, double)[]
            {
                (0, 0), (0.1, 0.1), (0.2, 0.22), (0.27, 0.3), (0.33, 0.34), (0.4, 0.48), (0.47, 0.64),
                (0.52, 0.78), (0.56, 0.9), (0.6, 1),
            }.Concat(east).Concat(below)),
            SnowTop:
            [
                (0.47, 0.64), (0.52, 0.78), (0.56, 0.9), (0.6, 1), .. east,
            ],
            SnowEdge:
            [
                (0.47, 0.64), (0.5, 0.6), (0.53, 0.66), (0.57, 0.56), (0.6, 0.64), (0.64, 0.55),
                (0.68, 0.63), (0.72, 0.57), (0.75, 0.63), (0.78, 0.62),
            ],
            Ridge: [(0.6, 0.98), (0.625, 0.8), (0.645, 0.62)],
            ShadePoints:
            [
                (0.6, 1), .. east, .. below, (0.74, 0), (0.68, 0.4), (0.63, 0.8),
            ]);
    }

    /// <summary>Kilimanjaro: Kibo's broad dome under its glaciers, Mawenzi's
    /// jagged peak on its eastern shoulder.</summary>
    private static ReliefData Kilimanjaro()
    {
        (double, double)[] crown =
        {
            (0.35, 0.84), (0.4, 0.93), (0.46, 0.98), (0.52, 1), (0.6, 0.99), (0.66, 0.95), (0.7, 0.88),
        };
        (double, double)[] east =
        {
            (0.74, 0.78), (0.78, 0.66), (0.81, 0.62), (0.84, 0.7), (0.86, 0.74), (0.88, 0.66),
            (0.92, 0.42), (0.96, 0.2), (1, 0),
        };
        return new ReliefData(
            Polygon(new (double, double)[]
            {
                (0, 0), (0.08, 0.14), (0.16, 0.32), (0.24, 0.52), (0.3, 0.7),
            }.Concat(crown).Concat(east)),
            SnowTop: [(0.33, 0.8), .. crown, (0.72, 0.83)],
            SnowEdge:
            [
                (0.33, 0.8), (0.37, 0.83), (0.4, 0.78), (0.44, 0.86), (0.48, 0.8), (0.52, 0.88),
                (0.56, 0.81), (0.6, 0.87), (0.64, 0.8), (0.68, 0.84), (0.72, 0.83),
            ],
            Ridge: null,
            ShadePoints: [.. crown.Skip(crown.Length - 4), .. east, (0.7, 0), (0.6, 0.5)]);
    }

    /// <summary>Vesuvius: the cone rising inside the old Somma ridge, its
    /// crater's rim highest on the east.</summary>
    private static ReliefData Vesuvius()
    {
        (double, double)[] east = { (0.68, 1), (0.74, 0.84), (0.82, 0.6), (0.9, 0.34), (1, 0) };
        return new ReliefData(
            Polygon(new (double, double)[]
            {
                (0, 0), (0.1, 0.24), (0.2, 0.5), (0.26, 0.64), (0.31, 0.71), (0.35, 0.72), (0.39, 0.66),
                (0.43, 0.6), (0.47, 0.68), (0.52, 0.84), (0.56, 0.96), (0.6, 0.92), (0.64, 0.92),
            }.Concat(east)),
            SnowTop: null,
            SnowEdge: null,
            Ridge: null,
            ShadePoints: [.. east, (0.78, 0), (0.7, 0.5), (0.66, 0.92)]);
    }

    /// <summary>Mount Washington: a broad, rounded summit with its weather
    /// observatory's tower and mast on top.</summary>
    private static ReliefData Washington()
    {
        (double, double)[] east = { (0.58, 0.82), (0.66, 0.72), (0.76, 0.52), (0.86, 0.3), (1, 0) };
        return new ReliefData(
            Polygon(new (double, double)[]
            {
                (0, 0), (0.1, 0.18), (0.2, 0.38), (0.3, 0.56), (0.38, 0.7), (0.44, 0.8), (0.5, 0.84),
            }.Concat(east)),
            SnowTop: null,
            SnowEdge: null,
            Ridge: null,
            ShadePoints: [(0.5, 0.84), .. east, (0.72, 0), (0.6, 0.5)]);
    }

    /// <summary>Half Dome: granite rounded on the west, sheared sheer on the
    /// east.</summary>
    private static ReliefData HalfDome()
    {
        (double, double)[] face =
        {
            (0.66, 0.98), (0.7, 0.95), (0.71, 0.6), (0.72, 0.3), (0.78, 0.12), (0.88, 0.05), (1, 0),
        };
        return new ReliefData(
            Polygon(new (double, double)[]
            {
                (0, 0), (0.08, 0.22), (0.16, 0.46), (0.24, 0.66), (0.32, 0.82), (0.42, 0.94),
                (0.52, 0.99), (0.6, 1),
            }.Concat(face)),
            SnowTop: null,
            SnowEdge: null,
            Ridge: null,
            ShadePoints: [.. face, (0.6, 0), (0.62, 0.5)]);
    }

    private static MedalPath Box(double x0, double y0, double x1, double y1) =>
        Polygon((x0, y0), (x1, y0), (x1, y1), (x0, y1));

    private static MedalPath Centered(double width, double y0, double y1, double centre = 0.5) =>
        Box(centre - width / 2, y0, centre + width / 2, y1);

    private static MedalPath Polygon(params (double X, double Y)[] points) => MedalPath.Polygon(points);

    private static MedalPath Polygon(IEnumerable<(double X, double Y)> points) => MedalPath.Polygon(points);
}
