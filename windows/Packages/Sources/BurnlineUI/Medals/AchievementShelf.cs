//
//  AchievementShelf.cs
//  Burnline (Windows port)
//
//  Copyright (C) 2026 Challapalli Harshavardhan Reddy
//  Licensed under the GNU Affero General Public License v3. See LICENSE and NOTICE.
//

using System.Globalization;
using BurnlineCore.Models;
using BurnlineCore.Time;
using BurnlineServices.Aggregation;

namespace BurnlineUI.Medals;

/// <summary>
/// The achievements page's state: the whole shelf, what has been earned on
/// it, how far each habit has come, and the climb's streak runs. Every
/// match is made once here rather than by each tile that asks.
/// </summary>
public sealed class AchievementShelf
{
    /// <summary>The shelves in the order the page shows them. Monthly
    /// challenges have their own card.</summary>
    public static IReadOnlyList<AchievementCategory> Categories { get; } =
    [
        AchievementCategory.Volume,
        AchievementCategory.Landmarks,
        AchievementCategory.Streaks,
        AchievementCategory.Efficiency,
        AchievementCategory.Pacing,
        AchievementCategory.Sessions,
        AchievementCategory.Explorer,
        AchievementCategory.Repeatable,
        AchievementCategory.Limited,
    ];

    public IReadOnlyList<AchievementBadge> Catalogue { get; }
    public IReadOnlyList<Achievement> Achievements { get; }
    public IReadOnlyList<AchievementProgress> Progress { get; }
    public MonthlyChallenge? Challenge { get; }
    /// <summary>Every streak run, for how often each streak medal was
    /// reached.</summary>
    public IReadOnlyList<StreakRun> StreakRuns { get; }

    private readonly Dictionary<AchievementBadge, List<Achievement>> earnedByBadge = [];
    private readonly Dictionary<Achievement, AchievementBadge> badgeByAchievement = [];

    public AchievementShelf(ActivitySnapshot snapshot)
    {
        Catalogue = snapshot.Catalogue;
        Achievements = snapshot.Achievements;
        Progress = snapshot.Progress;
        Challenge = snapshot.Challenge;
        StreakRuns = snapshot.Streaks.Runs;
        foreach (var achievement in Achievements)
        {
            var badge = Catalogue.FirstOrDefault(b => b.Matches(achievement));
            if (badge is null)
                continue;
            badgeByAchievement[achievement] = badge;
            if (!earnedByBadge.TryGetValue(badge, out var list))
                earnedByBadge[badge] = list = [];
            list.Add(achievement);
        }
    }

    public IReadOnlyList<AchievementBadge> Badges(AchievementCategory category) =>
        Catalogue.Where(b => b.Category == category).ToList();

    /// <summary>Every time <paramref name="badge"/> was earned, oldest
    /// first.</summary>
    public IReadOnlyList<Achievement> Earned(AchievementBadge badge) =>
        earnedByBadge.TryGetValue(badge, out var list) ? list : [];

    /// <summary>How many separate streaks reached a streak medal's length.
    /// The medal is awarded once, the first time; this counts every run
    /// since.</summary>
    public int Reached(AchievementBadge badge) =>
        badge.Kind == AchievementKind.Streak && badge.Threshold is long days
            ? StreakRuns.Count(run => run.Length >= days)
            : 0;

    /// <summary>The longest streak, in days.</summary>
    public int LongestStreak => StreakRuns.Count == 0 ? 0 : StreakRuns.Max(run => run.Length);

    /// <summary>What an earned medal is made of: "Gold II", or a monthly
    /// medal's stone.</summary>
    public string Material(AchievementBadge badge) =>
        (badge.Stone is int stone ? MetalPalette.StoneName(stone) : null) ?? badge.MetalName;

    public AchievementProgress? ProgressOf(AchievementBadge badge) =>
        Progress.FirstOrDefault(p => p.Badge == badge);

    public AchievementBadge? BadgeFor(Achievement achievement) =>
        badgeByAchievement.GetValueOrDefault(achievement);

    public int EarnedCount => Catalogue.Count(b => Earned(b).Count > 0);

    /// <summary>Medals earned by metal, the repeatable ones counted each
    /// time, in metal order; metals with none are left out.</summary>
    public IReadOnlyList<(Metal Metal, int Count)> Tally()
    {
        var tally = new List<(Metal Metal, int Count)>();
        foreach (var metal in Enum.GetValues<Metal>())
        {
            var count = Achievements.Count(a => BadgeFor(a)?.Metal == metal);
            if (count > 0)
                tally.Add((metal, count));
        }
        return tally;
    }

