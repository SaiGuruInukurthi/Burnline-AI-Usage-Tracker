//
//  MedalFace.cs
//  Burnline (Windows port)
//
//  Copyright (C) 2026 Challapalli Harshavardhan Reddy
//  Licensed under the GNU Affero General Public License v3. See LICENSE and NOTICE.
//

using System.Globalization;
using BurnlineCore.Models;

namespace BurnlineUI.Medals;

/// <summary>
/// The symbol struck on a medal's face, once per drawing the Mac takes from
/// the system symbol set. The renderer maps each to a glyph; the model names
/// the meaning, so the mapping is one table in one place.
/// </summary>
public enum MedalSymbol
{
    Flame,
    GaugeOpen,
    Building,
    Bed,
    BoltCircle,
    Hare,
    Popper,
    Scope,
    FolderPlus,
    Cpu,
    Undo,
    Clock,
    CalendarCheck,
    People,
    Columns,
    Calendar,
    Snowflake,
    CycleArrows,
    GaugeDots,
    Stack,
    Moon,
    Sunrise,
    Run,
    Sparkle,
    Split,
    CpuFilled,
    Folder,
    CheckSeal,
    BoltFilled,
    GaugeNeedle,
    Flask,
    Cake,
    Hammer,
    Question,
    Flag,
    Map,
    ArrowUpRight,
    Sun,
    Timeline,
    Grid,
    Target,
    Leaf,
    MoonZzz,
}

/// <summary>
/// What a medal shows on its face: a symbol, a figure engraved under it, a
/// ladder rung's grade struck on a tab at the foot, the birth month a
/// monthly medal is set in, or a landmark drawn in place of the symbol.
/// </summary>
public sealed record MedalFace(
    MedalSymbol Symbol,
    string? Label = null,
    int? Grade = null,
    int? Stone = null,
    Landmark? LandmarkArt = null)
{
    public static MedalFace From(AchievementBadge badge)
    {
        var threshold = badge.Threshold is long value ? AchievementFace.Compact(value) : null;
        return badge.Kind switch
        {
            AchievementKind.LifetimeTokens => new(MedalSymbol.Flame, threshold, badge.Grade, badge.Stone),
            AchievementKind.Odometer => new(MedalSymbol.GaugeOpen, null, badge.Grade, badge.Stone),
            AchievementKind.Landmark => LandmarkFace(badge),
            AchievementKind.RestDay => new(MedalSymbol.Bed, null, badge.Grade, badge.Stone),
            AchievementKind.CacheMaster => new(MedalSymbol.BoltCircle,
                badge.Threshold is long days ? AchievementFace.CacheSpan(days) : null, badge.Grade, badge.Stone),
            AchievementKind.LeapDay => new(MedalSymbol.Hare, null, badge.Grade, badge.Stone),
            AchievementKind.MidnightCrossing => new(MedalSymbol.Popper, null, badge.Grade, badge.Stone),
            AchievementKind.DeepDive => new(MedalSymbol.Scope, threshold, badge.Grade, badge.Stone),
            AchievementKind.ProjectHopper => new(MedalSymbol.FolderPlus, threshold, badge.Grade, badge.Stone),
            AchievementKind.ModelHopper => new(MedalSymbol.Cpu,
                Achievements.ModelHopperCount.ToString(CultureInfo.InvariantCulture), badge.Grade, badge.Stone),
            AchievementKind.Comeback => new(MedalSymbol.Undo,
                threshold is null ? null : $"{threshold}D", badge.Grade, badge.Stone),
            AchievementKind.AroundTheClock => new(MedalSymbol.Clock, null, badge.Grade, badge.Stone),
            AchievementKind.SevenDays => new(MedalSymbol.CalendarCheck, null, badge.Grade, badge.Stone),
            AchievementKind.OldFriend => new(MedalSymbol.People, null, badge.Grade, badge.Stone),
            AchievementKind.FoundingYear => new(MedalSymbol.Columns, badge.Tier, badge.Grade, badge.Stone),
            AchievementKind.Streak => new(MedalSymbol.Calendar, threshold, badge.Grade, badge.Stone),
            AchievementKind.FreezeUsed => new(MedalSymbol.Snowflake, null, badge.Grade, badge.Stone),
            AchievementKind.CacheSavings => new(MedalSymbol.CycleArrows,
                threshold is null ? null : $"${threshold}", badge.Grade, badge.Stone),
            AchievementKind.SteadyHand => new(MedalSymbol.GaugeDots,
                threshold is null ? null : $"{threshold}W", badge.Grade, badge.Stone),
            AchievementKind.Sessions => new(MedalSymbol.Stack, threshold, badge.Grade, badge.Stone),
            AchievementKind.NightOwl => new(MedalSymbol.Moon, null, badge.Grade, badge.Stone),
            AchievementKind.EarlyBird => new(MedalSymbol.Sunrise, null, badge.Grade, badge.Stone),
            AchievementKind.Marathon => new(MedalSymbol.Run, null, badge.Grade, badge.Stone),
            AchievementKind.FirstSession => new(MedalSymbol.Sparkle, null, badge.Grade, badge.Stone),
            AchievementKind.ProvidersInADay => new(MedalSymbol.Split, badge.Tier, badge.Grade, badge.Stone),
            AchievementKind.Models => new(MedalSymbol.CpuFilled, threshold, badge.Grade, badge.Stone),
            AchievementKind.Projects => new(MedalSymbol.Folder, threshold, badge.Grade, badge.Stone),
            AchievementKind.PerfectWeek => new(MedalSymbol.CheckSeal, null, badge.Grade, badge.Stone),
            AchievementKind.HotCache => new(MedalSymbol.BoltFilled, null, badge.Grade, badge.Stone),
            AchievementKind.UnderTheLine => new(MedalSymbol.GaugeNeedle, null, badge.Grade, badge.Stone),
            AchievementKind.Monthly => Monthly(badge),
            AchievementKind.AlphaTester => new(MedalSymbol.Flask, null, badge.Grade, badge.Stone),
            AchievementKind.Anniversary => new(MedalSymbol.Cake, null, badge.Grade, badge.Stone),
            AchievementKind.YearOfBuilding => new(MedalSymbol.Hammer, badge.Tier, badge.Grade, badge.Stone),
            _ => new(MedalSymbol.Question, null, badge.Grade, badge.Stone),
        };
    }

    private static MedalFace LandmarkFace(AchievementBadge badge)
    {
        var landmark = Landmark.All.FirstOrDefault(entry =>
            entry.Tokens.ToString(CultureInfo.InvariantCulture) == badge.Tier);
        return new MedalFace(MedalSymbol.Building,
            landmark is null ? null : AchievementFace.Height(landmark.Meters),
            badge.Grade, badge.Stone, landmark);
    }

    private static MedalFace Monthly(AchievementBadge badge)
    {
        var tier = badge.Tier;
        var symbol = tier is not null
                     && MonthlyChallenge.Schedule.TryGetValue(tier, out var kind)
            ? AchievementFace.ChallengeSymbol(kind)
            : MedalSymbol.Flag;
        return new MedalFace(symbol,
            tier is null ? null : AchievementFace.MonthLabel(tier), badge.Grade, badge.Stone);
    }
}

