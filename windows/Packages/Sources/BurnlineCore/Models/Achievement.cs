//
//  Achievement.cs
//  Burnline (Windows port)
//
//  Copyright (C) 2026 Challapalli Harshavardhan Reddy
//  Licensed under the GNU Affero General Public License v3. See LICENSE and NOTICE.
//

using System.Globalization;
using BurnlineCore.Money;
using BurnlineCore.Providers;
using BurnlineCore.Quota;
using BurnlineCore.Time;
using BurnlineCore.Usage;

namespace BurnlineCore.Models;

/// <summary>The shelves the achievements page is arranged in.</summary>
public enum AchievementCategory
{
    Volume, Landmarks, Streaks, Efficiency, Pacing, Sessions, Explorer, Repeatable, Monthly, Limited,
}

public static class AchievementCategoryExtensions
{
    public static string Title(this AchievementCategory category) => category switch
    {
        AchievementCategory.Volume => "Volume",
        AchievementCategory.Landmarks => "Landmarks",
        AchievementCategory.Streaks => "Streaks",
        AchievementCategory.Efficiency => "Efficiency",
        AchievementCategory.Pacing => "Pacing",
        AchievementCategory.Sessions => "Sessions",
        AchievementCategory.Explorer => "Explorer",
        AchievementCategory.Repeatable => "Again and Again",
        AchievementCategory.Monthly => "Monthly Challenges",
        AchievementCategory.Limited => "Limited Edition",
        _ => "",
    };

    /// <summary>Habits, whose progress Burnline may show and suggest.
    /// Volume, sessions and range are observations only: showing how far
    /// the next one is would invite more usage to reach it, which a spend
    /// monitor must not.</summary>
    public static bool IsHabit(this AchievementCategory category) => category switch
    {
        AchievementCategory.Streaks or AchievementCategory.Efficiency
            or AchievementCategory.Pacing or AchievementCategory.Monthly => true,
        _ => false,
    };
}

/// <summary>A medal's metal: how hard it is to earn. Each metal has three
/// grades, so the six metals make eighteen rungs, bronze I to ember III,
/// and every ladder spreads its rungs across them by how far up the ladder
/// each sits: the same metal and grade mean the same rarity on every
/// shelf, and every ladder tops out at ember III. A single medal takes the
/// metal of the rung it would sit on: bronze for a first time, silver for
/// a week's habit, gold for a month's or a feat, platinum for a year's,
/// ember for never again.</summary>
public enum Metal
{
    Bronze = 0, Silver, Gold, Platinum, Diamond, Ember,
}

public static class MetalExtensions
{
    public const int Grades = 3;
    public static int Rungs => 6 * Grades;

    /// <summary>The metal and grade, 1 to 3, of rung <paramref name="index"/>
    /// on a ladder of <paramref name="count"/>.</summary>
    public static (Metal Metal, int Grade) Rung(int index, int count)
    {
        var position = Math.Max(0, Math.Min(Rungs - 1, (index + 1) * Rungs / Math.Max(1, count) - 1));
        return ((Metal)(position / Grades), position % Grades + 1);
    }

    /// <summary>"I", "II" or "III".</summary>
    public static string Numeral(int grade) =>
        new string('I', Math.Max(1, Math.Min(Grades, grade)));

    public static string Name(this Metal metal) => metal switch
    {
        Metal.Bronze => "Bronze",
        Metal.Silver => "Silver",
        Metal.Gold => "Gold",
        Metal.Platinum => "Platinum",
        Metal.Diamond => "Diamond",
        Metal.Ember => "Ember",
        _ => "",
    };
}

/// <summary>What an achievement observes; the stored
/// <c>achievements.key</c>. Each is a fact about work already done, and
/// none rewards spend itself.</summary>
public enum AchievementKind
{
    LifetimeTokens, Odometer, Landmark, Streak, FreezeUsed, RestDay, CacheSavings,
    CacheMaster, SteadyHand, Sessions, NightOwl, EarlyBird, Marathon, LeapDay,
    MidnightCrossing, FirstSession, ProvidersInADay, Models, Projects, DeepDive,
    ProjectHopper, ModelHopper, Comeback, AroundTheClock, SevenDays, OldFriend,
    PerfectWeek, HotCache, UnderTheLine, Monthly, AlphaTester, FoundingYear,
    Anniversary, YearOfBuilding,
}

public static class AchievementKindExtensions
{
    /// <summary>The stored key, the Mac's raw value.</summary>
    public static string Raw(this AchievementKind kind) => kind switch
    {
        AchievementKind.LifetimeTokens => "lifetime-tokens",
        AchievementKind.Odometer => "odometer",
        AchievementKind.Landmark => "landmark",
        AchievementKind.Streak => "streak",
        AchievementKind.FreezeUsed => "freeze-used",
        AchievementKind.RestDay => "rest-day",
        AchievementKind.CacheSavings => "cache-savings",
        AchievementKind.CacheMaster => "cache-master",
        AchievementKind.SteadyHand => "steady-hand",
        AchievementKind.Sessions => "sessions",
        AchievementKind.NightOwl => "night-owl",
        AchievementKind.EarlyBird => "early-bird",
        AchievementKind.Marathon => "marathon",
        AchievementKind.LeapDay => "leap-day",
        AchievementKind.MidnightCrossing => "midnight-crossing",
        AchievementKind.FirstSession => "first-session",
        AchievementKind.ProvidersInADay => "providers-in-a-day",
        AchievementKind.Models => "models",
        AchievementKind.Projects => "projects",
        AchievementKind.DeepDive => "deep-dive",
        AchievementKind.ProjectHopper => "project-hopper",
        AchievementKind.ModelHopper => "model-hopper",
        AchievementKind.Comeback => "comeback",
        AchievementKind.AroundTheClock => "around-the-clock",
        AchievementKind.SevenDays => "seven-days",
        AchievementKind.OldFriend => "old-friend",
        AchievementKind.PerfectWeek => "perfect-week",
        AchievementKind.HotCache => "hot-cache",
        AchievementKind.UnderTheLine => "under-the-line",
        AchievementKind.Monthly => "monthly",
        AchievementKind.AlphaTester => "alpha-tester",
        AchievementKind.FoundingYear => "founding-year",
        AchievementKind.Anniversary => "anniversary",
        AchievementKind.YearOfBuilding => "year-of-building",
        _ => "",
    };

