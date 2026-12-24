namespace PBrowser.Views;

public enum HubSection
{
    Bookmarks,
    History,
    Downloads,
    Extensions
}

public enum NoticeKind
{
    Informational,
    Success,
    Warning,
    Error
}

public sealed record BrowserExtensionItem(string Id, string Name, bool IsEnabled, string IconPath = "", string AccessSummary = "");

public enum DownloadAction
{
    Pause,
    Resume,
    Cancel
}