/// <summary>The figures a face strikes, written the Mac's way.</summary>
public static class AchievementFace
{
    public static string Compact(long value) => AchievementBadge.Compact(value);

    /// <summary>330 as "330m", 8,849 as "8.8km", 408,000 as "408km": short
    /// enough for a face, and lower case so a height never reads as a count.
    /// </summary>
    public static string Height(double meters) => meters switch
    {
        < 1_000 => $"{(int)meters}m",
        < 10_000 => $"{(meters / 1_000).ToString("0.0", CultureInfo.InvariantCulture)}km",
        _ => $"{(int)(meters / 1_000)}km",
    };

    /// <summary>A Cache Master rung on a face: "1W", "6MO", "1Y", "18MO".</summary>
    public static string CacheSpan(long days)
    {
        var months = AchievementBadge.CacheMasterMonths(days);
        return months == 0 ? "1W" : months % 12 == 0 ? $"{months / 12}Y" : $"{months}MO";
    }

    /// <summary>"2026-11" as "NOV".</summary>
    public static string? MonthLabel(string tier)
    {
        var last = tier.Split('-').LastOrDefault() ?? "";
        if (!int.TryParse(last, NumberStyles.Integer, CultureInfo.InvariantCulture, out var month)
            || month is < 1 or > 12)
            return null;
        return CultureInfo.InvariantCulture.DateTimeFormat.GetAbbreviatedMonthName(month).ToUpperInvariant();
    }

    public static MedalSymbol ChallengeSymbol(MonthlyChallengeKind kind) => kind switch
    {
        MonthlyChallengeKind.UnderTheLimit => MedalSymbol.GaugeNeedle,
        MonthlyChallengeKind.CacheKeeper => MedalSymbol.BoltFilled,
        MonthlyChallengeKind.ShowingUp => MedalSymbol.Calendar,
        MonthlyChallengeKind.LightsOut => MedalSymbol.MoonZzz,
        MonthlyChallengeKind.NewGround => MedalSymbol.Map,
        MonthlyChallengeKind.SteadyWeeks => MedalSymbol.GaugeDots,
        MonthlyChallengeKind.DeepFocus => MedalSymbol.Scope,
        MonthlyChallengeKind.BetterCache => MedalSymbol.ArrowUpRight,
        MonthlyChallengeKind.WeekendsOff => MedalSymbol.Sun,
        MonthlyChallengeKind.SpreadOut => MedalSymbol.Timeline,
        MonthlyChallengeKind.Rested => MedalSymbol.Bed,
        MonthlyChallengeKind.FullRoster => MedalSymbol.Grid,
        MonthlyChallengeKind.OneThingWell => MedalSymbol.Target,
        MonthlyChallengeKind.CalmLimits => MedalSymbol.Leaf,
        _ => MedalSymbol.Flag,
    };
}
