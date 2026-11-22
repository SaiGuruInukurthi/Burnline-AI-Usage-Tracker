//
//  AlertPlannerTests.cs
//  Burnline (Windows port)
//
//  Copyright (C) 2026 Challapalli Harshavardhan Reddy
//  Licensed under the GNU Affero General Public License v3. See LICENSE and NOTICE.
//

using System.Globalization;
using BurnlineCore.Money;
using BurnlineCore.Models;
using BurnlineCore.Providers;
using BurnlineCore.Quota;
using BurnlineCore.Time;
using Xunit;

namespace BurnlineCoreTests.Alerts;

public sealed class AlertPlannerTests
{
    /// <summary>Sunday 22 November 2026, 12:00 UTC.</summary>
    private const long Now = 1_795_305_600;

    private static readonly LocalCalendar Calendar = new(TimeZoneInfo.Utc);
    private static readonly CultureInfo Culture = CultureInfo.GetCultureInfo("en-US");
    private static readonly AlertPlanner Planner = new(new AlertSettings(), Calendar, Culture);

    private static QuotaSnapshot Window(double percent, string key = "codex.weekly", string name = "Weekly",
        long? windowStart = null, long? resetAt = null, string provider = ProviderKeys.Codex,
        QuotaScope scope = QuotaScope.Surface, long? observedAt = null) => new(
        provider, key, name, scope, observedAt ?? Now,
        Used: null, Remaining: null, Limit: null, Unit: "percent",
        PercentageUsed: percent, WindowStartedAtSeconds: windowStart, ResetAtSeconds: resetAt,
        Status: QuotaColumns.ForPercent(percent), Source: "app-server");

    private static ProviderQuotaState State(IReadOnlyList<QuotaSnapshot> windows, long now,
        IReadOnlyList<BankedReset>? banked = null, string provider = ProviderKeys.Codex) => new(
        provider, "Pro", windows, banked ?? [], QuotaHealth.Ok, now,
        new Dictionary<string, BurnRateOutcome>());

    private static Dictionary<string, QuotaSnapshot> Previous(params QuotaSnapshot[] windows) =>
        windows.ToDictionary(window => window.Key);

    private static readonly IReadOnlyList<QuotaEvent> NoEvents = [];

    // C# collection expressions cannot construct an IReadOnlyDictionary
    // parameter, so the empty ones are named.
    private static readonly IReadOnlyDictionary<string, QuotaSnapshot> NoPrevious =
        new Dictionary<string, QuotaSnapshot>();
    private static readonly IReadOnlyDictionary<string, BurnRate> NoRates =
        new Dictionary<string, BurnRate>();

    private static IReadOnlyList<QuotaEvent> ResetOf(QuotaSnapshot window, ResetCause cause) =>
        [new QuotaEvent.WindowReset(window.Provider, window.Key, window.CycleToken, cause)];

    [Fact]
    public void a_stale_reading_alerts_nothing_EC_Q3()
    {
        var state = State([Window(76, resetAt: Now + 172_800)], Now - 3_600);
        var alerts = Planner.QuotaAlerts(NoPrevious, state, NoEvents, NoRates, Now, []);
        Assert.Empty(alerts);
    }

    [Fact]
    public void a_provider_reset_is_announced_with_the_figure_it_reset_to()
    {
        var before = Window(30, resetAt: Now - 60);
        var after = Window(5, resetAt: Now + 86_400, windowStart: Now - 3_600);
        var alerts = Planner.QuotaAlerts(Previous(before), State([after], Now), ResetOf(before, ResetCause.Provider),
            NoRates, Now, []);

        var alert = Assert.Single(alerts);
        Assert.Equal(AlertKind.ProviderReset, alert.Key.Kind);
        Assert.Equal("OpenAI reset your Codex weekly usage", alert.Title);
        Assert.Equal("The window is back to 5% early, and no banked reset was spent.", alert.Body);
        Assert.Equal($"codex:codex.weekly:{Now - 3_600}", alert.Key.CycleToken);
    }