    /// <summary>Reads a stored key; null when this build does not know it,
    /// so a newer catalogue's rows are skipped, never fatal.</summary>
    public static AchievementKind? FromRaw(string raw) => raw switch
    {
        "lifetime-tokens" => AchievementKind.LifetimeTokens,
        "odometer" => AchievementKind.Odometer,
        "landmark" => AchievementKind.Landmark,
        "streak" => AchievementKind.Streak,
        "freeze-used" => AchievementKind.FreezeUsed,
        "rest-day" => AchievementKind.RestDay,
        "cache-savings" => AchievementKind.CacheSavings,
        "cache-master" => AchievementKind.CacheMaster,
        "steady-hand" => AchievementKind.SteadyHand,
        "sessions" => AchievementKind.Sessions,
        "night-owl" => AchievementKind.NightOwl,
        "early-bird" => AchievementKind.EarlyBird,
        "marathon" => AchievementKind.Marathon,
        "leap-day" => AchievementKind.LeapDay,
        "midnight-crossing" => AchievementKind.MidnightCrossing,
        "first-session" => AchievementKind.FirstSession,
        "providers-in-a-day" => AchievementKind.ProvidersInADay,
        "models" => AchievementKind.Models,
        "projects" => AchievementKind.Projects,
        "deep-dive" => AchievementKind.DeepDive,
        "project-hopper" => AchievementKind.ProjectHopper,
        "model-hopper" => AchievementKind.ModelHopper,
        "comeback" => AchievementKind.Comeback,
        "around-the-clock" => AchievementKind.AroundTheClock,
        "seven-days" => AchievementKind.SevenDays,
        "old-friend" => AchievementKind.OldFriend,
        "perfect-week" => AchievementKind.PerfectWeek,
        "hot-cache" => AchievementKind.HotCache,
        "under-the-line" => AchievementKind.UnderTheLine,
        "monthly" => AchievementKind.Monthly,
        "alpha-tester" => AchievementKind.AlphaTester,
        "founding-year" => AchievementKind.FoundingYear,
        "anniversary" => AchievementKind.Anniversary,
        "year-of-building" => AchievementKind.YearOfBuilding,
        _ => null,
    };

    public static AchievementCategory Category(this AchievementKind kind) => kind switch
    {
        AchievementKind.LifetimeTokens or AchievementKind.Odometer => AchievementCategory.Volume,
        AchievementKind.Landmark => AchievementCategory.Landmarks,
        AchievementKind.Streak or AchievementKind.FreezeUsed or AchievementKind.RestDay
            => AchievementCategory.Streaks,
        AchievementKind.CacheSavings or AchievementKind.CacheMaster => AchievementCategory.Efficiency,
        AchievementKind.SteadyHand => AchievementCategory.Pacing,
        AchievementKind.Sessions or AchievementKind.NightOwl or AchievementKind.EarlyBird
            or AchievementKind.Marathon or AchievementKind.LeapDay or AchievementKind.MidnightCrossing
            => AchievementCategory.Sessions,
        AchievementKind.FirstSession or AchievementKind.ProvidersInADay or AchievementKind.Models
            or AchievementKind.Projects or AchievementKind.DeepDive or AchievementKind.ProjectHopper
            or AchievementKind.ModelHopper or AchievementKind.Comeback or AchievementKind.AroundTheClock
            or AchievementKind.SevenDays or AchievementKind.OldFriend => AchievementCategory.Explorer,
        AchievementKind.PerfectWeek or AchievementKind.HotCache or AchievementKind.UnderTheLine
            => AchievementCategory.Repeatable,
        AchievementKind.Monthly => AchievementCategory.Monthly,
        AchievementKind.AlphaTester or AchievementKind.FoundingYear or AchievementKind.Anniversary
            or AchievementKind.YearOfBuilding => AchievementCategory.Limited,
        _ => AchievementCategory.Volume,
    };

    /// <summary>Earned once per period, each time stored under the period's
    /// own tier.</summary>
    public static bool IsRepeatable(this AchievementKind kind) => kind switch
    {
        AchievementKind.PerfectWeek or AchievementKind.HotCache or AchievementKind.UnderTheLine => true,
        _ => false,
    };

    /// <summary>Processed tokens over all time, cache reads included: a day
    /// of agent work runs to tens of millions, and the heaviest users pass
    /// trillions. The ten-million rung was removed by migration 014.</summary>
    public static readonly IReadOnlyList<long> TokenTiers =
    [
        1_000_000, 50_000_000, 100_000_000, 500_000_000, 1_000_000_000, 2_000_000_000, 5_000_000_000,
        10_000_000_000, 20_000_000_000, 50_000_000_000, 100_000_000_000, 200_000_000_000, 500_000_000_000,
        1_000_000_000_000, 1_500_000_000_000, 2_000_000_000_000, 2_500_000_000_000, 3_000_000_000_000,
    ];

    /// <summary>Consecutive counted days, up to two years.</summary>
    public static readonly IReadOnlyList<long> StreakTiers = [3, 7, 14, 30, 60, 100, 200, 365, 730];
    public static readonly IReadOnlyList<long> SessionTiers = [10, 50, 100, 500, 1_000, 5_000, 25_000, 100_000];

    /// <summary>What caching saved over all time, in dollars.</summary>
    public static readonly IReadOnlyList<long> CacheSavingsDollars = [10, 50, 100, 500, 1_000, 10_000, 100_000, 1_000_000];

    /// <summary>Days a 90% cache share was held: a week, then whole months
    /// running, up to two years.</summary>
    public static readonly IReadOnlyList<long> CacheMasterDays = [7, 30, 90, 180, 270, 365, 545, 730];

    /// <summary>Weekly windows in a row closed without reaching the limit,
    /// up to a year.</summary>
    public static readonly IReadOnlyList<long> SteadyHandTiers = [2, 4, 8, 12, 26, 52];
    public static readonly IReadOnlyList<long> ModelTiers = [3, 6, 12, 25, 50];
    public static readonly IReadOnlyList<long> ProjectTiers = [5, 10, 25, 50, 100];

    /// <summary>Tokens processed in a single project.</summary>
    public static readonly IReadOnlyList<long> DeepDiveTiers =
    [
        100_000_000, 500_000_000, 1_000_000_000, 5_000_000_000, 10_000_000_000,
    ];

    /// <summary>Projects worked in on one day.</summary>
    public static readonly IReadOnlyList<long> ProjectHopperTiers = [5, 10, 15];

    /// <summary>Days away before coming back.</summary>
    public static readonly IReadOnlyList<long> ComebackDays = [30, 90, 180, 365];
}

/// <summary>One achievement earned. <see cref="AwardedAt"/> is when the
/// history first met it, not when Burnline noticed, so history imported
/// later is awarded where it happened; once stored it never changes.</summary>
public sealed record Achievement(
    AchievementKind Kind,
    /// <summary>The threshold met, the provider for a first session, or the
    /// period for a repeatable one. Unique per kind.</summary>
    string Tier,
    string? Provider,
    /// <summary>The figure behind it: the threshold, a percentage, or for a
    /// monthly challenge which challenge it was.</summary>
    long Value,
    long AwardedAt)
{
    /// <summary>How long a new achievement is news. Older ones, awarded
    /// late by a backfill, join their shelf without a notification or an
    /// arrival.</summary>
    public const long Freshness = 3 * 86_400;

    /// <summary>Whether it was awarded recently enough to announce and
    /// celebrate.</summary>
    public bool IsFresh(long now) => now - AwardedAt <= Freshness;
}

