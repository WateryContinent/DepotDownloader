// This file is subject to the terms and conditions defined
// in file 'LICENSE', which is part of this source code package.

using System;
using System.Threading.Tasks;

namespace DepotDownloader
{
    internal static class DownloaderEvents
    {
        public static Action<ulong, ulong> ProgressChanged { get; set; }
        public static Action<string> CurrentFileChanged { get; set; }
        public static Action<string> QrCodeChallenge { get; set; }
        public static Func<bool, Task<string>> RequestDeviceCodeAsync { get; set; }
        public static Func<string, bool, Task<string>> RequestEmailCodeAsync { get; set; }
        public static Action<string> DeviceConfirmationPrompt { get; set; }
    }
}
