//
//  LandmarkSilhouettesTests.cs
//  Burnline (Windows port)
//
//  Copyright (C) 2026 Challapalli Harshavardhan Reddy
//  Licensed under the GNU Affero General Public License v3. See LICENSE and NOTICE.
//

using Xunit;
using BurnlineCore.Models;
using BurnlineUI.Medals;

namespace BurnlineUITests.Medals;

public sealed class LandmarkSilhouettesTests
{
    [Fact(DisplayName = "Every landmark draws something, in its own proportions")]
    public void Every_landmark_draws_something()
    {
        foreach (var silhouette in Enum.GetValues<Silhouette>())
        {
            var drawing = LandmarkSilhouettes.Build(silhouette);

            Assert.True(drawing.Filled.Count > 0 || drawing.Stroked.Count > 0,
                $"{silhouette} drew nothing");
            Assert.True(drawing.Aspect > 0, $"{silhouette} has no aspect");
            Assert.InRange(drawing.Peak, 0.0, 1.0);
        }
    }

    [Theory(DisplayName = "The proportions are the Mac's")]
    [InlineData(Silhouette.Pyramid, 1.7)]
    [InlineData(Silhouette.Spire, 0.3)]
    [InlineData(Silhouette.Orbit, 1.8)]
    [InlineData(Silhouette.HalfDome, 1.6)]
    [InlineData(Silhouette.Waterfall, 1.3)]
    public void The_proportions_are_the_Macs(Silhouette silhouette, double aspect) =>
        Assert.Equal(aspect, LandmarkSilhouettes.Aspect(silhouette), 10);

    [Theory(DisplayName = "The peaks are the Mac's, centred unless the art is not")]
    [InlineData(Silhouette.Volcano, 0.68)]
    [InlineData(Silhouette.Horn, 0.6)]
    [InlineData(Silhouette.Pyramid, 0.5)]
    public void The_peaks_are_the_Macs(Silhouette silhouette, double peak) =>
        Assert.Equal(peak, LandmarkSilhouettes.Peak(silhouette), 10);

    [Fact(DisplayName = "The art is turned y down: the pyramid's first apex reaches the top")]
    public void The_art_is_turned_y_down()
    {
        var drawing = LandmarkSilhouettes.Build(Silhouette.Pyramid);

        var outline = drawing.Filled[0];
        var apex = Assert.IsType<LineTo>(outline.Verbs[1]);
        Assert.Equal(0.4, apex.X, 10);
        Assert.Equal(0.0, apex.Y, 10);
    }

    [Fact(DisplayName = "The leaning tower leans the Mac's amount")]
    public void The_leaning_tower_leans()
    {
        var drawing = LandmarkSilhouettes.Build(Silhouette.LeaningTower);

        // The belfry's dome sits at the tower's top middle; the shear moves it
        // right by 0.14 of its height above the middle.
        var dome = drawing.Filled[^1];
        var start = Assert.IsType<MoveTo>(dome.Verbs[0]);
        Assert.Equal(0.59 + 0.14 * (0.96 - 0.5), start.X, 10);
        Assert.Equal(1 - 0.96, start.Y, 10);
    }

    [Fact(DisplayName = "The bridge's cables are strokes, not areas")]
    public void The_bridges_cables_are_strokes()
    {
        var drawing = LandmarkSilhouettes.Build(Silhouette.BridgeTower);

        Assert.Equal(2, drawing.Stroked.Count);
        Assert.All(drawing.Stroked, entry => Assert.Equal(0.014, entry.LineWidth, 10));
    }

    [Fact(DisplayName = "Sputnik's antennas are its four trailing strokes")]
    public void Sputniks_antennas_are_strokes()
    {
        var drawing = LandmarkSilhouettes.Build(Silhouette.Satellite);

        Assert.Equal(4, drawing.Stroked.Count);
        Assert.All(drawing.Stroked, entry => Assert.Equal(0.018, entry.LineWidth, 10));
    }

    [Fact(DisplayName = "A mountain draws its snowfield and its shaded face, and is carved")]
    public void A_mountain_draws_its_snow_and_shade()
    {
        var everest = LandmarkSilhouettes.Build(Silhouette.Mountain);

        Assert.NotNull(everest.Snow);
        Assert.NotNull(everest.Shade);
        // The snow line and the ridge are cut out of the outline.
        Assert.Equal(2, everest.CutStroked.Count);
        Assert.Equal(0.022, everest.CutStroked[0].LineWidth, 10);
        Assert.Equal(0.014, everest.CutStroked[1].LineWidth, 10);
    }

    [Fact(DisplayName = "A volcano has no snow line, so nothing is carved out of it")]
    public void A_volcano_has_no_snow_line()
    {
        var vesuvius = LandmarkSilhouettes.Build(Silhouette.Volcano);

        Assert.Null(vesuvius.Snow);
        Assert.NotNull(vesuvius.Shade);
        Assert.Empty(vesuvius.CutStroked);
        Assert.Empty(vesuvius.CutFilled);
    }

    [Fact(DisplayName = "The falls pour as a cut ribbon, and Table Mountain's cliff band is cut")]
    public void The_falls_and_the_cliff_band_are_cut()
    {
        Assert.Single(LandmarkSilhouettes.Build(Silhouette.Waterfall).CutFilled);
        Assert.Single(LandmarkSilhouettes.Build(Silhouette.TableMountain).CutStroked);
        Assert.Single(LandmarkSilhouettes.Build(Silhouette.EdgeOfSpace).CutFilled);
    }

    [Fact(DisplayName = "The station is a truss and four pairs of wings")]
    public void The_station_is_a_truss_and_four_pairs_of_wings()
    {
        var station = LandmarkSilhouettes.Build(Silhouette.Orbit);

        // Three modules plus, per wing pair, two wings and their arm.
        Assert.Equal(15, station.Filled.Count);
    }
}