/// <summary>
/// One medal on the shelf. A repeatable kind has one entry,
/// <see cref="Tier"/> null, for all its periods.
/// </summary>
public sealed record AchievementBadge(
    AchievementKind Kind,
    string? Tier,
    Metal Metal,
    /// <summary>A ladder rung's grade within its metal, 1 to 3; null for a
    /// single medal.</summary>
    int? Grade,
    /// <summary>The birth month whose stone a monthly medal is set in, 1 to
    /// 12.</summary>
    int? Stone,
    string Title,
    string Requirement,
    /// <summary>Shown as "???" until earned.</summary>
    bool Secret,
    /// <summary>The figure a ladder counts toward, for progress.</summary>
    long? Threshold)
{
    public string Id => $"{Kind.Raw()}|{Tier ?? "*"}";
    public AchievementCategory Category => Kind.Category();

    /// <summary>"Gold II", or "Gold" for a single medal.</summary>
    public string MetalName => Grade is int grade ? $"{Metal.Name()} {MetalExtensions.Numeral(grade)}" : Metal.Name();

    /// <summary>Whether <paramref name="achievement"/> is one of this
    /// medal's.</summary>
    public bool Matches(Achievement achievement) =>
        achievement.Kind == Kind && (Tier is null || Tier == achievement.Tier);

    /// <summary>Every medal, shelf by shelf, lowest tier first. Monthly
    /// challenges after <paramref name="revealedThrough"/>'s year stay off
    /// the shelf until their year comes; null reveals the whole
    /// schedule.</summary>
    public static IReadOnlyList<AchievementBadge> Catalogue(
        IReadOnlyList<string> providers, int? revealedThrough = null)
    {
        static IEnumerable<AchievementBadge> Ladder(
            AchievementKind kind, IReadOnlyList<long> tiers,
            Func<long, string> title, Func<long, string> requirement)
        {
            for (var index = 0; index < tiers.Count; index++)
            {
                var rung = MetalExtensions.Rung(index, tiers.Count);
                yield return new AchievementBadge(kind, tiers[index].ToString(CultureInfo.InvariantCulture),
                    rung.Metal, rung.Grade, null, title(tiers[index]), requirement(tiers[index]),
                    false, tiers[index]);
            }
        }

        static AchievementBadge One(
            AchievementKind kind, Metal metal, string title, string requirement,
            string? tier = "1", bool secret = false) =>
            new(kind, tier, metal, null, null, title, requirement, secret, null);

        var catalogue = new List<AchievementBadge>(
            Ladder(AchievementKind.LifetimeTokens, AchievementKindExtensions.TokenTiers,
                tier => $"{Compact(tier)} Tokens",
                tier => $"Process {Compact(tier)} tokens over all time."));
        catalogue.Add(One(AchievementKind.Odometer, Metal.Silver, "Odometer",
            $"Watch your lifetime tokens roll past {Achievements.OdometerTokens.ToString("N0", CultureInfo.InvariantCulture)}.",
            secret: true));
        foreach (var landmark in Landmark.All)
        {
            var rung = MetalExtensions.Rung(Array.IndexOf(Landmark.All, landmark), Landmark.All.Length);
            catalogue.Add(new AchievementBadge(AchievementKind.Landmark,
                landmark.Tokens.ToString(CultureInfo.InvariantCulture), rung.Metal, rung.Grade, null,
                landmark.Name, $"Print your tokens and stack them past {Meters(landmark.Meters)}.",
                false, landmark.Tokens));
        }
        catalogue.AddRange(Ladder(AchievementKind.Streak, AchievementKindExtensions.StreakTiers,
            tier => $"{tier}-Day Streak",
            tier => $"Keep a streak going for {tier} days."));
        catalogue.Add(One(AchievementKind.FreezeUsed, Metal.Bronze, "Saved by a Freeze",
            "Have a freeze carry your streak over a short day."));
        catalogue.Add(One(AchievementKind.RestDay, Metal.Silver, "Rest Day",
            "Take a whole day off and let a freeze keep your streak."));
        catalogue.AddRange(Ladder(AchievementKind.CacheSavings, AchievementKindExtensions.CacheSavingsDollars,
            tier => $"${Compact(tier)} Saved",
            tier => $"Save ${Compact(tier)} through caching, against plain input prices."));
        catalogue.AddRange(Ladder(AchievementKind.CacheMaster, AchievementKindExtensions.CacheMasterDays,
            tier => $"Cache Master · {CacheMasterSpan(tier)}",
            tier => tier <= 7
                ? "Serve 90% of a busy week's input from the cache."
                : $"Serve 90% of each month's input from the cache, {CacheMasterSpan(tier).ToLowerInvariant()} running."));
        catalogue.AddRange(Ladder(AchievementKind.SteadyHand, AchievementKindExtensions.SteadyHandTiers,
            tier => $"Steady Hand · {tier} Weeks",
            tier => $"Close {tier} busy weekly windows in a row without reaching the limit."));
        catalogue.AddRange(Ladder(AchievementKind.Sessions, AchievementKindExtensions.SessionTiers,
            tier => $"{Compact(tier)} Sessions",
            tier => $"Record {Compact(tier)} sessions."));
        catalogue.Add(One(AchievementKind.NightOwl, Metal.Bronze, "Night Owl",
            "Start a session between midnight and 5 a.m.", secret: true));
        catalogue.Add(One(AchievementKind.EarlyBird, Metal.Bronze, "Early Bird",
            "Start a session between 5 and 7 a.m.", secret: true));
        catalogue.Add(One(AchievementKind.Marathon, Metal.Gold, "Marathon",
            "Keep one session going for four hours.", secret: true));
        catalogue.Add(One(AchievementKind.LeapDay, Metal.Platinum, "Leap Day",
            "Be active on the 29th of February.", secret: true));
        catalogue.Add(One(AchievementKind.MidnightCrossing, Metal.Gold, "Midnight Crossing",
            "Have a session running as the new year arrives.", secret: true));
        foreach (var provider in providers)
            catalogue.Add(One(AchievementKind.FirstSession, Metal.Bronze,
                $"First {ProviderKeys.DisplayName(provider)} Session",
                $"Record a session with {ProviderKeys.DisplayName(provider)}.", tier: provider));
        catalogue.Add(One(AchievementKind.ProvidersInADay, Metal.Bronze, "Two at Once",
            "Use two providers on the same day.", tier: "2"));
        catalogue.Add(One(AchievementKind.ProvidersInADay, Metal.Silver, "Full House",
            "Use three providers on the same day.", tier: "3"));
        catalogue.AddRange(Ladder(AchievementKind.Models, AchievementKindExtensions.ModelTiers,
            tier => $"{tier} Models", tier => $"Work with {tier} different models."));
        catalogue.AddRange(Ladder(AchievementKind.Projects, AchievementKindExtensions.ProjectTiers,
            tier => $"{tier} Projects", tier => $"Work in {tier} different projects."));
        catalogue.AddRange(Ladder(AchievementKind.DeepDive, AchievementKindExtensions.DeepDiveTiers,
            tier => $"Deep Dive · {Compact(tier)}",
            tier => $"Process {Compact(tier)} tokens in a single project."));
        catalogue.AddRange(Ladder(AchievementKind.ProjectHopper, AchievementKindExtensions.ProjectHopperTiers,
            tier => $"Project Hopper · {tier}",
            tier => $"Work in {tier} different projects on the same day."));
        catalogue.AddRange(Ladder(AchievementKind.Comeback, AchievementKindExtensions.ComebackDays,
            tier => $"Comeback · {tier} Days", tier => $"Come back after {tier} days away."));
        catalogue.Add(One(AchievementKind.ModelHopper, Metal.Silver, "Model Hopper",
            $"Work with {Achievements.ModelHopperCount} different models on the same day."));
        catalogue.Add(One(AchievementKind.AroundTheClock, Metal.Gold, "Around the Clock",
            "Start sessions in every hour of the day, over time."));
        catalogue.Add(One(AchievementKind.SevenDays, Metal.Bronze, "Seven Days",
            "Start sessions on every day of the week, over time."));
        catalogue.Add(One(AchievementKind.OldFriend, Metal.Platinum, "Old Friend",
            "Keep working in one project for a year."));
        catalogue.Add(One(AchievementKind.PerfectWeek, Metal.Silver, "Perfect Week",
            "Count every day of a calendar week toward your streak.", tier: null));
        catalogue.Add(One(AchievementKind.HotCache, Metal.Silver, "Hot Cache",
            "Serve over 90% of a week's input from the cache.", tier: null));
        catalogue.Add(One(AchievementKind.UnderTheLine, Metal.Gold, "Under the Line",
            "Pass 75% of a weekly limit and still close the window without reaching it.", tier: null));
        foreach (var challengeTier in MonthlyChallenge.Months)
        {
            if (!MonthlyChallenge.MonthOf(challengeTier, out var scheduledYear, out var month)
                || scheduledYear > (revealedThrough ?? int.MaxValue))
                continue;
            catalogue.Add(new AchievementBadge(AchievementKind.Monthly, challengeTier, Metal.Gold, null,
                month, MonthlyChallenge.Schedule[challengeTier].Title(),
                MonthlyChallenge.Schedule[challengeTier].Summary(), false, null));
        }
        catalogue.Add(One(AchievementKind.AlphaTester, Metal.Ember, "Alpha Tester",
            "Use Burnline during its first alpha.", tier: "0.1"));
        catalogue.Add(One(AchievementKind.FoundingYear, Metal.Ember, "Founding Year",
            $"Use Burnline in {Achievements.FoundingYear}, the year it began.",
            tier: Achievements.FoundingYear.ToString(CultureInfo.InvariantCulture)));
        catalogue.Add(One(AchievementKind.Anniversary, Metal.Platinum, "One Year of Burnline",
            "Track your usage for a year."));
        catalogue.Add(One(AchievementKind.YearOfBuilding, Metal.Platinum, "A Year of Building",
            "Be active on 100 days in one calendar year.", tier: null));
        return catalogue;
    }

    /// <summary>1,000 as "1K", 10,000,000,000 as "10B", 1.5 trillion as "1.5T".</summary>
    public static string Compact(long value)
    {
        (long Size, string Suffix)[] sizes =
        [
            (1_000_000_000_000, "T"), (1_000_000_000, "B"), (1_000_000, "M"), (1_000, "K"),
        ];
        foreach (var (size, suffix) in sizes)
        {
            if (value < size) continue;
            var whole = value / size;
            var tenths = value % size * 10 / size;
            return tenths == 0 ? $"{whole}{suffix}" : $"{whole}.{tenths}{suffix}";
        }
        return value.ToString(CultureInfo.InvariantCulture);
    }

    /// <summary>"Week", "Month", "3 Months", "1 Year", "18 Months", "2 Years".</summary>
    internal static string CacheMasterSpan(long days)
    {
        var months = CacheMasterMonths(days);
        if (months == 0) return "Week";
        if (months == 1) return "Month";
        if (months % 12 == 0) return months == 12 ? "1 Year" : $"{months / 12} Years";
        return $"{months} Months";
    }

    /// <summary>The whole months a Cache Master rung asks for; 0 for the week.</summary>
    public static int CacheMasterMonths(long days) =>
        days <= 7 ? 0 : (int)Math.Round(days / 30.4, MidpointRounding.AwayFromZero);

    /// <summary>828 as "828 m", 408,000 as "408 km".</summary>
    public static string Meters(double meters) =>
        meters >= 10_000
            ? $"{(int)(meters / 1_000)} km".InsertGrouping()
            : $"{(int)meters} m".InsertGrouping();
}

