using PBrowser.Core.Models;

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
    public string ChromiumUpdateFile => Path.Combine(Root, "chromium-update.json");
    public string AppUpdateFile => Path.Combine(Root, "app-update.json");
    public string SessionFile => Path.Combine(Root, "session.json");
    public string ExtensionsFolder => Path.Combine(Root, "Extensions");
    public string ExtensionPathsFile => Path.Combine(Root, "extension-paths.json");
    public string FaviconsFolder => Path.Combine(Root, "Favicons");
    public string WallpapersFolder => Path.Combine(Root, "Wallpapers");
    public string WebView2DataFolder => Path.Combine(Root, "WebView2");
    public string ProfilesFolder => Path.Combine(Root, "Profiles");
    public string ProfilePicturesFolder => Path.Combine(Root, "ProfilePictures");

    /// <summary>Returns the data folder for one profile.</summary>
    public string ProfileFolder(string profileId) =>
        Path.Combine(ProfilesFolder, NormalizeProfileKey(profileId));

    /// <summary>
    /// Returns the history file for a profile. The default profile keeps the
    /// original shared history file so existing data carries over.
    /// </summary>
    public string HistoryFileForProfile(string profileId) =>
        IsDefaultProfile(profileId)
            ? HistoryFile
            : Path.Combine(ProfileFolder(profileId), "history.json");

    /// <summary>
    /// Returns the bookmarks file for a profile. The default profile keeps the
    /// original shared bookmarks file so existing data carries over.
    /// </summary>
    public string BookmarksFileForProfile(string profileId) =>
        IsDefaultProfile(profileId)
            ? BookmarksFile
            : Path.Combine(ProfileFolder(profileId), "bookmarks.json");

    /// <summary>Makes a profile ID safe to use as a folder name.</summary>
    public static string NormalizeProfileKey(string? profileId)
    {
        var text = (profileId ?? "").Trim();
        if (text.Length == 0 || text.Length > 40)
            return BrowserSettings.DefaultProfileId;
        foreach (var ch in text)
        {
            if (!char.IsAsciiLetterOrDigit(ch) && ch is not '-' and not '_')
                return BrowserSettings.DefaultProfileId;
        }
        return text;
    }

    private static bool IsDefaultProfile(string? profileId) =>
        string.Equals(NormalizeProfileKey(profileId), BrowserSettings.DefaultProfileId, StringComparison.OrdinalIgnoreCase);

    public void EnsureCreated() => Directory.CreateDirectory(Root);
}