    [Fact]
    public void a_provider_reset_that_unblocked_the_window_says_the_user_can_use_it_again()
    {
        var before = Window(100, resetAt: Now - 60);
        var after = Window(5, resetAt: Now + 86_400, windowStart: Now - 3_600);
        var alerts = Planner.QuotaAlerts(Previous(before), State([after], Now), ResetOf(before, ResetCause.Provider),
            NoRates, Now, []);

        var alert = Assert.Single(alerts);
        Assert.Equal("You can use Codex again. The window is back to 5% early, and no banked reset was spent.",
            alert.Body);
    }

    [Fact]
    public void a_provider_reset_of_a_nearly_empty_window_is_not_worth_saying()
    {
        var before = Window(20, resetAt: Now - 60);
        var after = Window(5, resetAt: Now + 86_400, windowStart: Now - 3_600);
        var alerts = Planner.QuotaAlerts(Previous(before), State([after], Now), ResetOf(before, ResetCause.Provider),
            NoRates, Now, []);
        Assert.Empty(alerts);
    }

    [Fact]
    public void provider_resets_turned_off_fall_back_to_available_again_when_the_window_had_blocked()
    {
        var settings = new AlertSettings() with { ProviderResets = false };
        var planner = new AlertPlanner(settings, Calendar, Culture);
        var before = Window(100, resetAt: Now - 60);
        var after = Window(5, resetAt: Now + 86_400, windowStart: Now - 3_600);
        var alerts = planner.QuotaAlerts(Previous(before), State([after], Now),
            ResetOf(before, ResetCause.Provider), NoRates, Now, []);

        var alert = Assert.Single(alerts);
        Assert.Equal(AlertKind.AvailableAgain, alert.Key.Kind);
        Assert.Equal("Codex is available again", alert.Title);
        Assert.Equal("Your weekly allowance has reset.", alert.Body);
    }

    [Fact]
    public void a_threshold_crossing_is_worded_with_the_windows_name_and_its_countdown()
    {
        var window = Window(76, resetAt: Now + 2 * 86_400, windowStart: Now - 3_600);
        var alerts = Planner.QuotaAlerts(NoPrevious, State([window], Now), NoEvents, NoRates, Now, []);

        var alert = Assert.Single(alerts);
        Assert.Equal("Codex weekly usage reached 75%", alert.Title);
        Assert.Equal("Resets in 2d.", alert.Body);
        Assert.False(alert.Silent);
        Assert.Equal(75.0, alert.Key.Threshold);
        Assert.Equal($"codex:codex.weekly:{Now - 3_600}", alert.Key.CycleToken);
    }

    [Fact]
    public void the_same_read_crossing_several_thresholds_speaks_once_for_the_highest()
    {
        var window = Window(100, resetAt: Now + 2 * 86_400, windowStart: Now - 3_600);
        var alerts = Planner.QuotaAlerts(NoPrevious, State([window], Now), NoEvents, NoRates, Now, []);

        Assert.Equal(3, alerts.Count);
        Assert.All(alerts.Where(alert => alert.Key.Kind == AlertKind.Threshold), alert => Assert.True(alert.Silent));
        var limit = Assert.Single(alerts, alert => alert.Key.Kind == AlertKind.LimitReached);
        Assert.False(limit.Silent);
        Assert.Equal("Codex usage limit reached", limit.Title);
        Assert.Equal("Your weekly window is expected to reset on Tue 12:00 AM.", limit.Body);
    }

    [Fact]
    public void a_window_at_its_limit_with_no_reset_time_says_so()
    {
        var window = Window(100, windowStart: Now - 3_600);
        var alerts = Planner.QuotaAlerts(NoPrevious, State([window], Now), NoEvents, NoRates, Now, []);

        var limit = Assert.Single(alerts, alert => alert.Key.Kind == AlertKind.LimitReached);
        Assert.Equal("Your weekly window has no reset time yet.", limit.Body);
    }

