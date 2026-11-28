//
//  MedalForm.cs
//  Burnline (Windows port)
//
//  Copyright (C) 2026 Challapalli Harshavardhan Reddy
//  Licensed under the GNU Affero General Public License v3. See LICENSE and NOTICE.
//

using BurnlineCore.Models;

namespace BurnlineUI.Medals;

/// <summary>
/// A medal's outline, one per shelf, so a medal's shape says what it is for
/// before its face is read.
/// </summary>
public enum MedalForm
{
    /// <summary>A ridged coin: Volume.</summary>
    Coin,
    /// <summary>A rounded square, like a plaque on a building: Landmarks.</summary>
    Plaque,
    /// <summary>A crest narrowing to a point: Streaks.</summary>
    Shield,
    /// <summary>Six sides: Efficiency.</summary>
    Hexagon,
    /// <summary>Eight sides: Pacing.</summary>
    Octagon,
    /// <summary>A square on its point: Sessions.</summary>
    Diamond,
    /// <summary>Eight soft points: Explorer.</summary>
    Rosette,
    /// <summary>A smooth coin: the repeatable awards.</summary>
    Disc,
    /// <summary>A seal with scalloped edges: Monthly Challenges.</summary>
    Seal,
    /// <summary>Twelve sharp rays: Limited Edition.</summary>
    Sunburst,
}

public static class MedalForms
{
    public static MedalForm From(AchievementCategory category) => category switch
    {
        AchievementCategory.Volume => MedalForm.Coin,
        AchievementCategory.Landmarks => MedalForm.Plaque,
        AchievementCategory.Streaks => MedalForm.Shield,
        AchievementCategory.Efficiency => MedalForm.Hexagon,
        AchievementCategory.Pacing => MedalForm.Octagon,
        AchievementCategory.Sessions => MedalForm.Diamond,
        AchievementCategory.Explorer => MedalForm.Rosette,
        AchievementCategory.Repeatable => MedalForm.Disc,
        AchievementCategory.Monthly => MedalForm.Seal,
        AchievementCategory.Limited => MedalForm.Sunburst,
        _ => MedalForm.Coin,
    };

    /// <summary>The outline, filling a unit square with y down.</summary>
    public static IReadOnlyList<MedalPath> Outline(MedalForm form) => form switch
    {
        MedalForm.Coin => [MedalPath.Star(0.5, 0.5, 40, 0.955, true)],
        MedalForm.Disc => [MedalPath.Ellipse(0.5, 0.5, 0.5, 0.5)],
        MedalForm.Hexagon => [MedalPath.RegularPolygon(0.5, 0.5, 6, 0, 0.12)],
        MedalForm.Octagon => [MedalPath.RegularPolygon(0.5, 0.5, 8, Math.PI / 8, 0.1)],
        MedalForm.Diamond => [MedalPath.RegularPolygon(0.5, 0.5, 4, 0, 0.16)],
        MedalForm.Rosette => [MedalPath.Star(0.5, 0.5, 8, 0.8, true)],
        MedalForm.Seal => [MedalPath.Star(0.5, 0.5, 16, 0.9, true)],
        MedalForm.Sunburst => [MedalPath.Star(0.5, 0.5, 12, 0.8, false)],
        MedalForm.Plaque => [MedalPath.RoundedRectangle(0.05, 0.05, 0.95, 0.95, 0.21)],
        MedalForm.Shield => [MedalPath.Shield()],
        _ => [MedalPath.Star(0.5, 0.5, 40, 0.955, true)],
    };
}