internal static class FormatterHelpers
{
    /// <summary>The thousands grouping the Mac's <c>.formatted()</c> gives
    /// figures fit to read.</summary>
    public static string InsertGrouping(this string figure)
    {
        // The figure is either "N m" or "N km"; group the number.
        var split = figure.IndexOf(' ');
        var number = long.Parse(figure[..split], CultureInfo.InvariantCulture);
        return $"{number.ToString("N0", CultureInfo.InvariantCulture)}{figure[split..]}";
    }
}

/// <summary>Everything achievements are decided from, read by the activity
/// service.</summary>
public sealed record AchievementHistory
{
    public sealed record Session(long StartedAt, long? EndedAt, string Provider);

    /// <summary>One weekly quota window: when it began and reset, and the
    /// highest share of its limit seen in it.</summary>
    public sealed record QuotaCycle(string Provider, string Key, long Start, long End,
                                    double Peak, bool IsConfirmedClosed);

    /// <summary>Every tracked day, oldest first and ending today.</summary>
    public IReadOnlyList<ActivityDay> Days { get; }
    public IReadOnlyList<Session> Sessions { get; }
    /// <summary>When each model and each project was first used.</summary>
    public IReadOnlyList<long> ModelFirstUses { get; }
    public IReadOnlyList<long> ProjectFirstUses { get; }
    /// <summary>Weekly quota windows, in any order.</summary>
    public IReadOnlyList<QuotaCycle> WeeklyCycles { get; }
    /// <summary>Five-hour quota windows, in any order.</summary>
    public IReadOnlyList<QuotaCycle> FiveHourCycles { get; }
    /// <summary>Each day's processed tokens by project, merged projects
    /// under the one they joined; in step with <see cref="Days"/>.</summary>
    public IReadOnlyList<IReadOnlyDictionary<long, long>> ProjectTokens { get; }
    /// <summary>The different models used each day, in step with
    /// <see cref="Days"/>.</summary>
    public IReadOnlyList<int> ModelsPerDay { get; }
    public LocalCalendar Calendar { get; }
    public long Now { get; }
    /// <summary>The running app's version, for limited editions tied to a
    /// release.</summary>
    public string? AppVersion { get; }

    public AchievementHistory(IReadOnlyList<ActivityDay> days, IReadOnlyList<Session> sessions,
        IReadOnlyList<long>? modelFirstUses = null, IReadOnlyList<long>? projectFirstUses = null,
        IReadOnlyList<QuotaCycle>? weeklyCycles = null, IReadOnlyList<QuotaCycle>? fiveHourCycles = null,
        IReadOnlyList<IReadOnlyDictionary<long, long>>? projectTokens = null,
        IReadOnlyList<int>? modelsPerDay = null, LocalCalendar? calendar = null, long now = 0,
        string? appVersion = null)
    {
        Days = days;
        Sessions = sessions.OrderBy(session => session.StartedAt).ToList();
        ModelFirstUses = (modelFirstUses ?? []).OrderBy(instant => instant).ToList();
        ProjectFirstUses = (projectFirstUses ?? []).OrderBy(instant => instant).ToList();
        WeeklyCycles = (weeklyCycles ?? []).OrderBy(cycle => cycle.End).ToList();
        FiveHourCycles = (fiveHourCycles ?? []).OrderBy(cycle => cycle.End).ToList();
        ProjectTokens = projectTokens ?? [];
        ModelsPerDay = modelsPerDay ?? [];
        Calendar = calendar ?? new LocalCalendar(TimeZoneInfo.Local);
        Now = now;
        AppVersion = appVersion;
    }

