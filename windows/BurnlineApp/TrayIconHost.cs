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
/// The menu bar of the Windows world: the tray icon and its two choices,
/// open and quit. A left click opens the dashboard, as the Mac's menu-bar
/// item does; the menu is the native one, on the icon's own square.
/// </summary>
public sealed class TrayIconHost : IDisposable
{
    private readonly TaskbarIcon icon;

    public TrayIconHost(Action openWindow, Action quit)
    {
        var open = new MenuFlyoutItem { Text = "Open" };
        open.Click += (_, _) => openWindow();
        var exit = new MenuFlyoutItem { Text = "Quit" };
        exit.Click += (_, _) => quit();

        var menu = new MenuFlyout();
        menu.Items.Add(open);
        menu.Items.Add(exit);

        icon = new TaskbarIcon
        {
            ToolTipText = "Burnline",
            ContextFlyout = menu,
            IconSource = new Microsoft.UI.Xaml.Media.Imaging.BitmapImage(
                new Uri("ms-appx:///app.ico")),
            NoLeftClickDelay = true,
        };
        icon.LeftClickCommand = new RelayCommand(openWindow);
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