    [Fact]
    public void a_held_banked_reset_speaks_for_a_nearly_exhausted_window()
    {
        var window = Window(95, resetAt: Now + 86_400, windowStart: Now - 3_600);
        var held = new BankedReset(ProviderKeys.Codex, "r1", null, Now, Now + 86_400, null,
            BankedResetStatus.Held, "credits", Now);
        var alerts = Planner.QuotaAlerts(NoPrevious, State([window], Now, [held]), NoEvents, NoRates, Now, []);

        // The banked-reset alert and the two crossed thresholds, of which
        // only the banked-reset one speaks.
        Assert.Equal(3, alerts.Count);
        var useful = Assert.Single(alerts, alert => alert.Key.Kind == AlertKind.BankedResetUseful);
        Assert.False(useful.Silent);
        Assert.Equal("Codex weekly limit nearly reached", useful.Title);
        Assert.Equal("You have a banked reset available until 12:00 AM tomorrow.", useful.Body);
        Assert.All(alerts.Where(alert => alert.Key.Kind != AlertKind.BankedResetUseful),
            alert => Assert.True(alert.Silent));
    }

    [Fact]
    public void two_held_banked_resets_speak_together_with_the_firsts_expiry()
    {
        var window = Window(100, resetAt: Now + 86_400, windowStart: Now - 3_600);
        var banked = new[]
        {
            new BankedReset(ProviderKeys.Codex, "r1", null, Now, Now + 86_400, null,
                BankedResetStatus.Held, "credits", Now),
            new BankedReset(ProviderKeys.Codex, "r2", null, Now, Now + 2 * 86_400, null,
                BankedResetStatus.Held, "credits", Now),
        };
        var alerts = Planner.QuotaAlerts(NoPrevious, State([window], Now, banked), NoEvents, NoRates, Now, []);

        var useful = Assert.Single(alerts, alert => alert.Key.Kind == AlertKind.BankedResetUseful);
        Assert.Equal("You have 2 banked resets available; the first lasts until 12:00 AM tomorrow.",
            useful.Body);
    }

    [Fact]
    public void a_banked_reset_about_to_expire_is_reminded_once_per_expiry()
    {
        var window = Window(10, resetAt: Now + 86_400, windowStart: Now - 3_600);
        var held = new BankedReset(ProviderKeys.Codex, "r1", null, Now, Now + 11 * 3_600, null,
            BankedResetStatus.Held, "credits", Now);
        var alerts = Planner.QuotaAlerts(NoPrevious, State([window], Now, [held]), NoEvents, NoRates, Now, []);

        var alert = Assert.Single(alerts);
        Assert.Equal(AlertKind.BankedResetExpiring, alert.Key.Kind);
        Assert.Equal("Your banked Codex reset expires in 11h", alert.Title);
        Assert.Equal("Unused, it is lost at 11:00 AM.", alert.Body);
        Assert.Equal($"expires:{Now + 11 * 3_600}", alert.Key.CycleToken);
    }

    [Fact]
    public void several_banked_resets_ending_together_get_one_reminder()
    {
        var window = Window(10, resetAt: Now + 86_400, windowStart: Now - 3_600);
        var expiry = Now + 11 * 3_600;
        var banked = new[]
        {
            new BankedReset(ProviderKeys.Codex, "r1", null, Now, expiry, null,
                BankedResetStatus.Held, "credits", Now),
            new BankedReset(ProviderKeys.Codex, "r2", null, Now, expiry, null,
                BankedResetStatus.Held, "credits", Now),
        };
        var alerts = Planner.QuotaAlerts(NoPrevious, State([window], Now, banked), NoEvents, NoRates, Now, []);

        var alert = Assert.Single(alerts);
        Assert.Equal("Your 2 banked Codex resets expire in 11h", alert.Title);
        Assert.Equal("Unused, they are lost at 11:00 AM.", alert.Body);
    }

    [Fact]
    public void a_burn_rate_projected_to_run_out_early_is_warned_with_its_lead()
    {
        var window = Window(60, resetAt: Now + 7_200, windowStart: Now - 3_600);
        var rate = new BurnRate(60, BurnRateBasis.Recent, 60, Now, Now + 7_200, Now + 4_320);
        var alerts = Planner.QuotaAlerts(NoPrevious, State([window], Now), NoEvents,
            new Dictionary<string, BurnRate> { ["codex.weekly"] = rate }, Now, []);

        var alert = Assert.Single(alerts);
        Assert.Equal(AlertKind.BurnRate, alert.Key.Kind);
        Assert.Equal("Codex usage is rising quickly", alert.Title);
        Assert.Equal("At the current rate, your weekly allowance may run out about 48 minutes before reset.",
            alert.Body);
    }

