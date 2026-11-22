//
//  AlertSettingsStore.cs
//  Burnline (Windows port)
//
//  Copyright (C) 2026 Challapalli Harshavardhan Reddy
//  Licensed under the GNU Affero General Public License v3. See LICENSE and NOTICE.
//

using BurnlineCore.Models;

namespace BurnlineServices.Notifications;

/// <summary>
/// The user's alert choices, kept as JSON at a path the app owns. The
/// settings interface saves through this, then hands the new settings to
/// the notification service's update.
/// </summary>
public sealed class AlertSettingsStore(string path)
{
    /// <summary>
    /// The saved settings, or the defaults when none were saved, the file
    /// cannot be read, or it is not one this build understands.
    /// </summary>
    public AlertSettings Load()
    {
        try
        {
            return AlertSettingsJson.Decode(File.ReadAllBytes(path));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return new AlertSettings();
        }
    }

    /// <summary>Saves the settings atomically: a reader never sees a torn file.</summary>
    public void Save(AlertSettings settings)
    {
        var bytes = AlertSettingsJson.Encode(settings);
        var temporary = path + ".tmp";
        File.WriteAllBytes(temporary, bytes);
        File.Move(temporary, path, overwrite: true);
    }
}