    public IReadOnlyList<QuotaCycle> ClosedCycles =>
        WeeklyCycles.Where(cycle => cycle.IsConfirmedClosed && cycle.End <= Now).ToList();
}

/// <summary>The achievement rules: the constants the engines judge by and
/// the engine itself. The Mac carries these on
/// <c>Achievement</c> itself; C# keeps them beside it.</summary>
public static class Achievements
{
    /// <summary>Weekly windows below this share of their limit neither
    /// extend nor break a Steady Hand run: an idle week shows no
    /// restraint.</summary>
    public const double BusyWindow = 50.0;
    public const double UnderTheLineFloor = 75.0;
    public const double HotCacheRate = 0.9;

    /// <summary>A week needs this much usage before its cache rate means
    /// anything.</summary>
    public const long HotCacheMinimumTokens = 1_000_000;
    public const long MarathonSeconds = 4 * 3_600;

    /// <summary>Longer than this, a "session" is a conversation resumed
    /// days later.</summary>
    public const long MarathonCeiling = 16 * 3_600;
    public const int YearOfBuildingDays = 100;

    /// <summary>The lifetime total the Odometer rolls past.</summary>
    public const long OdometerTokens = 123_456_789;
    public const int ModelHopperCount = 5;

    /// <summary>How far apart, in days, a project's first and latest work
    /// must be.</summary>
    public const int OldFriendDays = 365;

    /// <summary>The year Burnline began, for its limited edition.</summary>
    public const int FoundingYear = 2026;

    /// <summary>A month needs this much input, cache included, before its
    /// cache share counts toward Cache Master.</summary>
    public const long CacheMasterMonthTokens = 4_000_000;

    /// <summary>The share of input served from the cache: cached reads
    /// over all input sent, cache writes included. Null with no input.</summary>
    public static double? CacheRate(IReadOnlyList<TokenCounts> tokens)
    {
        double cached = 0, input = 0;
        foreach (var counts in tokens)
        {
            cached += counts.CachedInput;
            input += counts.Input + counts.CachedInput + counts.CacheWrite;
        }
        return input > 0 ? cached / input : null;
    }

    /// <summary>Every achievement the history has earned. A threshold
    /// crossed during a day is dated from that day's start, since usage is
    /// summed by day; a period's award is dated from the period's end.</summary>
    public static IReadOnlyList<Achievement> Earned(AchievementHistory history)
    {
        var earned = new List<Achievement>();
        var days = history.Days;

        void Crossings(AchievementKind kind, IReadOnlyList<long> tiers, long scale,
                       Func<ActivityDay, long> value)
        {
            long total = 0;
            var remaining = 0;
            foreach (var day in days)
            {
                var addition = value(day);
                total = total > long.MaxValue - addition ? long.MaxValue : total + addition;
                while (remaining < tiers.Count && total >= tiers[remaining] * scale)
                {
                    earned.Add(new Achievement(kind, tiers[remaining].ToString(CultureInfo.InvariantCulture),
                        null, tiers[remaining] * scale, day.Window.StartUtcSeconds));
                    remaining += 1;
                }
            }
        }

        Crossings(AchievementKind.LifetimeTokens, AchievementKindExtensions.TokenTiers, 1,
            day => day.Totals.Tokens.Processed);
        Crossings(AchievementKind.Odometer, [Achievements.OdometerTokens], 1,
            day => day.Totals.Tokens.Processed);
        Crossings(AchievementKind.Landmark, Landmark.All.Select(landmark => landmark.Tokens).ToList(), 1,
            day => day.Totals.Tokens.Processed);
        Crossings(AchievementKind.CacheSavings, AchievementKindExtensions.CacheSavingsDollars,
            Nanodollars.PerDollar, day => day.Totals.CacheSavings.Saved.Value);

        // Streaks, and the first freeze spent.
        var steps = StreakRule.Walk(days);
        var streaks = 0;
        foreach (var step in steps)
            if (step.Outcome.Kind == StreakRule.OutcomeKind.Counted
                && streaks < AchievementKindExtensions.StreakTiers.Count
                && step.Outcome.Length >= AchievementKindExtensions.StreakTiers[streaks])
            {
                var tier = AchievementKindExtensions.StreakTiers[streaks];
                earned.Add(new Achievement(AchievementKind.Streak,
                    tier.ToString(CultureInfo.InvariantCulture), null, tier, step.Day.Window.StartUtcSeconds));
                streaks += 1;
            }
        var frozen = steps.FirstOrDefault(step => step.Outcome == StreakRule.StreakOutcome.Frozen);
        if (frozen is not null)
            earned.Add(new Achievement(AchievementKind.FreezeUsed, "1", null, 1, frozen.Day.Window.StartUtcSeconds));
        var rest = steps.FirstOrDefault(step => step.Outcome == StreakRule.StreakOutcome.Frozen && !step.Day.IsActive);
        if (rest is not null)
            earned.Add(new Achievement(AchievementKind.RestDay, "1", null, 1, rest.Day.Window.StartUtcSeconds));

        earned.AddRange(SessionAchievements(history));
        earned.AddRange(CountCrossings(AchievementKind.Models, AchievementKindExtensions.ModelTiers,
            history.ModelFirstUses));
        earned.AddRange(CountCrossings(AchievementKind.Projects, AchievementKindExtensions.ProjectTiers,
            history.ProjectFirstUses));

        // Two providers in one day, and later three: each count once, and
        // a day with three also counts as two.
        var most = 1;
        foreach (var day in days)
        {
            var used = day.Providers.Values.Count(totals => totals.Events > 0);
            if (used <= most) continue;
            for (var count = most + 1; count <= used; count++)
                earned.Add(new Achievement(AchievementKind.ProvidersInADay,
                    count.ToString(CultureInfo.InvariantCulture), null, count, day.Window.StartUtcSeconds));
            most = used;
        }

        earned.AddRange(ExplorerAchievements(history));
        earned.AddRange(CacheMasterAchievements(history));
        earned.AddRange(PacingAchievements(history));
        earned.AddRange(WeekAchievements(history, steps));
        earned.AddRange(MonthlyChallenge.Earned(history));
        earned.AddRange(LimitedEditions(history));
        return earned;
    }

    private static IReadOnlyList<Achievement> CountCrossings(
        AchievementKind kind, IReadOnlyList<long> tiers, IReadOnlyList<long> firstUses)
    {
        var earned = new List<Achievement>();
        foreach (var tier in tiers)
            if (firstUses.Count >= tier)
                earned.Add(new Achievement(kind, tier.ToString(CultureInfo.InvariantCulture), null, tier,
                    firstUses[(int)tier - 1]));
        return earned;
    }