    [Fact]
    public void a_window_average_pace_is_not_called_a_rise()
    {
        var window = Window(60, resetAt: Now + 7_200, windowStart: Now - 3_600);
        var rate = new BurnRate(60, BurnRateBasis.Window, 60, Now, Now + 7_200, Now + 4_320);
        var alerts = Planner.QuotaAlerts(NoPrevious, State([window], Now), NoEvents,
            new Dictionary<string, BurnRate> { ["codex.weekly"] = rate }, Now, []);

        var alert = Assert.Single(alerts);
        Assert.Equal("Codex usage is on pace to run out", alert.Title);
        Assert.Equal("At this window's pace so far, your weekly allowance may run out about 48 minutes before reset.",
            alert.Body);
    }

    [Fact]
    public void burn_rate_warnings_hold_their_floor_their_lead_and_their_once()
    {
        var quiet = Window(40, resetAt: Now + 7_200, windowStart: Now - 3_600);
        var rate = new BurnRate(60, BurnRateBasis.Recent, 60, Now, Now + 7_200, Now + 4_320);
        Assert.Empty(Planner.QuotaAlerts(NoPrevious, State([quiet], Now), NoEvents,
            new Dictionary<string, BurnRate> { ["codex.weekly"] = rate }, Now, []));

        // Too little lead before the reset is not worth a warning.
        var soon = Window(60, resetAt: Now + 600, windowStart: Now - 3_600);
        var shortLead = new BurnRate(60, BurnRateBasis.Recent, 60, Now, Now + 600, Now + 200);
        Assert.Empty(Planner.QuotaAlerts(NoPrevious, State([soon], Now), NoEvents,
            new Dictionary<string, BurnRate> { ["codex.weekly"] = shortLead }, Now, []));

        // An exhausted window is beyond warning.
        var spent = Window(100, resetAt: Now + 7_200, windowStart: Now - 3_600);
        Assert.DoesNotContain(Planner.QuotaAlerts(NoPrevious, State([spent], Now), NoEvents,
            new Dictionary<string, BurnRate> { ["codex.weekly"] = rate }, Now, []),
            alert => alert.Key.Kind == AlertKind.BurnRate);

        // And a warning fires once per window.
        var rising = Window(60, resetAt: Now + 7_200, windowStart: Now - 3_600);
        var fired = new HashSet<AlertKey>();
        Assert.Single(Planner.QuotaAlerts(NoPrevious, State([rising], Now), NoEvents,
            new Dictionary<string, BurnRate> { ["codex.weekly"] = rate }, Now, fired));
        Assert.DoesNotContain(Planner.QuotaAlerts(NoPrevious, State([rising], Now), NoEvents,
            new Dictionary<string, BurnRate> { ["codex.weekly"] = rate }, Now, fired),
            alert => alert.Key.Kind == AlertKind.BurnRate);
    }

    [Fact]
    public void EC_Q7_simultaneous_windows_keep_their_own_alert_state()
    {
        var fiveHour = Window(100, key: "codex.five_hour", name: "Five hour",
            resetAt: Now + 7_200, windowStart: Now - 1_800);
        var weekly = Window(76, resetAt: Now + 172_800, windowStart: Now - 3_600);
        var alerts = Planner.QuotaAlerts(NoPrevious, State([fiveHour, weekly], Now), NoEvents, NoRates, Now, []);

        // The five-hour window crossed all three thresholds, the weekly
        // one its first: four alerts, none suppressing the other window.
        Assert.Equal(4, alerts.Count);
        Assert.Contains(alerts, alert => alert.Key.QuotaKey == "codex.five_hour"
            && alert.Key.Kind == AlertKind.LimitReached);
        Assert.Contains(alerts, alert => alert.Key.QuotaKey == "codex.weekly"
            && alert.Key.Kind == AlertKind.Threshold && alert.Key.Threshold == 75.0);
    }

