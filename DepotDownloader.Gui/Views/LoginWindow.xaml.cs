// This file is subject to the terms and conditions defined
// in file 'LICENSE', which is part of this source code package.

using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media.Imaging;
using DepotDownloader.Gui.Services;
using QRCoder;

namespace DepotDownloader.Gui.Views
{
    public partial class LoginWindow : Window
    {
        private bool isConnecting;

        public LoginWindow()
        {
            InitializeComponent();
            WindowThemeHelper.EnableDarkTitleBar(this);
            LoadSavedAccounts();
            Closing += LoginWindow_Closing;
        }

        private void LoginWindow_Closing(object sender, System.ComponentModel.CancelEventArgs e)
        {
            if (isConnecting)
            {
                ContentDownloader.CancelSteam3Connect();
            }

            ClearAuthCallbacks();
        }

        private void LoadSavedAccounts()
        {
            var accounts = AccountSettingsStore.Instance.LoginTokens.Keys
                .OrderBy(k => k, StringComparer.OrdinalIgnoreCase)
                .ToList();

            SavedAccountsCombo.ItemsSource = accounts;
            SavedAccountPanel.Visibility = accounts.Count > 0 ? Visibility.Visible : Visibility.Collapsed;

            if (accounts.Count > 0)
            {
                SavedAccountsCombo.SelectedIndex = 0;
            }
        }

        private void SavedAccountsCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (SavedAccountsCombo.SelectedItem is string account)
            {
                UsernameTextBox.Text = account;
                UpdateSavedTokenHint();
            }
        }

        private void UsernameTextBox_TextChanged(object sender, TextChangedEventArgs e)
        {
            UpdateSavedTokenHint();
        }

        private void UpdateSavedTokenHint()
        {
            var user = UsernameTextBox.Text?.Trim();
            var hasToken = !string.IsNullOrEmpty(user) && AccountSettingsStore.Instance.LoginTokens.ContainsKey(user);
            SavedTokenHint.Visibility = hasToken ? Visibility.Visible : Visibility.Collapsed;
        }

        private void ForgetTokenButton_Click(object sender, RoutedEventArgs e)
        {
            var user = UsernameTextBox.Text?.Trim();
            if (string.IsNullOrEmpty(user))
            {
                return;
            }

            if (AccountSettingsStore.Instance.LoginTokens.Remove(user))
            {
                AccountSettingsStore.Instance.GuardData.Remove(user);
                AccountSettingsStore.Save();
                LoadSavedAccounts();
                UpdateSavedTokenHint();
            }
        }

        private async void CredentialsSignInButton_Click(object sender, RoutedEventArgs e)
        {
            var username = UsernameTextBox.Text?.Trim();
            var password = PasswordBox.Password;

            if (string.IsNullOrWhiteSpace(username))
            {
                ShowStatus("Please enter a Steam username, or choose Connect Anonymously.");
                return;
            }

            var remember = RememberPasswordCheck.IsChecked == true;
            var hasToken = remember && AccountSettingsStore.Instance.LoginTokens.ContainsKey(username);
            if (!hasToken && string.IsNullOrEmpty(password))
            {
                ShowStatus("Please enter your Steam password.");
                return;
            }

            await ConnectAsync(
                username: username,
                password: string.IsNullOrEmpty(password) ? null : password,
                rememberPassword: remember,
                useQr: false,
                skipAppConfirm: SkipMobileConfirmCheck.IsChecked == true);
        }

        private async void StartQrButton_Click(object sender, RoutedEventArgs e)
        {
            await ConnectAsync(
                username: null,
                password: null,
                rememberPassword: QrRememberCheck.IsChecked == true,
                useQr: true,
                skipAppConfirm: false);
        }

        private async void AnonymousButton_Click(object sender, RoutedEventArgs e)
        {
            await ConnectAsync(
                username: null,
                password: null,
                rememberPassword: false,
                useQr: false,
                skipAppConfirm: false);
        }

