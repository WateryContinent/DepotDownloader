// This file is subject to the terms and conditions defined
// in file 'LICENSE', which is part of this source code package.

using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace DepotDownloader.Gui.Services
{
    internal static class WindowThemeHelper
    {
        private const int DwmwaUseImmersiveDarkMode = 20;
        private const int DwmwaCaptionColor = 35;

        [DllImport("dwmapi.dll")]
        private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

        public static void EnableDarkTitleBar(Window window)
        {
            window.SourceInitialized += (_, _) =>
            {
                try
                {
                    var hwnd = new WindowInteropHelper(window).Handle;
                    if (hwnd == IntPtr.Zero)
                    {
                        return;
                    }

                    var useDark = 1;
                    _ = DwmSetWindowAttribute(hwnd, DwmwaUseImmersiveDarkMode, ref useDark, sizeof(int));

                    // COLORREF is 0x00BBGGRR -> match #14181E (R=0x14, G=0x18, B=0x1E)
                    var captionColor = 0x001E1814;
                    _ = DwmSetWindowAttribute(hwnd, DwmwaCaptionColor, ref captionColor, sizeof(int));
                }
                catch
                {
                    // Ignore on older Windows versions where attribute is unsupported
                }
            };
        }
    }
}
