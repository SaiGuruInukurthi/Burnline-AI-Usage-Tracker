//
//  MedalGeometry.cs
//  Burnline (Windows port)
//
//  Copyright (C) 2026 Challapalli Harshavardhan Reddy
//  Licensed under the GNU Affero General Public License v3. See LICENSE and NOTICE.
//

using System.Collections.Immutable;

namespace BurnlineUI.Medals;

/// <summary>
/// One step of a path, in unit coordinates: a point to start at, a line or
/// curve to reach the next, or the close of a subpath. Kept as data so the
/// shapes can be tested without a graphics device and drawn by whatever
/// renders them.
/// </summary>
public abstract record PathVerb;

public sealed record MoveTo(double X, double Y) : PathVerb;

public sealed record LineTo(double X, double Y) : PathVerb;

public sealed record QuadraticTo(double ControlX, double ControlY, double X, double Y) : PathVerb;

public sealed record CubicTo(double Control1X, double Control1Y, double Control2X, double Control2Y,
                             double X, double Y) : PathVerb;

public sealed record ClosePath : PathVerb;

/// <summary>A path of figures, in a unit square: 0 to 1 across, y down.</summary>
public sealed record MedalPath(ImmutableArray<PathVerb> Verbs)
{
    public static MedalPath Of(params PathVerb[] verbs) => new([.. verbs]);

    public static MedalPath Polygon(IEnumerable<(double X, double Y)> points)
    {
        var list = points.ToList();
        var verbs = ImmutableArray.CreateBuilder<PathVerb>(list.Count + 2);
        if (list.Count == 0)
            return new MedalPath([]);
        verbs.Add(new MoveTo(list[0].X, list[0].Y));
        for (var i = 1; i < list.Count; i++)
            verbs.Add(new LineTo(list[i].X, list[i].Y));
        verbs.Add(new ClosePath());
        return new MedalPath(verbs.ToImmutable());
    }

    public static MedalPath Ellipse(double centreX, double centreY, double radiusX, double radiusY)
    {
        // Four cubic quarters, the standard circle approximation.
        const double k = 0.552_284_749_830_793_4;
        var kx = radiusX * k;
        var ky = radiusY * k;
        return Of(
            new MoveTo(centreX + radiusX, centreY),
            new CubicTo(centreX + radiusX, centreY + ky, centreX + kx, centreY + radiusY,
                        centreX, centreY + radiusY),
            new CubicTo(centreX - kx, centreY + radiusY, centreX - radiusX, centreY + ky,
                        centreX - radiusX, centreY),
            new CubicTo(centreX - radiusX, centreY - ky, centreX - kx, centreY - radiusY,
                        centreX, centreY - radiusY),
            new CubicTo(centreX + kx, centreY - radiusY, centreX + radiusX, centreY - ky,
                        centreX + radiusX, centreY),
            new ClosePath());
    }

    /// <summary>A regular polygon centred at (c, c) with radius r, its first
    /// corner at the top, its corners rounded by <paramref name="rounding"/>
    /// of the radius.</summary>
    public static MedalPath RegularPolygon(double centre, double radius, int sides, double rotation,
                                           double rounding)
    {
        var points = new List<(double X, double Y)>(sides);
        for (var i = 0; i < sides; i++)
        {
            var angle = rotation - Math.PI / 2 + i * 2 * Math.PI / sides;
            points.Add((centre + radius * Math.Cos(angle), centre + radius * Math.Sin(angle)));
        }
        var corner = radius * rounding;
        var verbs = ImmutableArray.CreateBuilder<PathVerb>();
        for (var i = 0; i < sides; i++)
        {
            var previous = points[(i + sides - 1) % sides];
            var current = points[i];
            var next = points[(i + 1) % sides];
            var start = Toward(current, previous, corner);
            var end = Toward(current, next, corner);
            verbs.Add(i == 0 ? new MoveTo(start.X, start.Y) : new LineTo(start.X, start.Y));
            verbs.Add(new QuadraticTo(current.X, current.Y, end.X, end.Y));
        }
        verbs.Add(new ClosePath());
        return new MedalPath(verbs.ToImmutable());
    }

