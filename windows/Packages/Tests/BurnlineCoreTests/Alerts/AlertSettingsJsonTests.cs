//
//  AlertSettingsJsonTests.cs
//  Burnline (Windows port)
//
//  Copyright (C) 2026 Challapalli Harshavardhan Reddy
//  Licensed under the GNU Affero General Public License v3. See LICENSE and NOTICE.
//

using System.Text;
using BurnlineCore.Money;
using BurnlineCore.Models;
using BurnlineCore.Providers;
using Xunit;

namespace BurnlineCoreTests.Alerts;

public sealed class AlertSettingsJsonTests
{
    [Fact]
    public void a_full_document_round_trips_field_by_field()
    {
        var settings = new AlertSettings(
            Thresholds: new Dictionary<AlertSettings.Target, IReadOnlyList<double>>
            {
                [new AlertSettings.Target(ProviderKeys.Codex, QuotaWindowKind.Weekly)] = [50.0, 95.0],
                [new AlertSettings.Target(ProviderKeys.ClaudeCode, QuotaWindowKind.FiveHour)] = [90.0],
            },
            LimitReached: false, AvailableAgain: false, ProviderResets: false, BurnRate: false,
            BankedResets: false, DailySpend: new Nanodollars(5 * Nanodollars.PerDollar),
            WeeklySpend: new Nanodollars(25 * Nanodollars.PerDollar), Milestones: false, Achievements: false);

        var decoded = AlertSettingsJson.Decode(AlertSettingsJson.Encode(settings));

        // The thresholds dictionary is read back as its own instance, so
        // the comparison is per rule, not by record equality.
        Assert.NotNull(decoded.Thresholds);
        Assert.Equal(2, decoded.Thresholds.Count);
        Assert.Equal([50.0, 95.0],
            decoded.Thresholds[new AlertSettings.Target(ProviderKeys.Codex, QuotaWindowKind.Weekly)]);
        Assert.Equal([90.0],
            decoded.Thresholds[new AlertSettings.Target(ProviderKeys.ClaudeCode, QuotaWindowKind.FiveHour)]);
        Assert.False(decoded.LimitReached);
        Assert.False(decoded.AvailableAgain);
        Assert.False(decoded.ProviderResets);
        Assert.False(decoded.BurnRate);
        Assert.False(decoded.BankedResets);
        Assert.Equal(new Nanodollars(5 * Nanodollars.PerDollar), decoded.DailySpend);
        Assert.Equal(new Nanodollars(25 * Nanodollars.PerDollar), decoded.WeeklySpend);
        Assert.False(decoded.Milestones);
        Assert.False(decoded.Achievements);
    }

    [Fact]
    public void an_older_document_with_fewer_fields_keeps_its_choices_and_takes_defaults()
    {
        var decoded = AlertSettingsJson.Decode(
            """{"limitReached": false, "dailySpendNanos": 5000000000}"""u8);

        Assert.Null(decoded.Thresholds);
        Assert.False(decoded.LimitReached);
        Assert.True(decoded.AvailableAgain);
        Assert.True(decoded.ProviderResets);
        Assert.True(decoded.BurnRate);
        Assert.True(decoded.BankedResets);
        Assert.Equal(new Nanodollars(5 * Nanodollars.PerDollar), decoded.DailySpend);
        Assert.Null(decoded.WeeklySpend);
        Assert.True(decoded.Milestones);
        Assert.True(decoded.Achievements);
    }

    [Fact]
    public void a_rule_this_build_does_not_understand_fails_the_whole_read()
    {
        // An unknown provider or window kind is not one of the user's
        // choices with a gap in it; the file is not one this build reads.
        var decoded = AlertSettingsJson.Decode(
            """{"limitReached": false, "thresholds": [{"provider": "cursor", "kind": "weekly", "percents": [50]}]}"""u8);

        Assert.Null(decoded.Thresholds);
        Assert.True(decoded.LimitReached);

        var kind = AlertSettingsJson.Decode(
            """{"thresholds": [{"provider": "codex", "kind": "decade", "percents": [50]}]}"""u8);
        Assert.Null(kind.Thresholds);
    }

    [Fact]
    public void a_file_that_cannot_be_read_leaves_the_defaults_in_place()
    {
        var decoded = AlertSettingsJson.Decode("{ this is not settings"u8);
        Assert.Equal(new AlertSettings(), decoded);
        Assert.True(decoded.LimitReached);
        Assert.Null(decoded.DailySpend);
    }

    [Fact]
    public void the_encoded_document_sorts_its_rules_so_the_file_is_stable()
    {
        var settings = new AlertSettings(
            Thresholds: new Dictionary<AlertSettings.Target, IReadOnlyList<double>>
            {
                [new AlertSettings.Target(ProviderKeys.Codex, QuotaWindowKind.Weekly)] = [50.0],
                [new AlertSettings.Target(ProviderKeys.ClaudeCode, QuotaWindowKind.FiveHour)] = [90.0],
            },
            LimitReached: true, AvailableAgain: true, ProviderResets: true, BurnRate: true,
            BankedResets: true, DailySpend: null, WeeklySpend: null, Milestones: true, Achievements: true);

        var text = Encoding.UTF8.GetString(AlertSettingsJson.Encode(settings));
        var claude = text.IndexOf("claude_code", StringComparison.Ordinal);
        var codex = text.IndexOf("codex", StringComparison.Ordinal);
        Assert.True(claude >= 0 && codex > claude, text);
    }
}
