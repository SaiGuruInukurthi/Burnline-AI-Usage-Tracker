//
//  AppSettingsStoreTests.cs
//  Burnline (Windows port)
//
//  Copyright (C) 2026 Challapalli Harshavardhan Reddy
//  Licensed under the GNU Affero General Public License v3. See LICENSE and NOTICE.
//

using BurnlineCore.Models;
using BurnlineCore.Providers;
using BurnlineServices.Settings;
using Xunit;

namespace BurnlineServicesTests.Settings;

public sealed class AppSettingsStoreTests : IDisposable
{
    private readonly TestDirectory scratch = new();

    private string SettingsFile => Path.Combine(scratch.Root, "settings.json");

    [Fact(DisplayName = "A missing file gives the defaults")]
    public void a_missing_file_gives_the_defaults()
    {
        var store = new AppSettingsStore(SettingsFile);

        var settings = store.Load();

        Assert.True(settings.PricingUpdates);
        Assert.Equal(DetailRetentionExtensions.Default, settings.Retention);
        Assert.Equal(HistoryRetentionExtensions.Default, settings.History);
        Assert.Equal(ProviderKeys.All, settings.Tracked);
        Assert.False(settings.ClaudeLogin);
        Assert.Null(settings.WeekStart);
        Assert.False(settings.Onboarded);
    }

    [Fact(DisplayName = "Every choice survives a save and the read back")]
    public void every_choice_survives_a_save_and_the_read_back()
    {
        var store = new AppSettingsStore(SettingsFile);
        var saved = new AppSettings
        {
            PricingUpdates = false,
            Retention = DetailRetention.NinetyDays,
            History = HistoryRetention.OneYear,
            Tracked = ["codex"],
            ClaudeLogin = true,
            WeekStart = DayOfWeek.Monday,
            Onboarded = true,
        };

        store.Save(saved);
        var loaded = store.Load();

        Assert.False(loaded.PricingUpdates);
        Assert.Equal(DetailRetention.NinetyDays, loaded.Retention);
        Assert.Equal(HistoryRetention.OneYear, loaded.History);
        Assert.Equal(["codex"], loaded.Tracked);
        Assert.True(loaded.ClaudeLogin);
        Assert.Equal(DayOfWeek.Monday, loaded.WeekStart);
        Assert.True(loaded.Onboarded);
    }

    [Fact(DisplayName = "An unreadable file gives the defaults")]
    public void an_unreadable_file_gives_the_defaults()
    {
        File.WriteAllText(SettingsFile, "{ not json");
        var store = new AppSettingsStore(SettingsFile);

        var settings = store.Load();

        Assert.True(settings.PricingUpdates);
        Assert.Equal(ProviderKeys.All, settings.Tracked);
    }

    [Fact(DisplayName = "An older file with fewer fields keeps its own choices and defaults the rest")]
    public void an_older_file_with_fewer_fields_keeps_its_own_choices()
    {
        File.WriteAllText(SettingsFile,
            """{"pricingUpdates":false,"tracked":["claude_code"]}""");
        var store = new AppSettingsStore(SettingsFile);

        var settings = store.Load();

        Assert.False(settings.PricingUpdates);
        Assert.Equal(["claude_code"], settings.Tracked);
        Assert.Equal(DetailRetentionExtensions.Default, settings.Retention);
        Assert.Equal(HistoryRetentionExtensions.Default, settings.History);
        Assert.False(settings.ClaudeLogin);
        Assert.Null(settings.WeekStart);
        Assert.False(settings.Onboarded);
    }

    [Fact(DisplayName = "An empty tracked list is the honest all of them, not none")]
    public void an_empty_tracked_list_is_the_honest_all_of_them()
    {
        File.WriteAllText(SettingsFile, """{"tracked":[]}""");
        var store = new AppSettingsStore(SettingsFile);

        var settings = store.Load();

        Assert.Equal(ProviderKeys.All, settings.Tracked);
    }

    [Fact(DisplayName = "An unknown retention or history falls back to the default rather than refusing the file")]
    public void an_unknown_retention_or_history_falls_back_to_the_default()
    {
        File.WriteAllText(SettingsFile,
            """{"detailRetentionDays":45,"historyYears":3}""");
        var store = new AppSettingsStore(SettingsFile);

        var settings = store.Load();

        Assert.Equal(DetailRetentionExtensions.Default, settings.Retention);
        Assert.Equal(HistoryRetentionExtensions.Default, settings.History);
    }

    [Fact(DisplayName = "The week starts on the named day, whatever its case")]
    public void the_week_starts_on_the_named_day_whatever_its_case()
    {
        File.WriteAllText(SettingsFile, """{"weekStart":"wednesday"}""");
        var store = new AppSettingsStore(SettingsFile);

        var settings = store.Load();

        Assert.Equal(DayOfWeek.Wednesday, settings.WeekStart);
    }

    [Fact(DisplayName = "An unknown day name leaves the culture's week intact")]
    public void an_unknown_day_name_leaves_the_cultures_week_intact()
    {
        File.WriteAllText(SettingsFile, """{"weekStart":"someday"}""");
        var store = new AppSettingsStore(SettingsFile);

        var settings = store.Load();

        Assert.Null(settings.WeekStart);
    }

    [Fact(DisplayName = "The saved file is the camelCase shape the backup already carries")]
    public void the_saved_file_is_the_camelcase_shape_the_backup_already_carries()
    {
        var bytes = AppSettingsStore.Encode(new AppSettings
        {
            Retention = DetailRetention.NinetyDays,
            History = HistoryRetention.OneYear,
            WeekStart = DayOfWeek.Sunday,
        });
        var text = System.Text.Encoding.UTF8.GetString(bytes);

        Assert.Contains("\"pricingUpdates\":true", text);
        Assert.Contains("\"detailRetentionDays\":90", text);
        Assert.Contains("\"historyYears\":1", text);
        Assert.Contains("\"tracked\":[\"claude_code\",\"codex\"]", text);
        Assert.Contains("\"claudeLogin\":false", text);
        Assert.Contains("\"weekStart\":\"Sunday\"", text);
        Assert.Contains("\"onboarded\":false", text);
    }

    [Fact(DisplayName = "Saving leaves no staging file behind")]
    public void saving_leaves_no_staging_file_behind()
    {
        var store = new AppSettingsStore(SettingsFile);
        store.Save(new AppSettings());

        Assert.True(File.Exists(SettingsFile));
        Assert.False(File.Exists(SettingsFile + ".tmp"));
    }

    public void Dispose() => scratch.Dispose();
}