    /// <summary>Points alternating between r and inner×r, smoothed through
    /// their midpoints with each point as a control, or joined straight.</summary>
    public static MedalPath Star(double centre, double radius, int points, double inner, bool smooth)
    {
        var count = points * 2;
        var vertices = new List<(double X, double Y)>(count);
        for (var i = 0; i < count; i++)
        {
            var angle = -Math.PI / 2 + i * Math.PI / points;
            var r = i % 2 == 0 ? radius : radius * inner;
            vertices.Add((centre + r * Math.Cos(angle), centre + r * Math.Sin(angle)));
        }
        var verbs = ImmutableArray.CreateBuilder<PathVerb>();
        if (smooth)
        {
            static (double X, double Y) Mid((double X, double Y) a, (double X, double Y) b) =>
                ((a.X + b.X) / 2, (a.Y + b.Y) / 2);
            var first = Mid(vertices[count - 1], vertices[0]);
            verbs.Add(new MoveTo(first.X, first.Y));
            for (var i = 0; i < count; i++)
            {
                var end = Mid(vertices[i], vertices[(i + 1) % count]);
                verbs.Add(new QuadraticTo(vertices[i].X, vertices[i].Y, end.X, end.Y));
            }
        }
        else
        {
            verbs.Add(new MoveTo(vertices[0].X, vertices[0].Y));
            foreach (var vertex in vertices.Skip(1))
                verbs.Add(new LineTo(vertex.X, vertex.Y));
        }
        verbs.Add(new ClosePath());
        return new MedalPath(verbs.ToImmutable());
    }

    /// <summary>A rectangle with rounded corners filling the unit square
    /// (minimum, maximum) box.</summary>
    public static MedalPath RoundedRectangle(double left, double top, double right, double bottom,
                                             double corner)
    {
        const double k = 0.552_284_749_830_793_4;
        var c = corner * k;
        return Of(
            new MoveTo(left + corner, top),
            new LineTo(right - corner, top),
            new CubicTo(right - corner + c, top, right, top + corner - c, right, top + corner),
            new LineTo(right, bottom - corner),
            new CubicTo(right, bottom - corner + c, right - corner + c, bottom, right - corner, bottom),
            new LineTo(left + corner, bottom),
            new CubicTo(left + corner - c, bottom, left, bottom - corner + c, left, bottom - corner),
            new LineTo(left, top + corner),
            new CubicTo(left, top + corner - c, left + corner - c, top, left + corner, top),
            new ClosePath());
    }

    /// <summary>A shield: a crest narrowing to a point, as the Mac draws it.
    /// </summary>
    public static MedalPath Shield()
    {
        return Of(
            new MoveTo(0.5, 0),
            new CubicTo(0.66, 0.08, 0.82, 0.12, 0.95, 0.14),
            new CubicTo(0.98, 0.58, 0.8, 0.84, 0.5, 1),
            new CubicTo(0.2, 0.84, 0.02, 0.58, 0.05, 0.14),
            new CubicTo(0.18, 0.12, 0.34, 0.08, 0.5, 0),
            new ClosePath());
    }

    /// <summary>An open polyline from the points, for a shape the renderer
    /// strokes into a filled outline.</summary>
    public static MedalPath Polyline(IEnumerable<(double X, double Y)> points)
    {
        var list = points.ToList();
        var verbs = ImmutableArray.CreateBuilder<PathVerb>(list.Count);
        if (list.Count == 0)
            return new MedalPath([]);
        verbs.Add(new MoveTo(list[0].X, list[0].Y));
        foreach (var point in list.Skip(1))
            verbs.Add(new LineTo(point.X, point.Y));
        return new MedalPath(verbs.ToImmutable());
    }

    public static (double X, double Y) Toward((double X, double Y) from, (double X, double Y) to,
                                              double distance)
    {
        var dx = to.X - from.X;
        var dy = to.Y - from.Y;
        var length = Math.Max(Math.Sqrt(dx * dx + dy * dy), 0.001);
        return (from.X + dx / length * distance, from.Y + dy / length * distance);
    }
}

/// <summary>
/// A landmark's art: parts the renderer unions into one outline, some of
/// them lines to stroke rather than areas to fill, details cut out of the
/// outline, and a relief's snowfield and shaded face.
/// </summary>
public sealed record LandmarkDrawing(
    IReadOnlyList<MedalPath> Filled,
    IReadOnlyList<(MedalPath Path, double LineWidth)> Stroked,
    IReadOnlyList<MedalPath> CutFilled,
    IReadOnlyList<(MedalPath Path, double LineWidth)> CutStroked,
    MedalPath? Snow,
    MedalPath? Shade,
    double Aspect,
    double Peak);