    [Fact]
    public void a_window_whose_reset_time_has_passed_without_a_fresh_read_alerts_nothing_EC_T6()
    {
        var window = Window(76, resetAt: Now - 60, windowStart: Now - 3_600);
        var rate = new BurnRate(60, BurnRateBasis.Recent, 60, Now, Now + 7_200, Now + 4_320);
        Assert.Empty(Planner.QuotaAlerts(NoPrevious, State([window], Now), NoEvents,
            new Dictionary<string, BurnRate> { ["codex.weekly"] = rate }, Now, []));
    }

    [Fact]
    public void a_window_observed_too_long_ago_alerts_nothing()
    {
        var window = Window(76, resetAt: Now + 172_800, windowStart: Now - 3_600, observedAt: Now - 3_600);
        Assert.Empty(Planner.QuotaAlerts(NoPrevious, State([window], Now), NoEvents, NoRates, Now, []));
    }

    [Fact]
    public void a_window_with_no_percentage_alerts_nothing()
    {
        var window = Window(76, resetAt: Now + 172_800, windowStart: Now - 3_600) with
        {
            PercentageUsed = null, Status = QuotaStatus.Unknown,
        };
        Assert.Empty(Planner.QuotaAlerts(NoPrevious, State([window], Now), NoEvents, NoRates, Now, []));
    }

    [Fact]
    public void EC_Q1_a_new_window_re_arms_its_thresholds()
    {
        var first = Window(76, resetAt: Now + 172_800, windowStart: Now - 7_200);
        var fired = new HashSet<AlertKey>();
        var firstAlerts = Planner.QuotaAlerts(NoPrevious, State([first], Now), NoEvents, NoRates, Now, fired);
        Assert.Single(firstAlerts);

        // The window reset: a new cycle token, thresholds re-armed.
        var second = Window(76, resetAt: Now + 172_800, windowStart: Now - 3_600);
        var secondAlerts = Planner.QuotaAlerts(Previous(first), State([second], Now),
            NoEvents, NoRates, Now, fired);
        var alert = Assert.Single(secondAlerts);
        Assert.Equal(75.0, alert.Key.Threshold);
        Assert.Equal($"codex:codex.weekly:{Now - 3_600}", alert.Key.CycleToken);
    }

    [Fact]
    public void hysteresis_re_arms_a_threshold_after_usage_falls_clear_of_it()
    {
        var fired = new HashSet<AlertKey>();
        var climbing = Window(76, resetAt: Now + 172_800, windowStart: Now - 3_600);
        Assert.Single(Planner.QuotaAlerts(NoPrevious, State([climbing], Now), NoEvents, NoRates, Now, fired));

        // A correction below the threshold minus its hysteresis clears the
        // window's memory of the crossing.
        var corrected = Window(69, resetAt: Now + 172_800, windowStart: Now - 3_600);
        Assert.Empty(Planner.QuotaAlerts(NoPrevious, State([corrected], Now), NoEvents, NoRates, Now, fired));
        Assert.DoesNotContain(new AlertKey(ProviderKeys.Codex, "codex.weekly", AlertKind.Threshold,
            75.0, $"codex:codex.weekly:{Now - 3_600}"), fired);

        // The second climb alerts again.
        var again = Window(76, resetAt: Now + 172_800, windowStart: Now - 3_600);
        Assert.Single(Planner.QuotaAlerts(NoPrevious, State([again], Now), NoEvents, NoRates, Now, fired));
    }

    [Fact]
    public void custom_thresholds_a_retired_limit_and_an_empty_rule_are_honoured()
    {
        var settings = new AlertSettings(
            Thresholds: new Dictionary<AlertSettings.Target, IReadOnlyList<double>>
            {
                [new AlertSettings.Target(ProviderKeys.Codex, QuotaWindowKind.Weekly)] = [50],
            },
            LimitReached: true, AvailableAgain: true, ProviderResets: true, BurnRate: true,
            BankedResets: true, DailySpend: null, WeeklySpend: null, Milestones: true, Achievements: true);
        Assert.Equal([50.0, 100.0], settings.ThresholdsFor(ProviderKeys.Codex, QuotaWindowKind.Weekly));

        var retired = settings with { LimitReached = false };
        Assert.Equal([50.0], retired.ThresholdsFor(ProviderKeys.Codex, QuotaWindowKind.Weekly));

        var empty = settings with
        {
            Thresholds = new Dictionary<AlertSettings.Target, IReadOnlyList<double>>
            {
                [new AlertSettings.Target(ProviderKeys.Codex, QuotaWindowKind.Weekly)] = [],
            },
        };
        empty = empty with { LimitReached = false };
        Assert.Empty(empty.ThresholdsFor(ProviderKeys.Codex, QuotaWindowKind.Weekly));
        var window = Window(76, resetAt: Now + 172_800, windowStart: Now - 3_600);
        var planner = new AlertPlanner(empty, Calendar, Culture);
        Assert.Empty(planner.QuotaAlerts(NoPrevious, State([window], Now), NoEvents, NoRates, Now, []));
    }

