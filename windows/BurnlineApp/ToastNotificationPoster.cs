//
//  ToastNotificationPoster.cs
//  Burnline (Windows port)
//
//  Copyright (C) 2026 Challapalli Harshavardhan Reddy
//  Licensed under the GNU Affero General Public License v3. See LICENSE and NOTICE.
//

using BurnlineServices.Notifications;
using Microsoft.Windows.AppNotifications;
using Microsoft.Windows.AppNotifications.Builder;

namespace Burnline;

/// <summary>
/// Burnline's notifications as Windows toasts. Windows has no moment
/// where an app may ask the user for permission — the setting lives in
/// the system's notification list, so the permission here is read, never
/// requested: the service's ask becomes a look at the setting, and the
/// honest answer flows back the same way. What the system offers is
/// respected, which is the point of the permission surface at all.
/// </summary>
public sealed class ToastNotificationPoster : INotificationPoster
{
    public ToastNotificationPoster()
    {
        // An unpackaged app must register once before its first toast;
        // a packaged one is registered by its identity.
        AppNotificationManager.Default.Register();
    }

    public NotificationPermission Permission() =>
        AppNotificationManager.Default.Setting == AppNotificationSetting.Enabled
            ? NotificationPermission.Allowed
            : NotificationPermission.Denied;

    public Task<bool> RequestPermissionAsync() =>
        Task.FromResult(Permission() == NotificationPermission.Allowed);

    public Task PostAsync(string title, string body, string identifier)
    {
        var notification = new AppNotificationBuilder()
            .AddText(title)
            .AddText(body)
            .BuildNotification();
        // The identifier lets a click be answered by what it landed on;
        // group and tag together are the toast's key.
        notification.Tag = identifier;
        notification.Group = "burnline";
        AppNotificationManager.Default.Show(notification);
        return Task.CompletedTask;
    }
}
