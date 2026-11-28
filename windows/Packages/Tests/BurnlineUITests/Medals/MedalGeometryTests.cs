//
//  MedalGeometryTests.cs
//  Burnline (Windows port)
//
//  Copyright (C) 2026 Challapalli Harshavardhan Reddy
//  Licensed under the GNU Affero General Public License v3. See LICENSE and NOTICE.
//

using Xunit;
using BurnlineUI.Medals;

namespace BurnlineUITests.Medals;

public sealed class MedalGeometryTests
{
    [Fact(DisplayName = "A polygon is its corners, joined and closed")]
    public void A_polygon_is_its_corners_joined_and_closed()
    {
        var path = MedalPath.Polygon(new (double, double)[] { (0, 0), (1, 0), (1, 1) });

        // A move, a line to each further corner, and the close.
        Assert.Equal(4, path.Verbs.Length);
        Assert.Equal(new MoveTo(0, 0), path.Verbs[0]);
        Assert.Equal(new LineTo(1, 0), path.Verbs[1]);
        Assert.Equal(new LineTo(1, 1), path.Verbs[2]);
        Assert.IsType<ClosePath>(path.Verbs[3]);
    }

    [Fact(DisplayName = "An ellipse is four cubic quarters closed")]
    public void An_ellipse_is_four_cubic_quarters_closed()
    {
        var path = MedalPath.Ellipse(0.5, 0.5, 0.5, 0.5);

        Assert.Equal(6, path.Verbs.Length);
        Assert.Equal(new MoveTo(1.0, 0.5), path.Verbs[0]);
        Assert.Equal(4, path.Verbs.OfType<CubicTo>().Count());
        Assert.IsType<ClosePath>(path.Verbs[5]);
    }

    [Fact(DisplayName = "A regular polygon has a move and a rounded corner per side")]
    public void A_regular_polygon_has_a_move_and_a_rounded_corner_per_side()
    {
        var path = MedalPath.RegularPolygon(0.5, 0.5, 6, 0, 0.12);

        // Move plus a line and a quadratic per corner, then the close.
        Assert.Equal(13, path.Verbs.Length);
        var start = Assert.IsType<MoveTo>(path.Verbs[0]);
        // The first corner sits at the top; its rounding starts a tenth of
        // the radius down the edge toward the previous corner.
        Assert.Equal(0.448038475773, start.X, 10);
        Assert.Equal(0.03, start.Y, 10);
        Assert.Equal(6, path.Verbs.OfType<QuadraticTo>().Count());
    }

    [Fact(DisplayName = "A sharp star joins its alternating points straight")]
    public void A_sharp_star_joins_its_alternating_points_straight()
    {
        var path = MedalPath.Star(0.5, 0.5, 12, 0.8, smooth: false);

        // Twelve points, twenty-four vertices: a move, twenty-three lines
        // and the close.
        Assert.Equal(25, path.Verbs.Length);
        Assert.Empty(path.Verbs.OfType<QuadraticTo>());
    }

    [Fact(DisplayName = "A smooth star curves through the midpoints of its points")]
    public void A_smooth_star_curves_through_the_midpoints_of_its_points()
    {
        var path = MedalPath.Star(0.5, 0.5, 40, 0.955, smooth: true);

        // Forty points, eighty vertices: a move, eighty quadratics, a close.
        Assert.Equal(82, path.Verbs.Length);
        Assert.Equal(80, path.Verbs.OfType<QuadraticTo>().Count());
    }

    [Fact(DisplayName = "A rounded rectangle stays inside its box")]
    public void A_rounded_rectangle_stays_inside_its_box()
    {
        var path = MedalPath.RoundedRectangle(0.05, 0.05, 0.95, 0.95, 0.21);

        Assert.Equal(10, path.Verbs.Length);
        foreach (var (x, y) in Points(path))
        {
            Assert.InRange(x, 0.05 - 1e-9, 0.95 + 1e-9);
            Assert.InRange(y, 0.05 - 1e-9, 0.95 + 1e-9);
        }
    }

    [Fact(DisplayName = "The shield starts at the top's middle and closes")]
    public void The_shield_starts_at_the_tops_middle_and_closes()
    {
        var path = MedalPath.Shield();

        Assert.Equal(6, path.Verbs.Length);
        Assert.Equal(new MoveTo(0.5, 0), path.Verbs[0]);
        Assert.IsType<ClosePath>(path.Verbs[5]);
    }

    [Fact(DisplayName = "A point is taken from one point toward another, never past zero length")]
    public void A_point_is_taken_from_one_point_toward_another()
    {
        var point = MedalPath.Toward((0, 0), (1, 0), 0.25);

        Assert.Equal(0.25, point.X, 10);
        Assert.Equal(0, point.Y, 10);

        // Coincident points do not divide by zero.
        var same = MedalPath.Toward((0.5, 0.5), (0.5, 0.5), 0.25);
        Assert.Equal(0.5, same.X, 10);
    }

    private static IEnumerable<(double X, double Y)> Points(MedalPath path)
    {
        foreach (var verb in path.Verbs)
        {
            switch (verb)
            {
                case MoveTo m: yield return (m.X, m.Y); break;
                case LineTo l: yield return (l.X, l.Y); break;
                case QuadraticTo q: yield return (q.ControlX, q.ControlY); yield return (q.X, q.Y); break;
                case CubicTo c:
                    yield return (c.Control1X, c.Control1Y);
                    yield return (c.Control2X, c.Control2Y);
                    yield return (c.X, c.Y);
                    break;
            }
        }
    }
}
