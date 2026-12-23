using System.Windows;

namespace PBrowser.Setup;

internal static class Program
{
    [STAThread]
    public static void Main()
    {
        var app = new Application
        {
            ShutdownMode = ShutdownMode.OnMainWindowClose,
            // Loads the Fluent theme and requests Mica from DWM on Windows 11 22H2+.
            ThemeMode = ThemeMode.System
        };
        app.Run(new SetupWindow());
    }
}
