//
//  AppSettingsStore.cs
//  Burnline (Windows port)
//
//  Copyright (C) 2026 Challapalli Harshavardhan Reddy
//  Licensed under the GNU Affero General Public License v3. See LICENSE and NOTICE.
//

using System.Text.Json;
using System.Text.Json.Serialization;
using BurnlineCore.Models;
using BurnlineCore.Providers;

namespace BurnlineServices.Settings;

/// <summary>
/// The app's own choices, as the settings file keeps them. On the Mac these
/// live in UserDefaults; Windows has no equivalent the app owns, so they
/// live in a JSON file in the database's folder, where the backup and
/// restore path already carries them.
/// </summary>
public sealed record AppSettings
{
    /// <summary>Whether the daily price check may fetch. Off keeps the
    /// bundled prices only.</summary>
    public bool PricingUpdates { get; init; } = true;

    /// <summary>How long events are kept in full before compaction.</summary>
    public DetailRetention Retention { get; init; } = DetailRetentionExtensions.Default;

    /// <summary>How far back history is kept at all.</summary>
    public HistoryRetention History { get; init; } = HistoryRetentionExtensions.Default;

    /// <summary>The providers the user chose, the only ones read.</summary>
    public IReadOnlyList<string> Tracked { get; init; } = ProviderKeys.All;

    /// <summary>Whether Burnline may read Claude Code's login file for its
    /// usage endpoint. Nothing is ever stored.</summary>
    public bool ClaudeLogin { get; init; }

    /// <summary>The user's first day of the week; null for the
    /// culture's.</summary>
    public DayOfWeek? WeekStart { get; init; }

    /// <summary>Whether the first run has chosen its providers.</summary>
    public bool Onboarded { get; init; }
}

/// <summary>
/// Reads and writes the settings file, tolerantly: a missing or unreadable
/// file gives the defaults, the same way the Mac treats a fresh defaults
/// domain, and writing is atomic so a crash never leaves half a file.
/// </summary>
public sealed class AppSettingsStore
{
    private readonly string path;

    public AppSettingsStore(string path) => this.path = path;

    public AppSettings Load()
    {
        try
        {
            return Decode(File.ReadAllBytes(path));
        }
        catch (Exception ex) when (ex is IOException or JsonException or NotSupportedException)
        {
            return new AppSettings();
        }
    }

    public void Save(AppSettings settings)
    {
        var staged = path + ".tmp";
        File.WriteAllBytes(staged, Encode(settings));
        File.Move(staged, path, overwrite: true);
    }

    /// <summary>The file's shape: every field optional, so an older file
    /// loads with its missing choices defaulted.</summary>
    public static byte[] Encode(AppSettings settings) => JsonSerializer.SerializeToUtf8Bytes(
        new SettingsDto(
            PricingUpdates: settings.PricingUpdates,
            DetailRetentionDays: (int)settings.Retention,
            HistoryYears: (int)settings.History,
            Tracked: [.. settings.Tracked],
            ClaudeLogin: settings.ClaudeLogin,
            WeekStart: settings.WeekStart?.ToString(),
            Onboarded: settings.Onboarded),
        Json);

    public static AppSettings Decode(byte[] bytes)
    {
        SettingsDto? dto;
        try
        {
            dto = JsonSerializer.Deserialize<SettingsDto>(bytes, Json);
        }
        catch (JsonException)
        {
            return new AppSettings();
        }
        if (dto is null)
            return new AppSettings();
        return new AppSettings
        {
            PricingUpdates = dto.PricingUpdates ?? true,
            Retention = DetailRetentionExtensions.FromDays(dto.DetailRetentionDays ?? 180),
            History = HistoryRetentionExtensions.FromYears(dto.HistoryYears ?? 0),
            Tracked = dto.Tracked is { Length: > 0 } ? dto.Tracked : ProviderKeys.All,
            ClaudeLogin = dto.ClaudeLogin ?? false,
            WeekStart = dto.WeekStart is string name
                        && Enum.TryParse<DayOfWeek>(name, ignoreCase: true, out var day)
                ? day
                : null,
            Onboarded = dto.Onboarded ?? false,
        };
    }

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private sealed record SettingsDto(
        [property: JsonPropertyName("pricingUpdates")] bool? PricingUpdates,
        [property: JsonPropertyName("detailRetentionDays")] int? DetailRetentionDays,
        [property: JsonPropertyName("historyYears")] int? HistoryYears,
        [property: JsonPropertyName("tracked")] string[]? Tracked,
        [property: JsonPropertyName("claudeLogin")] bool? ClaudeLogin,
        [property: JsonPropertyName("weekStart")] string? WeekStart,
        [property: JsonPropertyName("onboarded")] bool? Onboarded);
}
