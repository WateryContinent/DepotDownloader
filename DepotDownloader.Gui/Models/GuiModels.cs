// This file is subject to the terms and conditions defined
// in file 'LICENSE', which is part of this source code package.

using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows.Input;
using System.Windows.Media;

namespace DepotDownloader.Gui.Models
{
    internal abstract class ObservableObject : INotifyPropertyChanged
    {
        public event PropertyChangedEventHandler PropertyChanged;

        protected void OnPropertyChanged([CallerMemberName] string propertyName = null)
        {
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
        }

        protected bool SetProperty<T>(ref T field, T value, [CallerMemberName] string propertyName = null)
        {
            if (EqualityComparer<T>.Default.Equals(field, value))
            {
                return false;
            }

            field = value;
            OnPropertyChanged(propertyName);
            return true;
        }
    }

    internal sealed class RelayCommand : ICommand
    {
        private readonly Action<object> execute;
        private readonly Func<object, bool> canExecute;

        public RelayCommand(Action<object> execute, Func<object, bool> canExecute = null)
        {
            this.execute = execute;
            this.canExecute = canExecute;
        }

        public event EventHandler CanExecuteChanged
        {
            add => CommandManager.RequerySuggested += value;
            remove => CommandManager.RequerySuggested -= value;
        }

        public bool CanExecute(object parameter) => canExecute?.Invoke(parameter) ?? true;

        public void Execute(object parameter) => execute(parameter);
    }

    internal sealed class GameSearchResultItem : ObservableObject
    {
        private ImageSource thumbnail;

        public uint AppId { get; init; }
        public string Name { get; init; }
        public string Type { get; init; }
        public string TinyImageUrl { get; init; }
        public string HeaderImageUrl { get; init; }
        public string PriceText { get; init; }
        public string PlatformsText { get; init; }

        public string Subtitle => string.IsNullOrEmpty(PlatformsText)
            ? $"AppID {AppId}"
            : $"AppID {AppId} • {PlatformsText}";

        public ImageSource Thumbnail
        {
            get => thumbnail;
            set => SetProperty(ref thumbnail, value);
        }
    }

    internal sealed class BranchItem : ObservableObject
    {
        private bool isUnlocked;

        public string Name { get; init; }
        public uint BuildId { get; init; }
        public long TimeUpdated { get; init; }
        public bool PasswordRequired { get; init; }
        public string Description { get; init; }

        public bool IsUnlocked
        {
            get => isUnlocked;
            set
            {
                if (SetProperty(ref isUnlocked, value))
                {
                    OnPropertyChanged(nameof(DisplayLabel));
                }
            }
        }

        public string UpdatedText => TimeUpdated > 0
            ? DateTimeOffset.FromUnixTimeSeconds(TimeUpdated).LocalDateTime.ToString("yyyy-MM-dd HH:mm")
            : "Unknown";

        public string DisplayLabel
        {
            get
            {
                var lockTag = PasswordRequired ? (IsUnlocked ? " [Unlocked]" : " [Locked]") : string.Empty;
                var buildTag = BuildId > 0 ? $" (Build {BuildId})" : string.Empty;
                return $"{Name}{buildTag}{lockTag}";
            }
        }
    }

    internal sealed class BranchManifestChoice
    {
        public string BranchName { get; init; }
        public ulong ManifestId { get; init; }
        public ulong Size { get; init; }
        public string Label => Size > 0
            ? $"{BranchName}: {ManifestId} ({Formatting.FormatBytes(Size)})"
            : $"{BranchName}: {ManifestId}";
    }

    internal sealed class DepotItem : ObservableObject
    {
        private bool isSelected;
        private string manifestIdText;
        private string activeBranchSizeText;

        public uint DepotId { get; init; }
        public string Name { get; init; }
        public string OsList { get; init; }
        public string OsArch { get; init; }
        public string Language { get; init; }
        public bool LowViolence { get; init; }
        public bool Optional { get; init; }
        public uint DlcAppId { get; init; }
        public uint SharedInstallFromAppId { get; init; }
        public ulong MaxSize { get; init; }
        public bool HasAccess { get; init; }
        public Dictionary<string, DepotBranchManifestInfo> BranchManifests { get; init; } = [];
        public List<BranchManifestChoice> AvailableBranchManifests { get; init; } = [];

        public bool IsSelected
        {
            get => isSelected;
            set => SetProperty(ref isSelected, value);
        }

        public string ManifestIdText
        {
            get => manifestIdText;
            set => SetProperty(ref manifestIdText, value);
        }

        public string ActiveBranchSizeText
        {
            get => activeBranchSizeText;
            set => SetProperty(ref activeBranchSizeText, value);
        }

        public string MaxSizeText => MaxSize > 0 ? Formatting.FormatBytes(MaxSize) : "—";

        public string AccessText => HasAccess ? "Accessible" : "No License";

        public string TagsText
        {
            get
            {
                var parts = new List<string>();
                if (!string.IsNullOrWhiteSpace(OsList)) parts.Add(OsList);
                if (!string.IsNullOrWhiteSpace(OsArch)) parts.Add($"{OsArch}-bit");
                if (!string.IsNullOrWhiteSpace(Language)) parts.Add(Language);
                if (LowViolence) parts.Add("LV");
                if (Optional) parts.Add("Optional");
                if (DlcAppId != 0) parts.Add($"DLC {DlcAppId}");
                if (SharedInstallFromAppId != 0) parts.Add($"Shared:{SharedInstallFromAppId}");
                return parts.Count > 0 ? string.Join(" • ", parts) : "All platforms";
            }
        }

        public void ApplyBranch(string branchName)
        {
            if (BranchManifests.TryGetValue(branchName, out var info))
            {
                ManifestIdText = info.ManifestId.ToString();
                ActiveBranchSizeText = info.Size > 0
                    ? Formatting.FormatBytes(info.Size)
                    : (MaxSize > 0 ? Formatting.FormatBytes(MaxSize) : "—");
            }
            else
            {
                ManifestIdText = string.Empty;
                ActiveBranchSizeText = MaxSize > 0 ? Formatting.FormatBytes(MaxSize) : "—";
            }
        }
    }

    internal sealed class ManifestFileItem : ObservableObject
    {
        private bool isSelected;

        public string FileName { get; init; }
        public ulong TotalSize { get; init; }
        public int ChunkCount { get; init; }
        public string FlagsText { get; init; }
        public string Sha1Hex { get; init; }
        public bool IsDirectory { get; init; }

        public bool IsSelected
        {
            get => isSelected;
            set => SetProperty(ref isSelected, value);
        }

        public string SizeText => IsDirectory ? "<DIR>" : Formatting.FormatBytes(TotalSize);
    }

    internal static class Formatting
    {
        public static string FormatBytes(ulong bytes)
        {
            string[] units = ["B", "KB", "MB", "GB", "TB"];
            double value = bytes;
            var idx = 0;
            while (value >= 1024.0 && idx < units.Length - 1)
            {
                value /= 1024.0;
                idx++;
            }

            return idx == 0 ? $"{bytes:N0} B" : $"{value:0.##} {units[idx]}";
        }
    }
}
