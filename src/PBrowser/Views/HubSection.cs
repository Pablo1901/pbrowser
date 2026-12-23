namespace PBrowser.Views;

public enum HubSection
{
    Bookmarks,
    History,
    Downloads,
    Passwords,
    Extensions
}

public enum NoticeKind
{
    Informational,
    Success,
    Warning,
    Error
}

public sealed record BrowserExtensionItem(string Id, string Name, bool IsEnabled);

public enum DownloadAction
{
    Pause,
    Resume,
    Cancel
}