    private static IReadOnlyList<Achievement> SessionAchievements(AchievementHistory history)
    {
        var sessions = history.Sessions;
        var earned = new List<Achievement>();

        int Hour(AchievementHistory.Session session) =>
            Wall(session.StartedAt, history.Calendar).Hour;

        foreach (var provider in ProviderKeys.All)
        {
            var first = sessions.FirstOrDefault(session => session.Provider == provider);
            if (first is not null)
                earned.Add(new Achievement(AchievementKind.FirstSession, provider, provider, 1, first.StartedAt));
        }
        foreach (var tier in AchievementKindExtensions.SessionTiers)
            if (sessions.Count >= tier)
                earned.Add(new Achievement(AchievementKind.Sessions,
                    tier.ToString(CultureInfo.InvariantCulture), null, tier,
                    sessions[(int)tier - 1].StartedAt));

        var owl = sessions.FirstOrDefault(session => Hour(session) < 5);
        if (owl is not null)
            earned.Add(new Achievement(AchievementKind.NightOwl, "1", null, Hour(owl), owl.StartedAt));
        var bird = sessions.FirstOrDefault(session => Hour(session) is >= 5 and < 7);
        if (bird is not null)
            earned.Add(new Achievement(AchievementKind.EarlyBird, "1", null, Hour(bird), bird.StartedAt));

        long? marathonAt = null, marathonLength = 0;
        foreach (var session in sessions)
        {
            if (session.EndedAt is not long end) continue;
            var length = end - session.StartedAt;
            if (length < MarathonSeconds || length > MarathonCeiling) continue;
            var reached = session.StartedAt + MarathonSeconds;
            if (marathonAt is null || reached < marathonAt)
            {
                marathonAt = reached;
                marathonLength = length;
            }
        }
        if (marathonAt is long at)
            earned.Add(new Achievement(AchievementKind.Marathon, "1", null, marathonLength ?? 0, at));

        var leap = history.Days.FirstOrDefault(day =>
            day.Day.Date.Month == 2 && day.Day.Date.Day == 29 && day.IsActive);
        if (leap is not null)
            earned.Add(new Achievement(AchievementKind.LeapDay, "1", null, leap.Day.Date.Year, leap.Window.StartUtcSeconds));

        foreach (var session in history.Sessions)
        {
            if (session.EndedAt is not long end || end - session.StartedAt > MarathonCeiling) continue;
            var wall = Wall(session.StartedAt, history.Calendar);
            var midnight = ToUtc(new DateTime(wall.Year + 1, 1, 1, 0, 0, 0, DateTimeKind.Unspecified),
                history.Calendar);
            if (session.StartedAt < midnight && end >= midnight)
            {
                earned.Add(new Achievement(AchievementKind.MidnightCrossing, "1", null, 1, midnight));
                break;
            }
        }
        return earned;
    }

    /// <summary>Breadth and depth: projects worked hard or long, busy
    /// days, coming back, and the hours and weekdays covered over time.</summary>
    private static IReadOnlyList<Achievement> ExplorerAchievements(AchievementHistory history)
    {
        var earned = new List<Achievement>();
        var days = history.Days;
        var totals = new Dictionary<long, long>();
        var firstSeen = new Dictionary<long, int>();
        var deep = 0;
        var hopper = 0;
        var oldFriend = false;
        for (var index = 0; index < days.Count && index < history.ProjectTokens.Count; index++)
        {
            var start = days[index].Window.StartUtcSeconds;
            foreach (var (project, tokens) in history.ProjectTokens[index])
            {
                if (tokens <= 0) continue;
                totals[project] = totals.TryGetValue(project, out var sum)
                    ? (sum > long.MaxValue - tokens ? long.MaxValue : sum + tokens)
                    : tokens;
                if (!firstSeen.ContainsKey(project))
                    firstSeen[project] = index;
                if (!oldFriend && index - firstSeen[project] >= OldFriendDays)
                {
                    oldFriend = true;
                    earned.Add(new Achievement(AchievementKind.OldFriend, "1", null,
                        index - firstSeen[project], start));
                }
            }
            var top = totals.Count > 0 ? totals.Values.Max() : 0;
            while (deep < AchievementKindExtensions.DeepDiveTiers.Count
                   && top >= AchievementKindExtensions.DeepDiveTiers[deep])
            {
                var tier = AchievementKindExtensions.DeepDiveTiers[deep];
                earned.Add(new Achievement(AchievementKind.DeepDive,
                    tier.ToString(CultureInfo.InvariantCulture), null, tier, start));
                deep += 1;
            }
            var worked = history.ProjectTokens[index].Values.Count(tokens => tokens > 0);
            while (hopper < AchievementKindExtensions.ProjectHopperTiers.Count
                   && worked >= AchievementKindExtensions.ProjectHopperTiers[hopper])
            {
                var tier = AchievementKindExtensions.ProjectHopperTiers[hopper];
                earned.Add(new Achievement(AchievementKind.ProjectHopper,
                    tier.ToString(CultureInfo.InvariantCulture), null, tier, start));
                hopper += 1;
            }
        }
        var hopperIndex = -1;
        for (var index = 0; index < history.ModelsPerDay.Count && index < days.Count; index++)
            if (history.ModelsPerDay[index] >= ModelHopperCount)
            {
                hopperIndex = index;
                break;
            }
        if (hopperIndex >= 0)
            earned.Add(new Achievement(AchievementKind.ModelHopper, "1", null,
                history.ModelsPerDay[hopperIndex], days[hopperIndex].Window.StartUtcSeconds));

        // Coming back: the days away before an active day.
        var comebacks = 0;
        int? lastActive = null;
        for (var index = 0; index < days.Count; index++)
        {
            if (!days[index].IsActive) continue;
            if (lastActive is int last)
            {
                var away = index - last - 1;
                while (comebacks < AchievementKindExtensions.ComebackDays.Count
                       && away >= AchievementKindExtensions.ComebackDays[comebacks])
                {
                    var tier = AchievementKindExtensions.ComebackDays[comebacks];
                    earned.Add(new Achievement(AchievementKind.Comeback,
                        tier.ToString(CultureInfo.InvariantCulture), null, away,
                        days[index].Window.StartUtcSeconds));
                    comebacks += 1;
                }
            }
            lastActive = index;
        }

        // Every hour of the day, and every day of the week, over time.
        var hours = new HashSet<int>();
        var weekdays = new HashSet<DayOfWeek>();
        var clock = false;
        var week = false;
        foreach (var session in history.Sessions)
        {
            var wall = Wall(session.StartedAt, history.Calendar);
            hours.Add(wall.Hour);
            weekdays.Add(wall.DayOfWeek);
            if (!clock && hours.Count == 24)
            {
                clock = true;
                earned.Add(new Achievement(AchievementKind.AroundTheClock, "1", null, 24, session.StartedAt));
            }
            if (!week && weekdays.Count == 7)
            {
                week = true;
                earned.Add(new Achievement(AchievementKind.SevenDays, "1", null, 7, session.StartedAt));
            }
        }
        return earned;
    }

