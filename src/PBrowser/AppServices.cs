using Microsoft.Web.WebView2.Core;
using PBrowser.Core.Models;
using PBrowser.Core.Services;

namespace PBrowser;

/// <summary>
/// Long-lived services shared by every browser window in this process.
/// </summary>
public sealed class AppServices
{
    public AppServices(string? rootFolder = null)
    {
        var root = rootFolder ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "PBrowser");

        Paths = new AppPaths(root);
        Paths.EnsureCreated();

        Settings = new SettingsStore(Paths.SettingsFile);
        Downloads = new DownloadStore(Paths.DownloadsFile);
        ChromiumUpdates = new ChromiumUpdateStore(Paths.ChromiumUpdateFile);
        AppUpdates = new AppUpdateStore(Paths.AppUpdateFile);
        Sessions = new SessionStore(Paths.SessionFile);
        ExtensionFolders = new ExtensionFolderStore(Paths.ExtensionPathsFile);
        Favicons = new FaviconStore(Paths.FaviconsFolder);
        SitePermissions = new SitePermissionStore();
        Chromium = new ChromiumUpdater(Paths, ChromiumUpdates);
        App = new GitHubUpdater(Paths, AppUpdates);
    }

    private ExtensionStoreInstaller? _extensionStore;
    private Task<CoreWebView2Environment>? _environmentTask;
    private readonly object _profileStoresLock = new();
    private readonly Dictionary<string, HistoryStore> _historyStores = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, BookmarkStore> _bookmarkStores = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Downloads extension packages from the Chrome Web Store and Microsoft Edge Add-ons.</summary>
    public ExtensionStoreInstaller ExtensionStore =>
        _extensionStore ??= new ExtensionStoreInstaller(productVersion: ChromiumUpdater.GetInstalledVersion());

    /// <summary>Raised on a WebView2 thread when a newer runtime is installed while PBrowser runs.</summary>
    public event Action? NewBrowserVersionAvailable;

    /// <summary>
    /// One WebView2 environment is shared by every window and the extension
    /// host. The engine reads its start arguments (language, GPU flag) once, so
    /// a flag change applies after PBrowser restarts.
    /// </summary>
    public async Task<CoreWebView2Environment> GetEnvironmentAsync()
    {
        if (_environmentTask is not null)
        {
            try
            {
                return await _environmentTask.ConfigureAwait(false);
            }
            catch
            {
                _environmentTask = null;
                throw;
            }
        }

        _environmentTask = CreateEnvironmentAsync();
        try
        {
            return await _environmentTask.ConfigureAwait(false);
        }
        catch
        {
            _environmentTask = null;
            throw;
        }
    }

    private async Task<CoreWebView2Environment> CreateEnvironmentAsync()
    {
        Directory.CreateDirectory(Paths.WebView2DataFolder);
        var settings = Settings.Current;
        var options = new CoreWebView2EnvironmentOptions
        {
            AreBrowserExtensionsEnabled = settings.BrowserExtensionsEnabled,
            EnableTrackingPrevention = settings.TrackingPreventionEnabled,
            AllowSingleSignOnUsingOSPrimaryAccount = settings.SingleSignOnEnabled,
            IsCustomCrashReportingEnabled = settings.CustomCrashReportingEnabled,
            ScrollBarStyle = string.Equals(settings.ScrollBarStyle, "FluentOverlay", StringComparison.OrdinalIgnoreCase)
                ? CoreWebView2ScrollbarStyle.FluentOverlay
                : CoreWebView2ScrollbarStyle.Default
        };
        if (settings.DisableHardwareAcceleration)
            options.AdditionalBrowserArguments = "--disable-gpu";
        // WebView2 uses this language for its menus, dialogs, and the Accept-Language
        // header. It applies to new windows and after a restart.
        var language = LanguageCatalog.Normalize(settings.PreferredLanguage);
        if (language.Length > 0)
            options.Language = language;
        var environment = await CoreWebView2Environment.CreateWithOptionsAsync(null, Paths.WebView2DataFolder, options).AsTask().ConfigureAwait(false);
        try
        {
            // Existing WebViews keep the old version until PBrowser restarts.
            environment.NewBrowserVersionAvailable += (_, _) =>
            {
                try { NewBrowserVersionAvailable?.Invoke(); } catch { }
            };
        }
        catch
        {
            // Keep working when the event cannot be registered.
        }
        return environment;
    }

    public AppPaths Paths { get; }
    public DownloadStore Downloads { get; }
    public SettingsStore Settings { get; }

    /// <summary>History for the active profile.</summary>
    public HistoryStore History => GetHistory(Settings.Current.ActiveProfileId);

    /// <summary>Bookmarks for the active profile.</summary>
    public BookmarkStore Bookmarks => GetBookmarks(Settings.Current.ActiveProfileId);

    /// <summary>Returns the history store for one profile, loaded on first use.</summary>
    public HistoryStore GetHistory(string? profileId)
    {
        var key = AppPaths.NormalizeProfileKey(profileId);
        lock (_profileStoresLock)
        {
            if (!_historyStores.TryGetValue(key, out var store))
            {
                var path = Paths.HistoryFileForProfile(key);
                EnsureProfileDataFolder(path);
                store = new HistoryStore(path);
                _historyStores[key] = store;
            }
            return store;
        }
    }

    /// <summary>Returns the bookmark store for one profile, loaded on first use.</summary>
    public BookmarkStore GetBookmarks(string? profileId)
    {
        var key = AppPaths.NormalizeProfileKey(profileId);
        lock (_profileStoresLock)
        {
            if (!_bookmarkStores.TryGetValue(key, out var store))
            {
                var path = Paths.BookmarksFileForProfile(key);
                EnsureProfileDataFolder(path);
                store = new BookmarkStore(path);
                _bookmarkStores[key] = store;
            }
            return store;
        }
    }

    private static void EnsureProfileDataFolder(string filePath)
    {
        var folder = Path.GetDirectoryName(filePath);
        if (!string.IsNullOrEmpty(folder))
            Directory.CreateDirectory(folder);
    }
    public ChromiumUpdateStore ChromiumUpdates { get; }
    public AppUpdateStore AppUpdates { get; }
    public SessionStore Sessions { get; }
    public ExtensionFolderStore ExtensionFolders { get; }
    public FaviconStore Favicons { get; }
    public SitePermissionStore SitePermissions { get; }
    public ChromiumUpdater Chromium { get; }
    public GitHubUpdater App { get; }

    private WeatherService? _weather;
    private NewsService? _news;

    /// <summary>Reads weather data from Open-Meteo for the new tab page.</summary>
    public WeatherService Weather => _weather ??= new WeatherService();

    /// <summary>Reads top news headlines for the new tab page.</summary>
    public NewsService News => _news ??= new NewsService();

    public string SearchUrlTemplate => SearchEngines.Get(Settings.Current.SearchEngine).SearchUrlTemplate;

    public string EffectiveDownloadsFolder
    {
        get
        {
            var custom = Settings.Current.DownloadsFolder;
            if (!string.IsNullOrWhiteSpace(custom))
                return custom;

            var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            if (string.IsNullOrWhiteSpace(profile))
                profile = Paths.Root;
            return Path.Combine(profile, "Downloads", "PBrowser");
        }
    }
}
