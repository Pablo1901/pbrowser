using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Markup;
using Microsoft.UI.Xaml.XamlTypeInfo;
using PBrowser.Core.Services;
using PBrowser.Ui;
using Windows.Graphics;

namespace PBrowser;

public sealed class App : Application, IXamlMetadataProvider
{
    private readonly List<MainWindow> _windows = new();
    private AppServices? _services;
    private XamlControlsXamlMetaDataProvider? _xamlMetadataProvider;

    public App()
    {
        UnhandledException += (_, e) => CrashReporter.Report("UnhandledException", e.Exception);
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
            CrashReporter.Report("AppDomain.UnhandledException", e.ExceptionObject as Exception);
        TaskScheduler.UnobservedTaskException += (_, e) =>
            CrashReporter.Report("UnobservedTaskException", e.Exception);
    }

    public static new App Current => (App)Application.Current;

    /// <summary>The most recently created browser window, used to anchor file pickers.</summary>
    public MainWindow? ActiveWindow => _windows.Count > 0 ? _windows[^1] : null;

    /// <summary>Created lazily so an uninstall session never opens or recreates user data.</summary>
    public AppServices Services => _services ??= new AppServices();

    // Without App.xaml, WinUI needs this provider to resolve Microsoft.UI.Xaml.Controls types.
    private XamlControlsXamlMetaDataProvider XamlMetadataProvider =>
        _xamlMetadataProvider ??= new XamlControlsXamlMetaDataProvider();

    public IXamlType GetXamlType(Type type) => XamlMetadataProvider.GetXamlType(type);

    public IXamlType GetXamlType(string fullName) => XamlMetadataProvider.GetXamlType(fullName);

    public XmlnsDefinition[] GetXmlnsDefinitions() => XamlMetadataProvider.GetXmlnsDefinitions();

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        try
        {
            // Application.Resources is not ready in the Application constructor.
            // Add the WinUI control resources here, before the first window is built.
            Resources.MergedDictionaries.Add(new XamlControlsResources());
            Palette.ApplyAccentSetting(Services.Settings.Current.UseSystemAccentColor, Services.Settings.Current.AccentColor);
            if (IsUninstallRequested())
            {
                var uninstallWindow = new UninstallWindow();
                uninstallWindow.Closed += (_, _) => Exit();
                uninstallWindow.Activate();
                return;
            }
            CreateWindow(inPrivate: false, initialUrl: GetStartupUrl());
        }
        catch (Exception ex)
        {
            CrashReporter.Report("OnLaunched", ex, showDialog: true);
            throw;
        }
    }

    private static bool IsUninstallRequested()
    {
        foreach (var arg in Environment.GetCommandLineArgs().Skip(1))
        {
            if (string.Equals(arg.Trim(), "--uninstall", StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    public MainWindow CreateWindow(bool inPrivate, string? initialUrl = null)
    {
        var window = new MainWindow(Services, inPrivate, initialUrl);
        TrackWindow(window);
        window.Activate();
        return window;
    }

    /// <summary>Returns the app window that owns a top-level window handle, or null.</summary>
    internal MainWindow? FindWindowByHandle(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero)
            return null;
        foreach (var window in _windows.ToList())
        {
            try
            {
                if (window.MatchesWindowHandle(hwnd))
                    return window;
            }
            catch { }
        }
        return null;
    }

    /// <summary>Opens a new window that holds the tab dragged out of another window.</summary>
    internal MainWindow CreateWindowForTab(BrowserTabKind kind, string? url, Views.Pages.SettingsSection section, bool inPrivate, PointInt32 position)
    {
        var window = new MainWindow(Services, inPrivate, initialUrl: null, startWithNewTab: false, initialPosition: position);
        TrackWindow(window);
        window.OpenTransferredTab(kind, url, section);
        window.Activate();
        return window;
    }

    private void TrackWindow(MainWindow window)
    {
        _windows.Add(window);
        window.Closed += (_, _) => OnWindowClosed(window);
    }

    /// <summary>Asks every other window to reload its web tabs after the active profile changes.</summary>
    public void NotifyProfileChanged(MainWindow origin)
    {
        foreach (var window in _windows.ToList())
        {
            if (ReferenceEquals(window, origin))
                continue;
            try { window.OnProfileChangedExternally(); } catch { }
        }
    }

    /// <summary>Asks every other window to apply changed settings.</summary>
    public void NotifySettingsChanged(MainWindow origin)
    {
        foreach (var window in _windows.ToList())
        {
            if (ReferenceEquals(window, origin))
                continue;
            try { window.OnSettingsChangedExternally(); } catch { }
        }
    }

    /// <summary>
    /// Saves the web pages of every normal window for "Continue where you left
    /// off". Called on a short delay while browsing and when a window closes.
    /// </summary>
    public void SaveSessionNow()
    {
        try
        {
            var urls = new List<string>();
            foreach (var window in _windows.ToList())
            {
                if (urls.Count >= SessionStore.MaxUrls)
                    break;
                window.AppendSessionUrls(urls);
            }
            Services.Sessions.Save(urls);
        }
        catch (Exception ex)
        {
            CrashReporter.Report("Save session", ex);
        }
    }

    private void OnWindowClosed(MainWindow window)
    {
        _windows.Remove(window);
        if (_windows.Count == 0)
        {
            Services.Vault.Lock();
            Exit();
        }
    }

    private static string? GetStartupUrl()
    {
        foreach (var arg in Environment.GetCommandLineArgs().Skip(1))
        {
            var candidate = arg.Trim().Trim('"');
            if (UrlHelper.IsHttpUrl(candidate))
                return candidate;
        }
        return null;
    }
}