    /// <summary>A 90% cache share held for a busy week, then for whole busy
    /// months running.</summary>
    private static IReadOnlyList<Achievement> CacheMasterAchievements(AchievementHistory history)
    {
        var earned = new List<Achievement>();
        int? weekTier = null;
        foreach (var tier in AchievementKindExtensions.CacheMasterDays)
            if (tier <= 7 && weekTier is null)
                weekTier = (int)tier;
        var monthTiers = AchievementKindExtensions.CacheMasterDays.Where(tier => tier > 7).ToList();
        var monthIndex = 0;

        // The first busy week at 90%.
        var weeks = new Dictionary<TimeWindow, List<TokenCounts>>();
        foreach (var day in history.Days)
        {
            var week = history.Calendar.WeekContaining(day.Window.StartUtcSeconds);
            if (!weeks.TryGetValue(week, out var list))
                weeks[week] = list = [];
            list.Add(day.Totals.Tokens);
        }
        TimeWindow? firstWeek = null;
        foreach (var (week, tokens) in weeks)
        {
            if (week.EndUtcSeconds > history.Now) continue;
            var processed = tokens.Aggregate(0L, (sum, counts) =>
                sum > long.MaxValue - counts.Processed ? long.MaxValue : sum + counts.Processed);
            if (processed >= HotCacheMinimumTokens && (CacheRate(tokens) ?? 0) >= HotCacheRate
                && (firstWeek is null || week.EndUtcSeconds < firstWeek.Value.EndUtcSeconds))
                firstWeek = week;
        }
        if (firstWeek is TimeWindow window && weekTier is int theWeekTier)
            earned.Add(new Achievement(AchievementKind.CacheMaster,
                theWeekTier.ToString(CultureInfo.InvariantCulture), null, theWeekTier, window.EndUtcSeconds));

        // Whole months, counted in a run while each holds the share.
        var months = new List<(int Year, int Month, List<TokenCounts> Tokens, int Active)>();
        foreach (var day in history.Days)
        {
            if (months.Count > 0 && months[^1].Year == day.Day.Date.Year && months[^1].Month == day.Day.Date.Month)
            {
                months[^1].Tokens.Add(day.Totals.Tokens);
                if (day.IsActive) months[^1] = months[^1] with { Active = months[^1].Active + 1 };
            }
            else
            {
                months.Add((day.Day.Date.Year, day.Day.Date.Month, [day.Totals.Tokens], day.IsActive ? 1 : 0));
            }
        }
        var run = 0;
        foreach (var month in months)
        {
            var monthEnd = MonthlyChallenge.MonthWindow(month.Year, month.Month, history.Calendar);
            if (monthEnd is not TimeWindow monthWindow || monthWindow.EndUtcSeconds > history.Now) break;
            long input = 0;
            foreach (var counts in month.Tokens)
                input = input > long.MaxValue - counts.Input - counts.CachedInput - counts.CacheWrite
                    ? long.MaxValue
                    : input + counts.Input + counts.CachedInput + counts.CacheWrite;
            var held = input >= CacheMasterMonthTokens
                       && month.Active >= MonthlyChallenge.MinimumActiveDays
                       && (CacheRate(month.Tokens) ?? 0) >= HotCacheRate;
            run = held ? run + 1 : 0;
            while (monthIndex < monthTiers.Count
                   && run >= AchievementBadge.CacheMasterMonths(monthTiers[monthIndex]))
            {
                var tier = monthTiers[monthIndex];
                earned.Add(new Achievement(AchievementKind.CacheMaster,
                    tier.ToString(CultureInfo.InvariantCulture), null, tier, monthWindow.EndUtcSeconds));
                monthIndex += 1;
            }
        }
        return earned;
    }

    /// <summary>Steady Hand runs and Under the Line windows, from closed
    /// weekly windows.</summary>
    private static IReadOnlyList<Achievement> PacingAchievements(AchievementHistory history)
    {
        var earned = new List<Achievement>();
        var runs = new Dictionary<string, long>();
        var remaining = 0;
        foreach (var cycle in history.ClosedCycles)
        {
            var series = $"{cycle.Provider}:{cycle.Key}";
            if (cycle.Peak >= QuotaThresholds.Exhausted)
                runs[series] = 0;
            else if (cycle.Peak >= BusyWindow)
            {
                var run = runs.TryGetValue(series, out var held) ? held : 0;
                runs[series] = run + 1;
                while (remaining < AchievementKindExtensions.SteadyHandTiers.Count
                       && run + 1 >= AchievementKindExtensions.SteadyHandTiers[remaining])
                {
                    var tier = AchievementKindExtensions.SteadyHandTiers[remaining];
                    earned.Add(new Achievement(AchievementKind.SteadyHand,
                        tier.ToString(CultureInfo.InvariantCulture), null, tier, cycle.End));
                    remaining += 1;
                }
            }
            if (cycle.Peak >= UnderTheLineFloor && cycle.Peak < QuotaThresholds.Exhausted)
                earned.Add(new Achievement(AchievementKind.UnderTheLine,
                    $"{series}:{cycle.End}", cycle.Provider, (long)Math.Round(cycle.Peak), cycle.End));
        }
        return earned;
    }

    /// <summary>Perfect Week and Hot Cache, over calendar weeks already
    /// over.</summary>
    private static IReadOnlyList<Achievement> WeekAchievements(
        AchievementHistory history, IReadOnlyList<StreakRule.StreakStep> steps)
    {
        var weeks = new Dictionary<TimeWindow, List<StreakRule.StreakStep>>();
        foreach (var step in steps)
        {
            var week = history.Calendar.WeekContaining(step.Day.Window.StartUtcSeconds);
            if (!weeks.TryGetValue(week, out var list))
                weeks[week] = list = [];
            list.Add(step);
        }
        var earned = new List<Achievement>();
        foreach (var (week, weekSteps) in weeks)
        {
            if (week.EndUtcSeconds > history.Now) continue;
            var tier = history.Calendar.DayContaining(week.StartUtcSeconds).Date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            if (weekSteps.Count == 7 && weekSteps.All(step => step.Outcome.Kind == StreakRule.OutcomeKind.Counted))
                earned.Add(new Achievement(AchievementKind.PerfectWeek, tier, null, 7, week.EndUtcSeconds));
            var tokens = weekSteps.Select(step => step.Day.Totals.Tokens).ToList();
            var processed = tokens.Aggregate(0L, (sum, counts) =>
                sum > long.MaxValue - counts.Processed ? long.MaxValue : sum + counts.Processed);
            if (processed >= HotCacheMinimumTokens
                && CacheRate(tokens) is double rate && rate >= HotCacheRate)
                earned.Add(new Achievement(AchievementKind.HotCache, tier, null,
                    (long)Math.Round(rate * 1_000), week.EndUtcSeconds));
        }
        return earned.OrderBy(achievement => achievement.AwardedAt).ToList();
    }