    [Theory]
    [InlineData(ProviderKeys.ClaudeCode, (int)QuotaScope.Account, "Claude weekly usage reached 75%")]
    [InlineData(ProviderKeys.ClaudeCode, (int)QuotaScope.Surface, "Claude Code weekly usage reached 75%")]
    [InlineData(ProviderKeys.Codex, (int)QuotaScope.Surface, "Codex weekly usage reached 75%")]
    public void labels_name_the_account_for_claude_and_the_tool_for_claude_code(
        string provider, int scope, string expectedTitle)
    {
        var window = Window(76, resetAt: Now + 172_800, windowStart: Now - 3_600,
            provider: provider, scope: (QuotaScope)scope);
        var alerts = Planner.QuotaAlerts(NoPrevious, State([window], Now, provider: provider), NoEvents, NoRates, Now, []);
        Assert.Equal(expectedTitle, Assert.Single(alerts).Title);
    }

    [Fact]
    public void window_kinds_list_a_providers_kinds_in_the_order_first_reported()
    {
        var windows = new[]
        {
            Window(10, key: "codex.five_hour", resetAt: Now + 600),
            Window(10, key: "codex.weekly", resetAt: Now + 172_800),
            Window(10, key: "codex.secondary", resetAt: Now + 600),
            Window(10, key: "gpt-5.five_hour", resetAt: Now + 600),
        };
        var state = State(windows, Now);
        Assert.Equal([QuotaWindowKind.FiveHour, QuotaWindowKind.Weekly, QuotaWindowKind.Other],
            state.WindowKinds());
    }

    [Fact]
    public void spend_alerts_word_the_days_and_the_weeks_cost_against_their_limits()
    {
        var settings = new AlertSettings() with
        {
            DailySpend = new Nanodollars(5 * Nanodollars.PerDollar),
            WeeklySpend = new Nanodollars(25 * Nanodollars.PerDollar),
        };
        var planner = new AlertPlanner(settings, Calendar, Culture);
        var fired = new HashSet<AlertKey>();
        var alerts = planner.SpendAlerts(
            new Nanodollars(6 * Nanodollars.PerDollar), new Nanodollars(30 * Nanodollars.PerDollar),
            Now, fired);

        Assert.Equal(2, alerts.Count);
        var day = Assert.Single(alerts, alert => alert.Key.Kind == AlertKind.DailySpend);
        Assert.Equal("Today's equivalent cost passed $5", day.Title);
        Assert.Equal("$6 so far at API prices.", day.Body);
        Assert.Equal("day:2026-11-22", day.Key.CycleToken);

        var week = Assert.Single(alerts, alert => alert.Key.Kind == AlertKind.WeeklySpend);
        Assert.Equal("This week's equivalent cost passed $25", week.Title);
        Assert.Equal("$30 so far at API prices.", week.Body);
        Assert.Equal("week:2026-11-22", week.Key.CycleToken);
    }

    [Fact]
    public void spend_alerts_say_cents_only_when_there_are_some()
    {
        var settings = new AlertSettings() with
        {
            DailySpend = new Nanodollars(5 * Nanodollars.PerDollar),
            WeeklySpend = null,
        };
        var planner = new AlertPlanner(settings, Calendar, Culture);
        var alerts = planner.SpendAlerts(
            new Nanodollars(6_500_000_000), new Nanodollars(0), Now, []);

        var day = Assert.Single(alerts);
        Assert.Equal("Today's equivalent cost passed $5", day.Title);
        Assert.Equal("$6.50 so far at API prices.", day.Body);
    }
}
