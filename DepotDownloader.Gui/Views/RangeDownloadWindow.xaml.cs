// This file is subject to the terms and conditions defined
// in file 'LICENSE', which is part of this source code package.

using System.Globalization;
using System.IO;
using System.Windows;
using DepotDownloader.Gui.Models;
using DepotDownloader.Gui.Services;

namespace DepotDownloader.Gui.Views
{
    public partial class RangeDownloadWindow : Window
    {
        private readonly ulong totalFileSize;

        public ulong Offset { get; private set; }
        public ulong Length { get; private set; }
        public string OutputName { get; private set; }

        public RangeDownloadWindow(string fileName, ulong totalSize)
        {
            InitializeComponent();
            WindowThemeHelper.EnableDarkTitleBar(this);
            totalFileSize = totalSize;
            FileHeaderText.Text = $"{fileName} ({Formatting.FormatBytes(totalSize)} / {totalSize:N0} bytes)";
            LengthTextBox.Text = totalSize > 4096 ? "4096" : totalSize.ToString(CultureInfo.InvariantCulture);
            OutputNameTextBox.Text = Path.GetFileName(fileName) + ".range";
        }

        private void OkButton_Click(object sender, RoutedEventArgs e)
        {
            if (!ulong.TryParse(OffsetTextBox.Text?.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var start) ||
                !ulong.TryParse(LengthTextBox.Text?.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var length) ||
                length == 0 ||
                start > totalFileSize ||
                length > totalFileSize - start)
            {
                MessageBox.Show(this, $"Please enter a valid byte offset and length within 0..{totalFileSize:N0}.", "Invalid Range", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            var output = OutputNameTextBox.Text?.Trim();
            if (string.IsNullOrWhiteSpace(output) ||
                output is "." or ".." ||
                output.Contains('/') ||
                output.Contains('\\') ||
                output.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
            {
                MessageBox.Show(this, "Please enter a valid single filename (no directory separators).", "Invalid Filename", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            Offset = start;
            Length = length;
            OutputName = output;
            DialogResult = true;
        }

        private void CancelButton_Click(object sender, RoutedEventArgs e)
        {
            DialogResult = false;
        }
    }
}
