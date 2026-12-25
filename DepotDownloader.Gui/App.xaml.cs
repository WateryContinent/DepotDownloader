// This file is subject to the terms and conditions defined
// in file 'LICENSE', which is part of this source code package.

using System.Windows;

namespace DepotDownloader.Gui
{
    public partial class App : Application
    {
        protected override void OnStartup(StartupEventArgs e)
        {
            base.OnStartup(e);
            DispatcherUnhandledException += (_, args) =>
            {
                MessageBox.Show(
                    $"An unexpected error occurred:\n\n{args.Exception.Message}",
                    "DepotDownloader GUI",
                    MessageBoxButton.OK,
                    MessageBoxImage.Error);
                args.Handled = true;
            };
            AccountSettingsStore.EnsureLoaded("account.config");
        }

        protected override void OnExit(ExitEventArgs e)
        {
            ContentDownloader.ShutdownSteam3();
            base.OnExit(e);
        }
    }
}
