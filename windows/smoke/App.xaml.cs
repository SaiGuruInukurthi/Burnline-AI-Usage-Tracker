//
//  App.xaml.cs
//  Burnline (Windows port)
//
//  Copyright (C) 2026 Challapalli Harshavardhan Reddy
//  Licensed under the GNU Affero General Public License v3. See LICENSE and NOTICE.
//

using Microsoft.UI.Xaml;

namespace Burnline.Smoke;

/// The smoke app: does nothing but open a window, which is all phase 0
/// needs to prove about the toolchain.
public sealed partial class App : Application
{
    public App() => InitializeComponent();

    protected override void OnLaunched(LaunchActivatedEventArgs args) =>
        new MainWindow().Activate();
}
