//
//  TrayIconHost.cs
//  Burnline (Windows port)
//
//  Copyright (C) 2026 Challapalli Harshavardhan Reddy
//  Licensed under the GNU Affero General Public License v3. See LICENSE and NOTICE.
//

using System.Windows.Input;
using H.NotifyIcon;
using Microsoft.UI.Xaml.Controls;

namespace Burnline;

/// <summary>
/// The menu bar of the Windows world: the tray icon, the flyout it opens
/// on a left click, and the native menu on its own square. The Mac's
/// menu-bar item opens its popover the same way; the dashboard opens from
/// the flyout or the menu.
/// </summary>
public sealed class TrayIconHost : IDisposable
{
    private readonly TaskbarIcon icon;

    public TrayIconHost(Action openFlyout, Action openDashboard, Action refresh, Action quit)
    {
        var dashboard = new MenuFlyoutItem { Text = "Open the dashboard" };
        dashboard.Click += (_, _) => openDashboard();
        var check = new MenuFlyoutItem { Text = "Refresh now" };
        check.Click += (_, _) => refresh();
        var exit = new MenuFlyoutItem { Text = "Quit" };
        exit.Click += (_, _) => quit();

        var menu = new MenuFlyout();
        menu.Items.Add(dashboard);
        menu.Items.Add(check);
        menu.Items.Add(new MenuFlyoutSeparator());
        menu.Items.Add(exit);

        icon = new TaskbarIcon
        {
            ToolTipText = "Burnline",
            ContextFlyout = menu,
            IconSource = new Microsoft.UI.Xaml.Media.Imaging.BitmapImage(
                new Uri("ms-appx:///app.ico")),
            NoLeftClickDelay = true,
        };
        icon.LeftClickCommand = new RelayCommand(openFlyout);
    }

    public void Dispose()
    {
        icon.Dispose();
    }

    /// <summary>The tray asks for a command, not a delegate, so this is
    /// the whole of what a command needs to be here.</summary>
    private sealed class RelayCommand(Action run) : ICommand
    {
        public event EventHandler? CanExecuteChanged { add { } remove { } }
        public bool CanExecute(object? parameter) => true;
        public void Execute(object? parameter) => run();
    }
}
