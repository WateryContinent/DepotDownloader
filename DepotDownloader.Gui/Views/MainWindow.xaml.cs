// This file is subject to the terms and conditions defined
// in file 'LICENSE', which is part of this source code package.

using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using DepotDownloader.Gui.Models;
using DepotDownloader.Gui.Services;
using Microsoft.Win32;
using SteamKit2;
using SteamKit2.CDN;

namespace DepotDownloader.Gui.Views
{
    public partial class MainWindow : Window
    {
        private readonly ObservableCollection<GameSearchResultItem> searchResults = [];
        private readonly ObservableCollection<BranchItem> branches = [];
        private readonly ObservableCollection<DepotItem> depots = [];
        private readonly ObservableCollection<ManifestFileItem> manifestFiles = [];

        private readonly ICollectionView depotsView;
        private readonly ICollectionView manifestFilesView;

        private readonly List<GameSearchResultItem> ownedLibraryCache = [];
        private bool isLibraryMode;
        private bool isBusy;
        private uint currentAppId;
        private AppDetailsResult currentAppDetails;
        private uint loadedManifestDepotId;
        private ulong loadedManifestId;
        private DepotManifest loadedManifest;
        private CancellationTokenSource activeOperationCts;
        private DateTime lastProgressUiUpdate = DateTime.MinValue;
        private ulong lastProgressBytes;
        private DateTime lastSpeedSampleTime = DateTime.MinValue;
        private double currentSpeedBytesPerSec;

        private bool isLogCollapsed;

        public MainWindow()
        {
            InitializeComponent();
            WindowThemeHelper.EnableDarkTitleBar(this);

            var rawVersion = typeof(ContentDownloader).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "3.4.0";
            var plusIndex = rawVersion.IndexOf('+');
            var shortVersion = plusIndex > 0 ? rawVersion[..plusIndex] : rawVersion;
            VersionText.Text = $"v{shortVersion}";

            SearchResultsList.ItemsSource = searchResults;
            BranchComboBox.ItemsSource = branches;

            depotsView = CollectionViewSource.GetDefaultView(depots);
            depotsView.Filter = FilterDepotItem;
            DepotsGrid.ItemsSource = depotsView;

            manifestFilesView = CollectionViewSource.GetDefaultView(manifestFiles);
            manifestFilesView.Filter = FilterManifestFileItem;
            ManifestFilesGrid.ItemsSource = manifestFilesView;

            var consoleWriter = new GuiConsoleWriter(AppendLogLine);
            Console.SetOut(consoleWriter);
            Console.SetError(consoleWriter);

            DownloaderEvents.ProgressChanged = OnDownloadProgressChanged;
            DownloaderEvents.CurrentFileChanged = OnCurrentFileChanged;

            UpdateSessionBanner();
            UpdateDownloadSummary();
            AppendLogLine("DepotDownloader GUI ready. Search for a game on the left or sign in to Steam.");
        }

        private void AppendLogLine(string line)
        {
            Dispatcher.InvokeAsync(() =>
            {
                if (LogTextBox.Text.Length > 120_000)
                {
                    LogTextBox.Text = LogTextBox.Text[^60_000..];
                }

                LogTextBox.AppendText(line + Environment.NewLine);
                LogTextBox.ScrollToEnd();
            });
        }

        private void OnDownloadProgressChanged(ulong downloaded, ulong total)
        {
            var now = DateTime.UtcNow;
            if (total > 0 && downloaded < total && (now - lastProgressUiUpdate).TotalMilliseconds < 120)
            {
                return;
            }

            if (lastSpeedSampleTime != DateTime.MinValue && downloaded >= lastProgressBytes)
            {
                var elapsed = (now - lastSpeedSampleTime).TotalSeconds;
                if (elapsed >= 0.4)
                {
                    currentSpeedBytesPerSec = (downloaded - lastProgressBytes) / elapsed;
                    lastProgressBytes = downloaded;
                    lastSpeedSampleTime = now;
                }
            }
            else
            {
                lastProgressBytes = downloaded;
                lastSpeedSampleTime = now;
                currentSpeedBytesPerSec = 0;
            }

            lastProgressUiUpdate = now;

            Dispatcher.InvokeAsync(() =>
            {
                if (total == 0)
                {
                    DownloadProgressBar.IsIndeterminate = true;
                    ProgressStatusText.Text = "Preparing download / fetching manifests...";
                    return;
                }

                DownloadProgressBar.IsIndeterminate = false;
                var pct = Math.Clamp(downloaded / (double)total * 100.0, 0, 100);
                DownloadProgressBar.Value = pct;
                var speedText = currentSpeedBytesPerSec > 0 ? $" • {Formatting.FormatBytes((ulong)currentSpeedBytesPerSec)}/s" : string.Empty;
                ProgressStatusText.Text = $"{Formatting.FormatBytes(downloaded)} / {Formatting.FormatBytes(total)} ({pct:0.0}%){speedText}";
            });
        }

        private void OnCurrentFileChanged(string fileName)
        {
            // Keep UI snappy without flooding dispatcher
        }

        private void UpdateSessionBanner()
        {
            if (ContentDownloader.IsSteam3Connected && ContentDownloader.Steam3 != null)
            {
                var session = ContentDownloader.Steam3;
                SessionStatusDot.Fill = (Brush)FindResource("AccentGreenBrush");
                SessionStatusText.Text = session.IsAnonymous
                    ? "Connected: Anonymous"
                    : $"Signed in: {session.LogonDetails?.Username ?? "Steam User"}";
                ConnectAnonymousButton.Visibility = Visibility.Collapsed;
                DisconnectButton.Visibility = Visibility.Visible;
            }
            else
            {
                SessionStatusDot.Fill = (Brush)FindResource("TextMutedBrush");
                SessionStatusText.Text = "Not Connected";
                ConnectAnonymousButton.Visibility = Visibility.Visible;
                DisconnectButton.Visibility = Visibility.Collapsed;
            }
        }

        private async Task<bool> EnsureSteamConnectedAsync()
        {
            if (ContentDownloader.IsSteam3Connected)
            {
                return true;
            }

            return await ConnectAnonymousAsync().ConfigureAwait(true);
        }

