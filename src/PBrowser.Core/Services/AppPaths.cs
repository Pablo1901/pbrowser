namespace PBrowser.Core.Services;

/// <summary>
/// File locations used by PBrowser. The root folder is supplied by the host
/// (%LOCALAPPDATA%\PBrowser in the app) so tests can use a temporary folder.
/// </summary>
public sealed class AppPaths
{
    public AppPaths(string root)
    {
        Root = root;
    }

    public string Root { get; }
    public string HistoryFile => Path.Combine(Root, "history.json");
    public string BookmarksFile => Path.Combine(Root, "bookmarks.json");
    public string DownloadsFile => Path.Combine(Root, "downloads.json");
    public string SettingsFile => Path.Combine(Root, "settings.json");
    public string VaultFile => Path.Combine(Root, "passwords.vault");
    public string ChromiumUpdateFile => Path.Combine(Root, "chromium-update.json");
    public string AppUpdateFile => Path.Combine(Root, "app-update.json");
    public string SessionFile => Path.Combine(Root, "session.json");
    public string ExtensionsFolder => Path.Combine(Root, "Extensions");
    public string ExtensionPathsFile => Path.Combine(Root, "extension-paths.json");
    public string FaviconsFolder => Path.Combine(Root, "Favicons");
    public string WallpapersFolder => Path.Combine(Root, "Wallpapers");
    public string WebView2DataFolder => Path.Combine(Root, "WebView2");

    public void EnsureCreated() => Directory.CreateDirectory(Root);
}
