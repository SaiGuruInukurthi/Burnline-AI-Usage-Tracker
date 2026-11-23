//
//  App.xaml.cs
//  Burnline (Windows port)
//
//  Copyright (C) 2026 Challapalli Harshavardhan Reddy
//  Licensed under the GNU Affero General Public License v3. See LICENSE and NOTICE.
//

using Microsoft.UI.Xaml;

namespace Burnline;

/// <summary>
/// The entry point only. Everything the app does once it is running lives
/// in <see cref="AppHost"/>, so the generated bootstrapping stays alone in
/// this file.
/// </summary>
public partial class App : Application
{
    private AppHost? host;

    public App()
    {
        InitializeComponent();
    }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        host = new AppHost();
        host.Start();
    }
}