        private async Task<bool> ConnectAnonymousAsync()
        {
            if (ContentDownloader.IsSteam3Connected)
            {
                return true;
            }

            SessionStatusDot.Fill = (Brush)FindResource("WarningBrush");
            SessionStatusText.Text = "Connecting anonymously...";
            ConnectAnonymousButton.IsEnabled = false;
            SignInButton.IsEnabled = false;

            try
            {
                ContentDownloader.Config.UseQrCode = false;
                ContentDownloader.Config.RememberPassword = false;
                var ok = await Task.Run(() => ContentDownloader.InitializeSteam3(null, null));
                UpdateSessionBanner();
                return ok && ContentDownloader.IsSteam3Connected;
            }
            catch (Exception ex)
            {
                AppendLogLine($"Failed to connect anonymously: {ex.Message}");
                UpdateSessionBanner();
                return false;
            }
            finally
            {
                ConnectAnonymousButton.IsEnabled = true;
                SignInButton.IsEnabled = true;
            }
        }

        private async void ConnectAnonymousButton_Click(object sender, RoutedEventArgs e)
        {
            await ConnectAnonymousAsync();
        }

        private async void SignInButton_Click(object sender, RoutedEventArgs e)
        {
            var loginWindow = new LoginWindow { Owner = this };
            if (loginWindow.ShowDialog() == true)
            {
                UpdateSessionBanner();
                ownedLibraryCache.Clear();

                if (isLibraryMode)
                {
                    await LoadOwnedLibraryAsync();
                }

                if (currentAppId > 0)
                {
                    await LoadAppDetailsAsync(currentAppId, forceRefresh: true);
                }
            }
            else
            {
                UpdateSessionBanner();
            }
        }

        private async void DisconnectButton_Click(object sender, RoutedEventArgs e)
        {
            await Task.Run(ContentDownloader.ShutdownSteam3);
            ownedLibraryCache.Clear();
            UpdateSessionBanner();
            if (isLibraryMode)
            {
                searchResults.Clear();
            }
        }

        private void StoreModeButton_Click(object sender, RoutedEventArgs e)
        {
            isLibraryMode = false;
            StoreModeButton.ClearValue(BackgroundProperty);
            StoreModeButton.ClearValue(BorderThicknessProperty);
            StoreModeButton.Style = (Style)FindResource("PrimaryButtonStyle");
            LibraryModeButton.Style = (Style)FindResource(typeof(Button));
            LibraryModeButton.Background = Brushes.Transparent;
            LibraryModeButton.BorderThickness = new Thickness(0);
            SearchHintText.Text = "Search Steam games by name or jump directly to an AppID.";
        }

        private async void LibraryModeButton_Click(object sender, RoutedEventArgs e)
        {
            if (!ContentDownloader.IsSteam3Connected || ContentDownloader.Steam3?.IsAnonymous != false)
            {
                var result = MessageBox.Show(
                    this,
                    "Sign in with a Steam account to browse games in your Steam Library. Open Sign In now?",
                    "Steam Account Required",
                    MessageBoxButton.YesNo,
                    MessageBoxImage.Information);

                if (result == MessageBoxResult.Yes)
                {
                    SignInButton_Click(sender, e);
                }
                return;
            }

            isLibraryMode = true;
            LibraryModeButton.ClearValue(BackgroundProperty);
            LibraryModeButton.ClearValue(BorderThicknessProperty);
            LibraryModeButton.Style = (Style)FindResource("PrimaryButtonStyle");
            StoreModeButton.Style = (Style)FindResource(typeof(Button));
            StoreModeButton.Background = Brushes.Transparent;
            StoreModeButton.BorderThickness = new Thickness(0);
            SearchHintText.Text = "Filtering apps owned by your Steam account.";

            await LoadOwnedLibraryAsync();
        }

        private async Task LoadOwnedLibraryAsync()
        {
            if (ownedLibraryCache.Count == 0)
            {
                SearchHintText.Text = "Loading your Steam library licenses...";
                try
                {
                    var owned = await Task.Run(() => DepotInspector.GetOwnedAppsAsync());
                    ownedLibraryCache.Clear();
                    foreach (var app in owned)
                    {
                        ownedLibraryCache.Add(new GameSearchResultItem
                        {
                            AppId = app.AppId,
                            Name = app.Name,
                            Type = app.Type,
                            TinyImageUrl = SteamStoreSearchService.GetCapsuleImageUrl(app.AppId),
                            HeaderImageUrl = SteamStoreSearchService.GetHeaderImageUrl(app.AppId),
                            PriceText = string.IsNullOrEmpty(app.Type) ? "Owned" : $"Owned • {app.Type}",
                            PlatformsText = string.Empty,
                        });
                    }
                }
                catch (Exception ex)
                {
                    AppendLogLine($"Failed to load library: {ex.Message}");
                }
            }

            ApplyLibraryFilter(SearchTextBox.Text);
        }

        private void ApplyLibraryFilter(string filter)
        {
            var term = filter?.Trim() ?? string.Empty;
            var filtered = string.IsNullOrEmpty(term)
                ? ownedLibraryCache.Take(200).ToList()
                : ownedLibraryCache.Where(x =>
                    x.Name.Contains(term, StringComparison.OrdinalIgnoreCase) ||
                    x.AppId.ToString().Contains(term, StringComparison.OrdinalIgnoreCase))
                    .Take(200)
                    .ToList();

            SearchHintText.Text = $"Showing {filtered.Count} of {ownedLibraryCache.Count} owned apps.";
            PopulateSearchResults(filtered);
        }

        private async void SearchButton_Click(object sender, RoutedEventArgs e)
        {
            await PerformSearchAsync();
        }