    private static IReadOnlyList<Achievement> LimitedEditions(AchievementHistory history)
    {
        var earned = new List<Achievement>();
        if (history.AppVersion is string version
            && (version == "0.1" || version.StartsWith("0.1.", StringComparison.Ordinal)
                || version.StartsWith("0.1-", StringComparison.Ordinal))
            && history.Days.Count > 0)
        {
            var first = history.Days[0];
            earned.Add(new Achievement(AchievementKind.AlphaTester, "0.1", null, 1,
                Math.Max(first.Window.StartUtcSeconds, history.Now)));
        }
        if (history.Days.Count > 0)
        {
            var start = history.Days[0].Window.StartUtcSeconds;
            var anniversary = ToUtc(Wall(start, history.Calendar).AddYears(1), history.Calendar);
            if (anniversary <= history.Now)
                earned.Add(new Achievement(AchievementKind.Anniversary, "1", null, 1, anniversary));
        }
        var founding = history.Days.FirstOrDefault(day =>
            day.Day.Date.Year == FoundingYear && day.IsActive);
        if (founding is not null)
            earned.Add(new Achievement(AchievementKind.FoundingYear,
                FoundingYear.ToString(CultureInfo.InvariantCulture), null, 1, founding.Window.StartUtcSeconds));
        var activeByYear = new Dictionary<int, int>();
        foreach (var day in history.Days)
        {
            if (!day.IsActive) continue;
            var count = activeByYear.TryGetValue(day.Day.Date.Year, out var held) ? held : 0;
            activeByYear[day.Day.Date.Year] = count + 1;
            if (count + 1 == YearOfBuildingDays)
                earned.Add(new Achievement(AchievementKind.YearOfBuilding,
                    day.Day.Date.Year.ToString(CultureInfo.InvariantCulture), null, YearOfBuildingDays,
                    day.Window.StartUtcSeconds));
        }
        return earned;
    }

    private static DateTime Wall(long instant, LocalCalendar calendar) =>
        TimeZoneInfo.ConvertTime(DateTimeOffset.FromUnixTimeSeconds(instant), calendar.Zone).DateTime;

    private static long ToUtc(DateTime wall, LocalCalendar calendar) =>
        (long)TimeZoneInfo.ConvertTimeToUtc(wall, calendar.Zone).Subtract(DateTime.UnixEpoch).TotalSeconds;
}

/// <summary>How far a habit medal not yet earned has come.</summary>
public sealed record AchievementProgress(AchievementBadge Badge, long Current, long Target)
{
    public double Fraction => Target > 0 ? Math.Min(1, (double)Current / Target) : 0;
}

public static class AchievementProgressExtensions
{
    /// <summary>The next medal on each habit ladder, with how far it has
    /// come. Volume, sessions and range ladders are left out on purpose;
    /// see <see cref="AchievementCategoryExtensions.IsHabit"/>.</summary>
    public static IReadOnlyList<AchievementProgress> Next(
        AchievementHistory history, IReadOnlyList<Achievement> earned,
        IReadOnlyList<AchievementBadge> catalogue)
    {
        var streaks = new Streaks(history.Days);
        long savedNanos = 0;
        foreach (var day in history.Days)
        {
            var value = day.Totals.CacheSavings.Saved.Value;
            savedNanos = savedNanos > long.MaxValue - value
                ? (value >= 0 ? long.MaxValue : long.MinValue)
                : savedNanos + value;
        }
        var savedDollars = savedNanos / Nanodollars.PerDollar;
        var runs = new Dictionary<string, long>();
        long steadyRun = 0;
        foreach (var cycle in history.ClosedCycles)
        {
            var series = $"{cycle.Provider}:{cycle.Key}";
            if (cycle.Peak >= QuotaThresholds.Exhausted)
                runs[series] = 0;
            else if (cycle.Peak >= Achievements.BusyWindow)
            {
                runs.TryGetValue(series, out var held);
                runs[series] = held + 1;
            }
            steadyRun = runs.Count > 0 ? runs.Values.Max() : 0;
        }
        var currents = new Dictionary<AchievementKind, long>
        {
            [AchievementKind.Streak] = streaks.Current,
            [AchievementKind.CacheSavings] = savedDollars,
            [AchievementKind.SteadyHand] = steadyRun,
        };
        var progress = new List<AchievementProgress>();
        foreach (var (kind, value) in currents)
        {
            var earnedTiers = earned.Where(achievement => achievement.Kind == kind)
                .Select(achievement => achievement.Tier).ToHashSet();
            var badge = catalogue.FirstOrDefault(candidate =>
                candidate.Kind == kind && !earnedTiers.Contains(candidate.Tier ?? ""));
            if (badge?.Threshold is not long target)
                continue;
            progress.Add(new AchievementProgress(badge, value, target));
        }
        return progress.OrderByDescending(item => item.Fraction).ToList();
    }
}

/// <summary>Personal bests. Observations, never medals: a bigger day is
/// not an accomplishment in a spend monitor.</summary>
public sealed record PersonalRecords
{
    public sealed record Record(long Value, LocalDay On);

    public Record? BiggestDay { get; }
    public Record? BiggestWeek { get; }
    /// <summary>Seconds, under the marathon ceiling so a resumed
    /// conversation does not count.</summary>
    public Record? LongestSession { get; }
    public Record? LongestStreak { get; }
    public Record? MostSessionsInADay { get; }

    public PersonalRecords(AchievementHistory history)
    {
        var days = history.Days;
        var biggest = days.Count > 0
            ? days.Aggregate((a, b) => b.Totals.Tokens.Processed > a.Totals.Tokens.Processed ? b : a)
            : null;
        BiggestDay = biggest is not null && biggest.Totals.Tokens.Processed > 0
            ? new Record(biggest.Totals.Tokens.Processed, biggest.Day)
            : null;

        var weeks = new Dictionary<TimeWindow, long>();
        foreach (var day in days)
        {
            var week = history.Calendar.WeekContaining(day.Window.StartUtcSeconds);
            weeks.TryGetValue(week, out var held);
            weeks[week] = held + day.Totals.Tokens.Processed;
        }
        if (weeks.Count > 0)
        {
            var bestWeek = weeks.Aggregate((a, b) => b.Value > a.Value ? b : a);
            BiggestWeek = bestWeek.Value > 0
                ? new Record(bestWeek.Value,
                    history.Calendar.DayContaining(bestWeek.Key.StartUtcSeconds))
                : null;
        }

        Record? longest = null;
        foreach (var session in history.Sessions)
        {
            if (session.EndedAt is not long end) continue;
            var length = end - session.StartedAt;
            if (length <= 0 || length > Achievements.MarathonCeiling) continue;
            if (longest is not Record held || length > held.Value)
                longest = new Record(length,
                    history.Calendar.DayContaining(session.StartedAt));
        }
        LongestSession = longest;

        var streaks = new Streaks(days);
        LongestStreak = streaks.Best is StreakRun best
            ? new Record(best.Length, best.End)
            : null;

        var busiest = days.Count > 0
            ? days.Aggregate((a, b) => b.Sessions > a.Sessions ? b : a)
            : null;
        MostSessionsInADay = busiest is not null && busiest.Sessions > 0
            ? new Record(busiest.Sessions, busiest.Day)
            : null;
    }
}
