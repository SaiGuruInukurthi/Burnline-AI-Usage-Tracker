//
//  AlertSettingsStoreTests.cs
//  Burnline (Windows port)
//
//  Copyright (C) 2026 Challapalli Harshavardhan Reddy
//  Licensed under the GNU Affero General Public License v3. See LICENSE and NOTICE.
//

using BurnlineCore.Money;
using BurnlineCore.Models;
using BurnlineCore.Providers;
using BurnlineServices.Notifications;
using Xunit;

namespace BurnlineServicesTests.Notifications;

public sealed class AlertSettingsStoreTests
{
    [Fact]
    public void saved_settings_round_trip_through_the_file()
    {
        using var scratch = new TestDirectory();
        var path = Path.Combine(scratch.Root, "alerts.json");
        var store = new AlertSettingsStore(path);
        var settings = new AlertSettings(
            Thresholds: new Dictionary<AlertSettings.Target, IReadOnlyList<double>>
            {
                [new AlertSettings.Target(ProviderKeys.Codex, QuotaWindowKind.Weekly)] = [50.0],
            },
            LimitReached: false, AvailableAgain: true, ProviderResets: true, BurnRate: true,
            BankedResets: true, DailySpend: new Nanodollars(5 * Nanodollars.PerDollar),
            WeeklySpend: null, Milestones: true, Achievements: true);

        store.Save(settings);
        var loaded = store.Load();

        Assert.False(loaded.LimitReached);
        Assert.Equal([50.0],
            loaded.Thresholds![new AlertSettings.Target(ProviderKeys.Codex, QuotaWindowKind.Weekly)]);
        Assert.Equal(new Nanodollars(5 * Nanodollars.PerDollar), loaded.DailySpend);
        Assert.Null(loaded.WeeklySpend);
    }

    [Fact]
    public void a_missing_file_leaves_the_defaults_in_place()
    {
        using var scratch = new TestDirectory();
        var store = new AlertSettingsStore(Path.Combine(scratch.Root, "alerts.json"));

        Assert.Equal(new AlertSettings(), store.Load());
    }

    [Fact]
    public void an_unreadable_file_leaves_the_defaults_in_place()
    {
        using var scratch = new TestDirectory();
        var path = Path.Combine(scratch.Root, "alerts.json");
        File.WriteAllText(path, "{ not settings");
        var store = new AlertSettingsStore(path);

        Assert.Equal(new AlertSettings(), store.Load());
        Assert.True(store.Load().LimitReached);
    }
}