        private async void SearchTextBox_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter)
            {
                await PerformSearchAsync();
            }
        }

        private void SearchTextBox_TextChanged(object sender, TextChangedEventArgs e)
        {
            if (isLibraryMode && ownedLibraryCache.Count > 0)
            {
                ApplyLibraryFilter(SearchTextBox.Text);
            }
        }

        private async Task PerformSearchAsync()
        {
            var query = SearchTextBox.Text?.Trim();
            if (isLibraryMode)
            {
                await LoadOwnedLibraryAsync();
                return;
            }

            if (string.IsNullOrWhiteSpace(query))
            {
                return;
            }

            SearchButton.IsEnabled = false;
            SearchHintText.Text = $"Searching Steam Store for \"{query}\"...";

            try
            {
                var items = await SteamStoreSearchService.SearchGamesAsync(query);
                var mapped = items.Select(i => new GameSearchResultItem
                {
                    AppId = i.AppId,
                    Name = i.Name,
                    Type = i.Type,
                    TinyImageUrl = i.TinyImageUrl,
                    HeaderImageUrl = i.HeaderImageUrl,
                    PriceText = i.PriceText,
                    PlatformsText = i.PlatformsText,
                }).ToList();

                SearchHintText.Text = mapped.Count == 0
                    ? "No Store results found. You can still load any AppID directly below."
                    : $"Found {mapped.Count} results. Click a game to inspect depots & manifests.";

                PopulateSearchResults(mapped);
            }
            catch (Exception ex)
            {
                SearchHintText.Text = $"Search failed: {ex.Message}";
                AppendLogLine($"Store search failed: {ex.Message}");
            }
            finally
            {
                SearchButton.IsEnabled = true;
            }
        }

        private void PopulateSearchResults(List<GameSearchResultItem> items)
        {
            searchResults.Clear();
            foreach (var item in items)
            {
                searchResults.Add(item);
            }

            _ = LoadResultThumbnailsAsync(items);
        }

        private static async Task LoadResultThumbnailsAsync(List<GameSearchResultItem> items)
        {
            foreach (var item in items.Take(30))
            {
                var image = await SteamStoreSearchService.LoadImageAsync(item.TinyImageUrl);
                if (image != null)
                {
                    item.Thumbnail = image;
                }
            }
        }

        private async void SearchResultsList_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (SearchResultsList.SelectedItem is GameSearchResultItem selected)
            {
                await LoadAppDetailsAsync(selected.AppId, forceRefresh: false);
            }
        }

        private async void DirectAppIdTextBox_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter)
            {
                await LoadDirectAppIdAsync();
            }
        }

        private async void LoadDirectAppButton_Click(object sender, RoutedEventArgs e)
        {
            await LoadDirectAppIdAsync();
        }

        private async void QuickExampleButton_Click(object sender, RoutedEventArgs e)
        {
            if (sender is Button btn && btn.Tag is string tag && uint.TryParse(tag, out var appId))
            {
                DirectAppIdTextBox.Text = appId.ToString();
                await LoadAppDetailsAsync(appId, forceRefresh: false);
            }
        }

        private async Task LoadDirectAppIdAsync()
        {
            if (!uint.TryParse(DirectAppIdTextBox.Text?.Trim(), out var appId) || appId == 0)
            {
                MessageBox.Show(this, "Please enter a valid numeric Steam AppID.", "Invalid AppID", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            await LoadAppDetailsAsync(appId, forceRefresh: false);
        }

        private async Task LoadAppDetailsAsync(uint appId, bool forceRefresh)
        {
            if (!await EnsureSteamConnectedAsync())
            {
                MessageBox.Show(this, "Unable to connect to Steam3. Check your network or sign in.", "Connection Failed", MessageBoxButton.OK, MessageBoxImage.Error);
                return;
            }

            ProgressStatusText.Text = $"Fetching AppInfo for AppID {appId}...";
            DownloadProgressBar.IsIndeterminate = true;

            try
            {
                var details = await Task.Run(() => DepotInspector.GetAppDetailsAsync(appId, forceRefresh));
                if (details == null)
                {
                    MessageBox.Show(this, $"Steam returned no AppInfo for AppID {appId}.", "App Not Found", MessageBoxButton.OK, MessageBoxImage.Warning);
                    return;
                }

                currentAppId = appId;
                currentAppDetails = details;
                WorkshopAppIdTextBox.Text = appId.ToString();

                ApplyAppDetailsToUi(details);
                _ = LoadAppHeaderImageAsync(appId);
            }
            catch (Exception ex)
            {
                AppendLogLine($"Error loading App {appId}: {ex.Message}");
                MessageBox.Show(this, $"Failed to load App {appId}: {ex.Message}", "Error", MessageBoxButton.OK, MessageBoxImage.Error);
            }
            finally
            {
                if (!isBusy)
                {
                    DownloadProgressBar.IsIndeterminate = false;
                    ProgressStatusText.Text = "Idle";
                }
            }
        }

        private async Task LoadAppHeaderImageAsync(uint appId)
        {
            AppHeaderImage.Source = null;
            var img = await SteamStoreSearchService.LoadImageAsync(SteamStoreSearchService.GetHeaderImageUrl(appId));
            if (currentAppId == appId && img != null)
            {
                AppHeaderImage.Source = img;
            }
        }

        private void ApplyAppDetailsToUi(AppDetailsResult details)
        {
            EmptyStatePanel.Visibility = Visibility.Collapsed;
            AppHeaderPanel.Visibility = Visibility.Visible;
            WorkspaceTabs.Visibility = Visibility.Visible;
            DownloadBarPanel.Visibility = Visibility.Visible;

            AppTitleText.Text = details.Name;
            AppIdBadgeText.Text = $"AppID {details.AppId}";

            var metaParts = new List<string>();
            if (!string.IsNullOrWhiteSpace(details.Type)) metaParts.Add(details.Type.ToUpperInvariant());
            if (!string.IsNullOrWhiteSpace(details.Developer)) metaParts.Add($"Dev: {details.Developer}");
            if (!string.IsNullOrWhiteSpace(details.Publisher)) metaParts.Add($"Pub: {details.Publisher}");
            AppMetaText.Text = metaParts.Count > 0 ? string.Join("  •  ", metaParts) : "Steam Application";

            if (details.HasAccess)
            {
                AccessBadge.Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#1B3A26"));
                AccessBadge.BorderBrush = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#366E47"));
                AccessBadgeText.Text = details.IsFreeToDownload ? "Free to Download" : "Accessible";
                AccessBadgeText.Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#88DF9B"));
                ClaimFreeLicenseButton.Visibility = Visibility.Collapsed;
                InlineSignInPromptButton.Visibility = Visibility.Collapsed;
            }
            else
            {
                var isAnon = ContentDownloader.Steam3?.IsAnonymous ?? true;
                AccessBadge.Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#3D2225"));
                AccessBadge.BorderBrush = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#873C44"));
                AccessBadgeText.Text = isAnon ? "Requires Steam Sign-In" : "No License";
                AccessBadgeText.Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#F2A0A8"));
                ClaimFreeLicenseButton.Visibility = !isAnon ? Visibility.Visible : Visibility.Collapsed;
                InlineSignInPromptButton.Visibility = isAnon ? Visibility.Visible : Visibility.Collapsed;
            }

            AppBranchStatsText.Text = $"{details.Branches.Count} branches • {details.Depots.Count} depots" +
                (details.WorkshopDepotId != 0 ? $" • Workshop Depot {details.WorkshopDepotId}" : string.Empty);

            var previouslySelectedBranch = (BranchComboBox.SelectedItem as BranchItem)?.Name ?? ContentDownloader.DEFAULT_BRANCH;

            branches.Clear();
            foreach (var b in details.Branches)
            {
                branches.Add(new BranchItem
                {
                    Name = b.Name,
                    BuildId = b.BuildId,
                    TimeUpdated = b.TimeUpdated,
                    PasswordRequired = b.PasswordRequired,
                    IsUnlocked = b.IsUnlocked,
                    Description = b.Description,
                });
            }

            if (branches.Count == 0)
            {
                branches.Add(new BranchItem { Name = ContentDownloader.DEFAULT_BRANCH, IsUnlocked = true });
            }

            depots.Clear();
            foreach (var d in details.Depots)
            {
                var choices = d.BranchManifests
                    .Select(kvp => new BranchManifestChoice
                    {
                        BranchName = kvp.Key,
                        ManifestId = kvp.Value.ManifestId,
                        Size = kvp.Value.Size,
                    })
                    .OrderBy(c => c.BranchName == ContentDownloader.DEFAULT_BRANCH ? string.Empty : c.BranchName, StringComparer.OrdinalIgnoreCase)
                    .ToList();

                var item = new DepotItem
                {
                    DepotId = d.DepotId,
                    Name = d.Name,
                    OsList = d.OsList,
                    OsArch = d.OsArch,
                    Language = d.Language,
                    LowViolence = d.LowViolence,
                    Optional = d.Optional,
                    DlcAppId = d.DlcAppId,
                    SharedInstallFromAppId = d.SharedInstallFromAppId,
                    MaxSize = d.MaxSize,
                    HasAccess = d.HasAccess,
                    BranchManifests = d.BranchManifests,
                    AvailableBranchManifests = choices,
                };
                item.PropertyChanged += DepotItem_PropertyChanged;
                depots.Add(item);
            }

            var targetBranch = branches.FirstOrDefault(b => string.Equals(b.Name, previouslySelectedBranch, StringComparison.OrdinalIgnoreCase))
                ?? branches.FirstOrDefault(b => string.Equals(b.Name, ContentDownloader.DEFAULT_BRANCH, StringComparison.OrdinalIgnoreCase))
                ?? branches[0];

            BranchComboBox.SelectedItem = targetBranch;
            ApplyBranchSelection(targetBranch);
            UpdateDownloadSummary();
        }

        private void DepotItem_PropertyChanged(object sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName == nameof(DepotItem.IsSelected))
            {
                UpdateDownloadSummary();
            }
        }

        private void BranchComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (BranchComboBox.SelectedItem is BranchItem branch)
            {
                ApplyBranchSelection(branch);
                UpdateDownloadSummary();
            }
        }

        private void ApplyBranchSelection(BranchItem branch)
        {
            if (branch == null)
            {
                return;
            }

            var desc = string.IsNullOrWhiteSpace(branch.Description) ? string.Empty : $" — {branch.Description}";
            BranchInfoText.Text = $"Updated: {branch.UpdatedText}{desc}";
            BranchPasswordPanel.Visibility = branch.PasswordRequired && !branch.IsUnlocked ? Visibility.Visible : Visibility.Collapsed;

            foreach (var depot in depots)
            {
                depot.ApplyBranch(branch.Name);
            }
        }

        private async void UnlockBranchButton_Click(object sender, RoutedEventArgs e)
        {
            if (currentAppId == 0 || BranchComboBox.SelectedItem is not BranchItem branch)
            {
                return;
            }

            var password = BranchPasswordBox.Password;
            if (string.IsNullOrEmpty(password))
            {
                MessageBox.Show(this, "Enter the branch password first.", "Password Required", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            try
            {
                ContentDownloader.Config.BetaPassword = password;
                var unlocked = await Task.Run(() => DepotInspector.UnlockBranchAsync(currentAppId, branch.Name, password));
                if (!unlocked)
                {
                    MessageBox.Show(this, $"Incorrect password for branch '{branch.Name}'.", "Unlock Failed", MessageBoxButton.OK, MessageBoxImage.Warning);
                    return;
                }

                await LoadAppDetailsAsync(currentAppId, forceRefresh: false);
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, $"Error unlocking branch: {ex.Message}", "Error", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private async void ClaimFreeLicenseButton_Click(object sender, RoutedEventArgs e)
        {
            if (currentAppId == 0)
            {
                return;
            }

            var granted = await Task.Run(() => DepotInspector.TryRequestFreeLicenseAsync(currentAppId));
            if (granted)
            {
                AppendLogLine($"Granted FreeOnDemand license for App {currentAppId}.");
                await LoadAppDetailsAsync(currentAppId, forceRefresh: true);
            }
            else
            {
                MessageBox.Show(this, "Could not claim a free license for this app on the current account.", "License Unavailable", MessageBoxButton.OK, MessageBoxImage.Information);
            }
        }

        private async void RefreshAppButton_Click(object sender, RoutedEventArgs e)
        {
            if (currentAppId > 0)
            {
                await LoadAppDetailsAsync(currentAppId, forceRefresh: true);
            }
        }

        private void DepotBranchManifestCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (sender is ComboBox combo &&
                combo.SelectedItem is BranchManifestChoice choice &&
                combo.DataContext is DepotItem depot)
            {
                depot.ManifestIdText = choice.ManifestId.ToString();
                depot.ActiveBranchSizeText = choice.Size > 0
                    ? Formatting.FormatBytes(choice.Size)
                    : depot.MaxSizeText;
                combo.SelectedIndex = -1;
            }
        }

        private bool FilterDepotItem(object obj)
        {
            if (obj is not DepotItem depot)
            {
                return false;
            }

            var filter = DepotFilterTextBox.Text?.Trim();
            if (string.IsNullOrEmpty(filter))
            {
                return true;
            }

            return depot.DepotId.ToString().Contains(filter, StringComparison.OrdinalIgnoreCase) ||
                depot.Name.Contains(filter, StringComparison.OrdinalIgnoreCase) ||
                depot.TagsText.Contains(filter, StringComparison.OrdinalIgnoreCase) ||
                (depot.ManifestIdText?.Contains(filter, StringComparison.OrdinalIgnoreCase) ?? false);
        }

        private void DepotFilterTextBox_TextChanged(object sender, TextChangedEventArgs e)
        {
            depotsView.Refresh();
        }

        private void SelectMatchingOsDepots_Click(object sender, RoutedEventArgs e)
        {
            var currentOs = GetConfiguredOs() ?? Util.GetSteamOS();
            var currentArch = GetConfiguredArch() ?? Util.GetSteamArch();
            var currentLang = GetConfiguredLanguage() ?? "english";
            var allOs = TargetOsComboBox.SelectedItem is ComboBoxItem osItem && (string)osItem.Tag == "all";
            var allArch = TargetArchComboBox.SelectedItem is ComboBoxItem archItem && (string)archItem.Tag == "all";
            var allLang = TargetLanguageComboBox.SelectedItem is ComboBoxItem langItem && (string)langItem.Tag == "all";
            var lv = LowViolenceCheckBox.IsChecked == true;

            foreach (var depot in depots)
            {
                var match = true;
                if (!allOs && !string.IsNullOrWhiteSpace(depot.OsList))
                {
                    var list = depot.OsList.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                    if (!list.Contains(currentOs, StringComparer.OrdinalIgnoreCase)) match = false;
                }

                if (match && !allArch && !string.IsNullOrWhiteSpace(depot.OsArch))
                {
                    if (!string.Equals(depot.OsArch, currentArch, StringComparison.OrdinalIgnoreCase)) match = false;
                }

                if (match && !allLang && !string.IsNullOrWhiteSpace(depot.Language))
                {
                    if (!string.Equals(depot.Language, currentLang, StringComparison.OrdinalIgnoreCase)) match = false;
                }

                if (match && !lv && depot.LowViolence)
                {
                    match = false;
                }

                depot.IsSelected = match && depot.HasAccess;
            }
        }

        private void SelectAccessibleDepots_Click(object sender, RoutedEventArgs e)
        {
            foreach (DepotItem depot in depotsView)
            {
                depot.IsSelected = depot.HasAccess;
            }
        }

        private void SelectAllDepots_Click(object sender, RoutedEventArgs e)
        {
            foreach (DepotItem depot in depotsView)
            {
                depot.IsSelected = true;
            }
        }

        private void ClearDepotSelection_Click(object sender, RoutedEventArgs e)
        {
            foreach (var depot in depots)
            {
                depot.IsSelected = false;
            }
        }

        private async void BrowseDepotManifestButton_Click(object sender, RoutedEventArgs e)
        {
            if (sender is Button btn && btn.DataContext is DepotItem depot)
            {
                ManifestDepotIdTextBox.Text = depot.DepotId.ToString();

                if (ulong.TryParse(depot.ManifestIdText?.Trim(), out var explicitManifestId) && explicitManifestId > 0)
                {
                    ManifestIdInputTextBox.Text = explicitManifestId.ToString();
                }
                else
                {
                    ManifestIdInputTextBox.Text = string.Empty;
                }

                WorkspaceTabs.SelectedItem = ManifestBrowserTab;
                await LoadManifestIntoBrowserAsync(depot.DepotId, explicitManifestId);
            }
        }

        private async void LoadManifestButton_Click(object sender, RoutedEventArgs e)
        {
            if (!uint.TryParse(ManifestDepotIdTextBox.Text?.Trim(), out var depotId) || depotId == 0)
            {
                MessageBox.Show(this, "Enter a valid Depot ID.", "Invalid Depot ID", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            if (!ulong.TryParse(ManifestIdInputTextBox.Text?.Trim(), out var manifestId) || manifestId == 0)
            {
                // Try resolving from the loaded depot list's active branch
                var match = depots.FirstOrDefault(d => d.DepotId == depotId);
                if (match == null || !ulong.TryParse(match.ManifestIdText, out manifestId) || manifestId == 0)
                {
                    MessageBox.Show(this, "Enter a valid numeric Manifest ID (or select a branch with an active manifest).", "Invalid Manifest ID", MessageBoxButton.OK, MessageBoxImage.Warning);
                    return;
                }

                ManifestIdInputTextBox.Text = manifestId.ToString();
            }

            await LoadManifestIntoBrowserAsync(depotId, manifestId);
        }

        private async Task LoadManifestIntoBrowserAsync(uint depotId, ulong manifestId)
        {
            if (currentAppId == 0)
            {
                MessageBox.Show(this, "Load a game/AppID first.", "No App Selected", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            if (manifestId == 0)
            {
                MessageBox.Show(this, $"No manifest ID is available for depot {depotId} on the selected branch. Enter a custom Manifest ID above to inspect.", "No Manifest ID", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            if (!await EnsureSteamConnectedAsync())
            {
                return;
            }

            var branchName = (BranchComboBox.SelectedItem as BranchItem)?.Name ?? ContentDownloader.DEFAULT_BRANCH;
            var installHint = string.IsNullOrWhiteSpace(InstallDirTextBox.Text) ? null : InstallDirTextBox.Text.Trim();

            LoadManifestButton.IsEnabled = false;
            ManifestSummaryText.Text = $"Fetching manifest {manifestId} for depot {depotId}...";
            DownloadProgressBar.IsIndeterminate = true;

            try
            {
                var manifest = await Task.Run(() =>
                    DepotInspector.FetchManifestAsync(currentAppId, depotId, manifestId, branchName, installHint));

                loadedManifestDepotId = depotId;
                loadedManifestId = manifestId;
                loadedManifest = manifest;

                manifestFiles.Clear();
                foreach (var f in manifest.Files.OrderBy(f => f.FileName, StringComparer.OrdinalIgnoreCase))
                {
                    var isDir = f.Flags.HasFlag(EDepotFileFlag.Directory);
                    var item = new ManifestFileItem
                    {
                        FileName = f.FileName,
                        TotalSize = f.TotalSize,
                        ChunkCount = f.Chunks.Count,
                        FlagsText = f.Flags == 0 ? "File" : f.Flags.ToString(),
                        Sha1Hex = f.FileHash != null ? Convert.ToHexString(f.FileHash).ToLowerInvariant() : string.Empty,
                        IsDirectory = isDir,
                    };
                    item.PropertyChanged += ManifestFileItem_PropertyChanged;
                    manifestFiles.Add(item);
                }

                ManifestSummaryText.Text =
                    $"Depot {depotId} • Manifest {manifestId} • Created {manifest.CreationTime:yyyy-MM-dd HH:mm} • {manifest.Files.Count:N0} entries ({Formatting.FormatBytes(manifest.TotalUncompressedSize)} uncompressed / {Formatting.FormatBytes(manifest.TotalCompressedSize)} compressed)";
                UpdateManifestSelectionSummary();
            }
            catch (Exception ex)
            {
                ManifestSummaryText.Text = $"Failed to load manifest: {ex.Message}";
                AppendLogLine($"Manifest error: {ex.Message}");
                MessageBox.Show(this, ex.Message, "Manifest Error", MessageBoxButton.OK, MessageBoxImage.Error);
            }
            finally
            {
                LoadManifestButton.IsEnabled = true;
                if (!isBusy)
                {
                    DownloadProgressBar.IsIndeterminate = false;
                }
            }
        }

        private void ManifestFileItem_PropertyChanged(object sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName == nameof(ManifestFileItem.IsSelected))
            {
                UpdateManifestSelectionSummary();
            }
        }

        private bool FilterManifestFileItem(object obj)
        {
            if (obj is not ManifestFileItem item)
            {
                return false;
            }

            var filter = ManifestFileFilterTextBox.Text?.Trim();
            if (string.IsNullOrEmpty(filter))
            {
                return true;
            }

            if (ManifestRegexCheckBox.IsChecked == true)
            {
                try
                {
                    return Regex.IsMatch(item.FileName, filter, RegexOptions.IgnoreCase);
                }
                catch
                {
                    return false;
                }
            }

            return item.FileName.Contains(filter, StringComparison.OrdinalIgnoreCase);
        }

        private void ManifestFileFilterTextBox_TextChanged(object sender, TextChangedEventArgs e)
        {
            manifestFilesView.Refresh();
        }

        private void ManifestRegexCheckBox_Changed(object sender, RoutedEventArgs e)
        {
            manifestFilesView.Refresh();
        }

        private void SelectFilteredManifestFiles_Click(object sender, RoutedEventArgs e)
        {
            foreach (ManifestFileItem item in manifestFilesView)
            {
                item.IsSelected = true;
            }

            UpdateManifestSelectionSummary();
        }

        private void ClearManifestFiles_Click(object sender, RoutedEventArgs e)
        {
            foreach (var item in manifestFiles)
            {
                item.IsSelected = false;
            }

            UpdateManifestSelectionSummary();
        }

        private void UpdateManifestSelectionSummary()
        {
            if (loadedManifest == null)
            {
                ManifestSelectionSummaryText.Text = "No manifest loaded.";
                return;
            }

            var selected = manifestFiles.Where(f => f.IsSelected && !f.IsDirectory).ToList();
            ulong sum = 0;
            foreach (var f in selected)
            {
                sum += f.TotalSize;
            }

            ManifestSelectionSummaryText.Text = selected.Count == 0
                ? $"Showing {manifestFiles.Count:N0} entries. Check files to download selectively, or select a row for byte-range download."
                : $"{selected.Count:N0} files selected ({Formatting.FormatBytes(sum)})";
        }

        private void ExportManifestTxtButton_Click(object sender, RoutedEventArgs e)
        {
            if (loadedManifest == null)
            {
                MessageBox.Show(this, "Load a manifest first.", "No Manifest", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            var dialog = new SaveFileDialog
            {
                FileName = $"manifest_{loadedManifestDepotId}_{loadedManifestId}.txt",
                Filter = "Text files (*.txt)|*.txt|All files (*.*)|*.*",
            };

            if (dialog.ShowDialog() == true)
            {
                ContentDownloader.DumpManifestToTextFile(loadedManifestDepotId, loadedManifestId, loadedManifest, dialog.FileName);
                AppendLogLine($"Exported manifest summary to {dialog.FileName}");
            }
        }

        private void SaveFilelistTxtButton_Click(object sender, RoutedEventArgs e)
        {
            var selected = manifestFiles.Where(f => f.IsSelected && !f.IsDirectory).Select(f => f.FileName).ToList();
            if (selected.Count == 0)
            {
                MessageBox.Show(this, "Select at least one file in the manifest list first.", "No Files Selected", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            var dialog = new SaveFileDialog
            {
                FileName = $"filelist_{loadedManifestDepotId}.txt",
                Filter = "Text files (*.txt)|*.txt|All files (*.*)|*.*",
            };

            if (dialog.ShowDialog() == true)
            {
                File.WriteAllLines(dialog.FileName, selected);
                AppendLogLine($"Saved {selected.Count} paths to {dialog.FileName}");
            }
        }

        private async void DownloadSelectedFilesButton_Click(object sender, RoutedEventArgs e)
        {
            if (loadedManifest == null || currentAppId == 0)
            {
                MessageBox.Show(this, "Load a manifest first.", "No Manifest", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            var selected = manifestFiles.Where(f => f.IsSelected).Select(f => f.FileName.Replace('\\', '/')).ToList();
            if (selected.Count == 0)
            {
                MessageBox.Show(this, "Check one or more files in the manifest list to download.", "No Files Selected", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            await RunDownloadOperationAsync(async ct =>
            {
                ApplyDownloadSettingsToConfig(useFileList: true, selectedFiles: selected, range: null);
                var branch = (BranchComboBox.SelectedItem as BranchItem)?.Name ?? ContentDownloader.DEFAULT_BRANCH;
                await ContentDownloader.DownloadAppAsync(
                    currentAppId,
                    [(loadedManifestDepotId, loadedManifestId)],
                    branch,
                    GetConfiguredOs(),
                    GetConfiguredArch(),
                    GetConfiguredLanguage(),
                    LowViolenceCheckBox.IsChecked == true,
                    isUgc: false,
                    cancellationToken: ct);
            }, $"Downloading {selected.Count} selected file(s) from depot {loadedManifestDepotId}...");
        }

        private async void DownloadRangeButton_Click(object sender, RoutedEventArgs e)
        {
            if (loadedManifest == null || currentAppId == 0)
            {
                MessageBox.Show(this, "Load a manifest first.", "No Manifest", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            if (ManifestFilesGrid.SelectedItem is not ManifestFileItem file || file.IsDirectory)
            {
                MessageBox.Show(this, "Highlight a non-directory file row in the Manifest Browser first.", "Select a File", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            var dialog = new RangeDownloadWindow(file.FileName, file.TotalSize) { Owner = this };
            if (dialog.ShowDialog() != true)
            {
                return;
            }

            var range = new FileRange(file.FileName.Replace('\\', '/'), dialog.Offset, dialog.Length, dialog.OutputName);
            await RunDownloadOperationAsync(async ct =>
            {
                ApplyDownloadSettingsToConfig(useFileList: false, selectedFiles: null, range: range);
                var branch = (BranchComboBox.SelectedItem as BranchItem)?.Name ?? ContentDownloader.DEFAULT_BRANCH;
                await ContentDownloader.DownloadAppAsync(
                    currentAppId,
                    [(loadedManifestDepotId, loadedManifestId)],
                    branch,
                    GetConfiguredOs(),
                    GetConfiguredArch(),
                    GetConfiguredLanguage(),
                    LowViolenceCheckBox.IsChecked == true,
                    isUgc: false,
                    cancellationToken: ct);
            }, $"Downloading {dialog.Length:N0}-byte range of {file.FileName}...");
        }

        private async void StartDownloadButton_Click(object sender, RoutedEventArgs e)
        {
            if (currentAppId == 0)
            {
                return;
            }

            var selectedDepots = depots.Where(d => d.IsSelected).ToList();
            var depotManifestIds = new List<(uint, ulong)>();

            foreach (var d in selectedDepots)
            {
                var manifestId = ContentDownloader.INVALID_MANIFEST_ID;
                var txt = d.ManifestIdText?.Trim();
                if (!string.IsNullOrEmpty(txt))
                {
                    if (!ulong.TryParse(txt, NumberStyles.None, CultureInfo.InvariantCulture, out manifestId))
                    {
                        MessageBox.Show(this, $"Depot {d.DepotId} has an invalid Manifest ID '{txt}'.", "Invalid Manifest ID", MessageBoxButton.OK, MessageBoxImage.Warning);
                        return;
                    }
                }

                depotManifestIds.Add((d.DepotId, manifestId));
            }

            var branch = (BranchComboBox.SelectedItem as BranchItem)?.Name ?? ContentDownloader.DEFAULT_BRANCH;
            var label = depotManifestIds.Count > 0
                ? $"Downloading {depotManifestIds.Count} selected depot(s) for {currentAppDetails?.Name ?? currentAppId.ToString()}..."
                : $"Downloading all matching depots for {currentAppDetails?.Name ?? currentAppId.ToString()} (branch '{branch}')...";

            await RunDownloadOperationAsync(async ct =>
            {
                ApplyDownloadSettingsToConfig(useFileList: false, selectedFiles: null, range: null);
                await ContentDownloader.DownloadAppAsync(
                    currentAppId,
                    depotManifestIds,
                    branch,
                    GetConfiguredOs(),
                    GetConfiguredArch(),
                    GetConfiguredLanguage(),
                    LowViolenceCheckBox.IsChecked == true,
                    isUgc: false,
                    cancellationToken: ct);
            }, label);
        }

        private async void DownloadWorkshopButton_Click(object sender, RoutedEventArgs e)
        {
            if (!uint.TryParse(WorkshopAppIdTextBox.Text?.Trim(), out var appId) || appId == 0)
            {
                MessageBox.Show(this, "Please enter a valid AppID.", "Invalid AppID", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            if (!ulong.TryParse(WorkshopIdTextBox.Text?.Trim(), out var itemId) || itemId == 0)
            {
                MessageBox.Show(this, "Please enter a valid PublishedFile ID or UGC ID.", "Invalid ID", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            var isPubfile = PubfileRadio.IsChecked == true;
            await RunDownloadOperationAsync(async ct =>
            {
                ApplyDownloadSettingsToConfig(useFileList: false, selectedFiles: null, range: null);
                if (isPubfile)
                {
                    await ContentDownloader.DownloadPubfileAsync(appId, itemId, ct);
                }
                else
                {
                    await ContentDownloader.DownloadUGCAsync(appId, itemId, ct);
                }
            }, $"Downloading Workshop item {itemId} for App {appId}...");
        }

        private async Task RunDownloadOperationAsync(Func<CancellationToken, Task> action, string description)
        {
            if (isBusy)
            {
                return;
            }

            if (!await EnsureSteamConnectedAsync())
            {
                return;
            }

            isBusy = true;
            activeOperationCts = new CancellationTokenSource();
            StartDownloadButton.IsEnabled = false;
            DownloadSelectedFilesButton.IsEnabled = false;
            DownloadRangeButton.IsEnabled = false;
            DownloadWorkshopButton.IsEnabled = false;
            CancelDownloadButton.Visibility = Visibility.Visible;
            DownloadProgressBar.Value = 0;
            DownloadProgressBar.IsIndeterminate = true;
            ProgressStatusText.Text = description;
            AppendLogLine($"--- {description} ---");

            try
            {
                if (UseLancacheCheckBox.IsChecked == true)
                {
                    await Client.DetectLancacheServerAsync();
                }

                await Task.Run(() => action(activeOperationCts.Token), activeOperationCts.Token);

                DownloadProgressBar.IsIndeterminate = false;
                DownloadProgressBar.Value = 100;
                ProgressStatusText.Text = "Completed!";
                AppendLogLine("--- Download finished ---");
            }
            catch (OperationCanceledException)
            {
                DownloadProgressBar.IsIndeterminate = false;
                ProgressStatusText.Text = "Cancelled.";
                AppendLogLine("--- Download cancelled by user ---");
            }
            catch (Exception ex)
            {
                DownloadProgressBar.IsIndeterminate = false;
                ProgressStatusText.Text = $"Failed: {ex.Message}";
                AppendLogLine($"Error: {ex.Message}");
                MessageBox.Show(this, ex.Message, "Download Failed", MessageBoxButton.OK, MessageBoxImage.Error);
            }
            finally
            {
                // Reset transient per-download config flags
                ContentDownloader.Config.UsingFileList = false;
                ContentDownloader.Config.FilesToDownload = null;
                ContentDownloader.Config.FilesToDownloadRegex = null;
                ContentDownloader.Config.Range = null;

                activeOperationCts?.Dispose();
                activeOperationCts = null;
                isBusy = false;
                StartDownloadButton.IsEnabled = true;
                DownloadSelectedFilesButton.IsEnabled = true;
                DownloadRangeButton.IsEnabled = true;
                DownloadWorkshopButton.IsEnabled = true;
                CancelDownloadButton.Visibility = Visibility.Collapsed;
            }
        }

        private void CancelDownloadButton_Click(object sender, RoutedEventArgs e)
        {
            activeOperationCts?.Cancel();
            ProgressStatusText.Text = "Cancelling...";
        }

        private void ApplyDownloadSettingsToConfig(bool useFileList, List<string> selectedFiles, FileRange range)
        {
            var config = ContentDownloader.Config;
            config.InstallDirectory = string.IsNullOrWhiteSpace(InstallDirTextBox.Text) ? null : InstallDirTextBox.Text.Trim();
            config.VerifyAll = VerifyAllCheckBox.IsChecked == true;
            config.DownloadManifestOnly = ManifestOnlyCheckBox.IsChecked == true && !useFileList && range == null;

            config.DownloadAllPlatforms = TargetOsComboBox.SelectedItem is ComboBoxItem osItem && (string)osItem.Tag == "all";
            config.DownloadAllArchs = TargetArchComboBox.SelectedItem is ComboBoxItem archItem && (string)archItem.Tag == "all";
            config.DownloadAllLanguages = TargetLanguageComboBox.SelectedItem is ComboBoxItem langItem && (string)langItem.Tag == "all";

            config.MaxDownloads = int.TryParse(MaxDownloadsTextBox.Text?.Trim(), out var maxDl) && maxDl > 0 ? Math.Min(maxDl, 64) : 8;
            config.CellID = int.TryParse(CellIdTextBox.Text?.Trim(), out var cellId) && cellId >= 0 ? cellId : 0;
            config.LoginID = uint.TryParse(LoginIdTextBox.Text?.Trim(), out var loginId) ? loginId : null;

            if (!string.IsNullOrEmpty(BranchPasswordBox.Password))
            {
                config.BetaPassword = BranchPasswordBox.Password;
            }

            config.Range = range;
            if (useFileList && selectedFiles != null)
            {
                config.UsingFileList = true;
                config.FilesToDownload = new HashSet<string>(selectedFiles, StringComparer.OrdinalIgnoreCase);
                config.FilesToDownloadRegex = [];
            }
            else
            {
                config.UsingFileList = false;
                config.FilesToDownload = null;
                config.FilesToDownloadRegex = null;
            }
        }

        private string GetConfiguredOs()
        {
            if (TargetOsComboBox.SelectedItem is ComboBoxItem item && item.Tag is string tag && tag is not "auto" and not "all")
            {
                return tag;
            }

            return null;
        }

        private string GetConfiguredArch()
        {
            if (TargetArchComboBox.SelectedItem is ComboBoxItem item && item.Tag is string tag && tag is not "auto" and not "all")
            {
                return tag;
            }

            return null;
        }

        private string GetConfiguredLanguage()
        {
            if (TargetLanguageComboBox.SelectedItem is ComboBoxItem item && item.Tag is string tag && tag != "all")
            {
                return tag;
            }

            return null;
        }

        private void BrowseInstallDirButton_Click(object sender, RoutedEventArgs e)
        {
            var dialog = new OpenFolderDialog
            {
                Title = "Select Download Destination Folder",
            };

            if (!string.IsNullOrWhiteSpace(InstallDirTextBox.Text) && Directory.Exists(InstallDirTextBox.Text))
            {
                dialog.InitialDirectory = InstallDirTextBox.Text;
            }

            if (dialog.ShowDialog() == true)
            {
                InstallDirTextBox.Text = dialog.FolderName;
            }
        }

        private void OpenInstallDirButton_Click(object sender, RoutedEventArgs e)
        {
            var path = string.IsNullOrWhiteSpace(InstallDirTextBox.Text)
                ? Path.GetFullPath("depots")
                : Path.GetFullPath(InstallDirTextBox.Text.Trim());

            Directory.CreateDirectory(path);
            Process.Start(new ProcessStartInfo
            {
                FileName = path,
                UseShellExecute = true,
            });
        }

        private void InstallDirTextBox_TextChanged(object sender, TextChangedEventArgs e)
        {
            UpdateDownloadSummary();
        }

        private void UpdateDownloadSummary()
        {
            var count = depots.Count(d => d.IsSelected);
            var branchName = (BranchComboBox.SelectedItem as BranchItem)?.Name ?? ContentDownloader.DEFAULT_BRANCH;
            var appTitle = currentAppDetails?.Name ?? $"App {currentAppId}";

            if (currentAppId == 0)
            {
                DownloadSummaryText.Text = "Select a game to download.";
            }
            else if (count > 0)
            {
                DownloadSummaryText.Text = $"{count} depot(s) selected for {appTitle} (branch: {branchName})";
                StartDownloadButton.Content = $"Download {count} Depot(s)";
            }
            else
            {
                DownloadSummaryText.Text = $"No individual depots checked — will download all platform-matching depots for {appTitle} (branch: {branchName})";
                StartDownloadButton.Content = "Download All Matching";
            }

            var dest = string.IsNullOrWhiteSpace(InstallDirTextBox.Text)
                ? Path.GetFullPath("depots")
                : InstallDirTextBox.Text.Trim();
            DownloadDestinationSummaryText.Text = $"Destination: {dest}";
        }

        private void ToggleLogButton_Click(object sender, RoutedEventArgs e)
        {
            isLogCollapsed = !isLogCollapsed;
            if (isLogCollapsed)
            {
                LogTextBox.Visibility = Visibility.Collapsed;
                LogRowDefinition.MinHeight = 58;
                LogRowDefinition.Height = new GridLength(58);
                ToggleLogButton.Content = "Show Log";
            }
            else
            {
                LogTextBox.Visibility = Visibility.Visible;
                LogRowDefinition.MinHeight = 110;
                LogRowDefinition.Height = new GridLength(175);
                ToggleLogButton.Content = "Hide Log";
            }
        }

        private void CopyLogButton_Click(object sender, RoutedEventArgs e)
        {
            if (!string.IsNullOrEmpty(LogTextBox.Text))
            {
                Clipboard.SetText(LogTextBox.Text);
            }
        }

        private void ClearLogButton_Click(object sender, RoutedEventArgs e)
        {
            LogTextBox.Clear();
        }
    }
}
