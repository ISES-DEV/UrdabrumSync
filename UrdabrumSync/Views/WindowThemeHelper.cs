using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace UrdabrumSync.Views
{
    internal static class WindowThemeHelper
    {
        private const int DwmUseImmersiveDarkMode = 20;
        private const int DwmUseImmersiveDarkModeLegacy = 19;

        [DllImport("dwmapi.dll")]
        private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

        public static void ApplyDarkTitleBar(Window window)
        {
            if (window == null)
            {
                return;
            }

            window.SourceInitialized += (sender, args) =>
            {
                try
                {
                    var hwnd = new WindowInteropHelper(window).Handle;
                    if (hwnd == IntPtr.Zero)
                    {
                        return;
                    }

                    var enabled = 1;
                    var hr = DwmSetWindowAttribute(hwnd, DwmUseImmersiveDarkMode, ref enabled, Marshal.SizeOf(typeof(int)));
                    if (hr != 0)
                    {
                        DwmSetWindowAttribute(hwnd, DwmUseImmersiveDarkModeLegacy, ref enabled, Marshal.SizeOf(typeof(int)));
                    }
                }
                catch
                {
                }
            };
        }
    }
}