        private async Task ConnectAsync(string username, string password, bool rememberPassword, bool useQr, bool skipAppConfirm)
        {
            if (isConnecting)
            {
                return;
            }

            SetBusy(true);
            ShowStatus(useQr ? "Requesting QR code from Steam..." :
                username == null ? "Connecting anonymously to Steam..." :
                $"Connecting as '{username}'...");

            try
            {
                // Disconnect any existing session first
                await Task.Run(ContentDownloader.ShutdownSteam3);

                ContentDownloader.Config.RememberPassword = rememberPassword;
                ContentDownloader.Config.UseQrCode = useQr;
                ContentDownloader.Config.SkipAppConfirmation = skipAppConfirm;

                SetupAuthCallbacks();

                var ok = await Task.Run(() => ContentDownloader.InitializeSteam3(username, password));
                if (ok && ContentDownloader.IsSteam3Connected)
                {
                    ClearAuthCallbacks();
                    isConnecting = false;
                    DialogResult = true;
                    return;
                }

                ShowStatus("Could not sign in to Steam. Check credentials or the activity log and try again.");
            }
            catch (Exception ex)
            {
                ShowStatus($"Sign-in error: {ex.Message}");
            }
            finally
            {
                ClearAuthCallbacks();
                SetBusy(false);
            }
        }

        private void SetupAuthCallbacks()
        {
            DownloaderEvents.QrCodeChallenge = challengeUrl =>
            {
                Dispatcher.InvokeAsync(() =>
                {
                    try
                    {
                        using var qrGenerator = new QRCodeGenerator();
                        var qrData = qrGenerator.CreateQrCode(challengeUrl, QRCodeGenerator.ECCLevel.L);
                        using var qrCode = new PngByteQRCode(qrData);
                        var pngBytes = qrCode.GetGraphic(8);

                        using var ms = new MemoryStream(pngBytes);
                        var bitmap = new BitmapImage();
                        bitmap.BeginInit();
                        bitmap.CacheOption = BitmapCacheOption.OnLoad;
                        bitmap.StreamSource = ms;
                        bitmap.EndInit();
                        bitmap.Freeze();

                        QrImage.Source = bitmap;
                        QrPlaceholderText.Visibility = Visibility.Collapsed;
                        ShowStatus("Scan the QR code with the Steam Mobile App to sign in.");
                    }
                    catch (Exception ex)
                    {
                        ShowStatus($"Failed to render QR code: {ex.Message}");
                    }
                });
            };

            DownloaderEvents.DeviceConfirmationPrompt = message =>
            {
                Dispatcher.InvokeAsync(() => ShowStatus(message));
            };

            DownloaderEvents.RequestDeviceCodeAsync = async previousIncorrect =>
            {
                return await Dispatcher.InvokeAsync(() =>
                {
                    var dialog = new AuthCodeWindow(
                        "Steam Guard 2FA",
                        "Enter the 2-factor authentication code from your Steam Authenticator app:",
                        previousIncorrect)
                    {
                        Owner = this
                    };

                    return dialog.ShowDialog() == true ? dialog.Code : null;
                }).Task;
            };

            DownloaderEvents.RequestEmailCodeAsync = async (email, previousIncorrect) =>
            {
                return await Dispatcher.InvokeAsync(() =>
                {
                    var prompt = string.IsNullOrEmpty(email)
                        ? "Enter the Steam Guard authentication code sent to your email:"
                        : $"Enter the Steam Guard authentication code sent to {email}:";

                    var dialog = new AuthCodeWindow("Steam Guard Email", prompt, previousIncorrect)
                    {
                        Owner = this
                    };

                    return dialog.ShowDialog() == true ? dialog.Code : null;
                }).Task;
            };
        }

        private static void ClearAuthCallbacks()
        {
            DownloaderEvents.QrCodeChallenge = null;
            DownloaderEvents.DeviceConfirmationPrompt = null;
            DownloaderEvents.RequestDeviceCodeAsync = null;
            DownloaderEvents.RequestEmailCodeAsync = null;
        }

        private void SetBusy(bool busy)
        {
            isConnecting = busy;
            AuthTabs.IsEnabled = !busy;
            AnonymousButton.IsEnabled = !busy;
            CancelButton.Content = busy ? "Abort" : "Cancel";
        }

        private void ShowStatus(string message)
        {
            StatusPanel.Visibility = Visibility.Visible;
            StatusText.Text = message;
        }

        private void CancelButton_Click(object sender, RoutedEventArgs e)
        {
            if (isConnecting)
            {
                ContentDownloader.CancelSteam3Connect();
                ShowStatus("Cancelling sign-in...");
                return;
            }

            DialogResult = false;
        }

        private void PasswordBox_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter)
            {
                CredentialsSignInButton_Click(sender, e);
            }
        }
    }
}