    /// <summary>What an earned instance is called: a repeatable one names
    /// its period.</summary>
    public string Title(Achievement achievement)
    {
        var badge = BadgeFor(achievement);
        if (badge is null)
            return achievement.Kind.Raw();
        return achievement.Kind switch
        {
            AchievementKind.Monthly =>
                $"{badge.Title} · {AchievementText.Month(achievement.Tier) ?? achievement.Tier}",
            AchievementKind.PerfectWeek or AchievementKind.HotCache =>
                $"{badge.Title} · week of {AchievementText.Day(achievement.Tier) ?? achievement.Tier}",
            AchievementKind.YearOfBuilding => $"{badge.Title} · {achievement.Tier}",
            _ => badge.Title,
        };
    }

    /// <summary>
    /// <paramref name="shown"/> of <paramref name="badges"/> around the first
    /// not yet earned: half of them the latest earned before it, the rest the
    /// next to reach, slid to stay in range, so a shelf opens where the climb
    /// stands.
    /// </summary>
    public static IReadOnlyList<AchievementBadge> Window(
        IReadOnlyList<AchievementBadge> badges, int shown, Func<AchievementBadge, bool> earned)
    {
        if (badges.Count <= shown)
            return badges;
        var frontier = badges.Count;
        for (var index = 0; index < badges.Count; index++)
        {
            if (!earned(badges[index]))
            {
                frontier = index;
                break;
            }
        }
        var start = Math.Max(0, Math.Min(frontier - shown / 2, badges.Count - shown));
        return badges.Skip(start).Take(shown).ToList();
    }
}

/// <summary>The month, day and date wording the achievements page uses.</summary>
public static class AchievementText
{
    /// <summary>"2026-11" as "November 2026"; null when the tier is not a
    /// month.</summary>
    public static string? Month(string tier)
    {
        var parts = tier.Split('-');
        if (parts.Length != 2
            || !int.TryParse(parts[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out var year)
            || !int.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out var month)
            || month is < 1 or > 12)
            return null;
        return $"{CultureInfo.CurrentCulture.DateTimeFormat.MonthNames[month - 1]} {year}";
    }

    /// <summary>"2026-11-02" as "2 Nov"; null when the tier is not a day.
    /// A day past the month's end normalises as Foundation's calendar does.
    /// </summary>
    public static string? Day(string tier)
    {
        var parts = tier.Split('-');
        if (parts.Length != 3
            || !int.TryParse(parts[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out var year)
            || !int.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out var month)
            || !int.TryParse(parts[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out var day)
            || month is < 1 or > 12
            || day < 1)
            return null;
        try
        {
            return new DateTime(year, month, 1)
                .AddDays(day - 1)
                .ToString("d MMM", CultureInfo.CurrentCulture);
        }
        catch (ArgumentOutOfRangeException)
        {
            return null;
        }
    }

    /// <summary>An instant as its local date: "Nov 2, 2026".</summary>
    public static string Date(long instantSeconds, LocalCalendar calendar) =>
        TimeZoneInfo.ConvertTime(DateTimeOffset.FromUnixTimeSeconds(instantSeconds), calendar.Zone)
            .DateTime.ToString("MMM d, yyyy", CultureInfo.CurrentCulture);
}

/// <summary>The medals an import found in a history the user already had.</summary>
public static class FoundMedals
{
    /// <summary>How many are shown before the rest are counted.</summary>
    public const int Shown = 4;

    /// <summary>
    /// The <paramref name="count"/> most significant of <paramref name="found"/>:
    /// the finest metal, then the higher grade, then the latest, taking one
    /// from each category before a second from any, so a history of many
    /// streaks still shows its range.
    /// </summary>
    public static IReadOnlyList<(Achievement Achievement, AchievementBadge Badge)> Significant(
        IReadOnlyList<Achievement> found, IReadOnlyList<AchievementBadge> catalogue, int count)
    {
        var matched = new List<(Achievement Achievement, AchievementBadge Badge)>();
        foreach (var achievement in found)
        {
            var badge = catalogue.FirstOrDefault(b => b.Matches(achievement));
            if (badge is not null)
                matched.Add((achievement, badge));
        }
        matched.Sort(static (a, b) =>
        {
            if (a.Badge.Metal != b.Badge.Metal)
                return b.Badge.Metal.CompareTo(a.Badge.Metal);
            var gradeA = a.Badge.Grade ?? 0;
            var gradeB = b.Badge.Grade ?? 0;
            if (gradeA != gradeB)
                return gradeB.CompareTo(gradeA);
            return b.Achievement.AwardedAt.CompareTo(a.Achievement.AwardedAt);
        });
        var picked = new List<(Achievement Achievement, AchievementBadge Badge)>();
        var categories = new HashSet<AchievementCategory>();
        foreach (var medal in matched)
        {
            if (picked.Count >= count)
                break;
            if (categories.Add(medal.Badge.Category))
                picked.Add(medal);
        }
        foreach (var medal in matched)
        {
            if (picked.Count >= count)
                break;
            if (!picked.Any(p => p.Badge.Id == medal.Badge.Id))
                picked.Add(medal);
        }
        return picked;
    }
}
