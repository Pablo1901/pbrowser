using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using Microsoft.Win32;

namespace PBrowser.Setup;

internal static class Native
{
    private const int DwmwaWindowCornerPreference = 33;

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

    public static int WindowsBuild { get; } = ReadWindowsBuild();

    public static bool IsWindows11 => WindowsBuild >= 22000;

    /// <summary>WPF's Fluent theme draws Mica through DWM on Windows 11 22H2 (build 22621) and later.</summary>
    public static bool SupportsMica => WindowsBuild >= 22621;

    private static int ReadWindowsBuild()
    {
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion");
            if (key?.GetValue("CurrentBuildNumber") is string text && int.TryParse(text, out var build))
                return build;
        }
        catch
        {
            // Fall back to the runtime version below.
        }
        return Environment.OSVersion.Version.Build;
    }

    public static void ApplyWindowAttributes(Window window)
    {
        try
        {
            var hwnd = new WindowInteropHelper(window).Handle;
            if (hwnd == IntPtr.Zero || !IsWindows11)
                return;
            var round = 2; // DWMWCP_ROUND
            _ = DwmSetWindowAttribute(hwnd, DwmwaWindowCornerPreference, ref round, sizeof(int));
        }
        catch
        {
            // Window chrome still works without rounded corners.
        }
    }

    public static bool IsDarkTheme()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            if (key?.GetValue("AppsUseLightTheme") is int value)
                return value == 0;
        }
        catch
        {
            // Use the light fallback.
        }
        return false;
    }
}
