// This file is subject to the terms and conditions defined
// in file 'LICENSE', which is part of this source code package.

using System.Windows;
using System.Windows.Input;
using DepotDownloader.Gui.Services;

namespace DepotDownloader.Gui.Views
{
    public partial class AuthCodeWindow : Window
    {
        public string Code { get; private set; }

        public AuthCodeWindow(string title, string prompt, bool previousCodeWasIncorrect)
        {
            InitializeComponent();
            WindowThemeHelper.EnableDarkTitleBar(this);
            TitleText.Text = title;
            PromptText.Text = prompt;
            ErrorBanner.Visibility = previousCodeWasIncorrect ? Visibility.Visible : Visibility.Collapsed;
            Loaded += (_, _) => CodeTextBox.Focus();
        }

        private void SubmitButton_Click(object sender, RoutedEventArgs e)
        {
            var text = CodeTextBox.Text?.Trim();
            if (string.IsNullOrEmpty(text))
            {
                return;
            }

            Code = text;
            DialogResult = true;
        }

        private void CancelButton_Click(object sender, RoutedEventArgs e)
        {
            DialogResult = false;
        }

        private void CodeTextBox_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter)
            {
                SubmitButton_Click(sender, e);
            }
            else if (e.Key == Key.Escape)
            {
                CancelButton_Click(sender, e);
            }
        }
    }
}
