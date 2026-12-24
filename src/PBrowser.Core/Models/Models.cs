using System.Text.Json.Serialization;

namespace PBrowser.Core.Models;

public sealed class BookmarkEntry
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Title { get; set; } = "";
    public string Url { get; set; } = "";
    public DateTimeOffset DateAdded { get; set; } = DateTimeOffset.UtcNow;

    public BookmarkEntry Clone() => new()
    {
        Id = Id,
        Title = Title,
        Url = Url,
        DateAdded = DateAdded
    };
}

/// <summary>A quick link chosen by the user on the new tab page.</summary>
public sealed class QuickLink
{
    public string Title { get; set; } = "";
    public string Url { get; set; } = "";

    public QuickLink Clone() => new()
    {
        Title = Title,
        Url = Url
    };
}

public sealed class HistoryEntry
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Title { get; set; } = "";
    public string Url { get; set; } = "";
    public DateTimeOffset VisitedAt { get; set; } = DateTimeOffset.UtcNow;
    public int VisitCount { get; set; } = 1;

    public HistoryEntry Clone() => new()
    {
        Id = Id,
        Title = Title,
        Url = Url,
        VisitedAt = VisitedAt,
        VisitCount = VisitCount
    };
}

public enum DownloadState
{
    InProgress,
    Paused,
    Completed,
    Interrupted,
    Cancelled
}

public sealed class DownloadRecord
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string FileName { get; set; } = "";
    public string Url { get; set; } = "";
    public string FullPath { get; set; } = "";
    public long BytesReceived { get; set; }
    public long TotalBytes { get; set; }
    public DownloadState State { get; set; } = DownloadState.InProgress;
    public DateTimeOffset StartedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset? CompletedAt { get; set; }

    [JsonIgnore]
    public double Progress => TotalBytes > 0
        ? Math.Clamp((double)BytesReceived / TotalBytes, 0, 1)
        : 0;

    public DownloadRecord Clone() => new()
    {
        Id = Id,
        FileName = FileName,
        Url = Url,
        FullPath = FullPath,
        BytesReceived = BytesReceived,
        TotalBytes = TotalBytes,
        State = State,
        StartedAt = StartedAt,
        CompletedAt = CompletedAt
    };
}

/// <summary>IDs of the optional buttons that can be shown on the toolbar or the sidebar.</summary>
public static class BrowserItemIds
{
    public const string NewTab = "newtab";
    public const string Home = "home";
    public const string Bookmarks = "bookmarks";
    public const string History = "history";
    public const string Downloads = "downloads";
    public const string Extensions = "extensions";
    public const string Settings = "settings";

    /// <summary>Every optional item, in the order used by the sidebar.</summary>
    public static readonly string[] All = { NewTab, Home, Bookmarks, History, Downloads, Extensions, Settings };

    /// <summary>Items that can also be placed on the toolbar (the tab strip already has a New tab button).</summary>
    public static readonly string[] ToolbarChoices = { Home, Bookmarks, History, Downloads, Extensions, Settings };
}

/// <summary>A web app pinned to the sidebar.</summary>
public sealed class PinnedApp
{
    public string Title { get; set; } = "";
    public string Url { get; set; } = "";

    public PinnedApp Clone() => new()
    {
        Title = Title,
        Url = Url
    };
}

/// <summary>A local browser profile. Cookies and site data are kept apart per profile.</summary>
public sealed class BrowserProfile
{
    public const int ColorCount = 8;

    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = "Personal";
    public int ColorIndex { get; set; }
    // Empty means use the letter avatar; otherwise this is a copied image file.
    public string PicturePath { get; set; } = "";

    public BrowserProfile Clone() => new()
    {
        Id = Id,
        Name = Name,
        ColorIndex = ColorIndex,
        PicturePath = PicturePath
    };
}

/// <summary>A language that can be sent to WebView2 as the preferred language.</summary>
public sealed record LanguageOption(string Code, string Name);

public static class LanguageCatalog
{
    public const string SystemCode = "";

    public static IReadOnlyList<LanguageOption> All { get; } = new[]
    {
        new LanguageOption("en-US", "English (United States)"),
        new LanguageOption("en-GB", "English (United Kingdom)"),
        new LanguageOption("de-DE", "Deutsch"),
        new LanguageOption("es-ES", "Español"),
        new LanguageOption("fr-FR", "Français"),
        new LanguageOption("it-IT", "Italiano"),
        new LanguageOption("nl-NL", "Nederlands"),
        new LanguageOption("pl-PL", "Polski"),
        new LanguageOption("pt-BR", "Português (Brasil)"),
        new LanguageOption("ru-RU", "Русский"),
        new LanguageOption("tr-TR", "Türkçe"),
        new LanguageOption("ja-JP", "日本語"),
        new LanguageOption("ko-KR", "한국어"),
        new LanguageOption("zh-CN", "中文 (简体)"),
        new LanguageOption("zh-TW", "中文 (繁體)")
    };

    /// <summary>Returns a supported code, or the empty string for "use the Windows language".</summary>
    public static string Normalize(string? code)
    {
        var text = (code ?? "").Trim();
        if (text.Length == 0)
            return SystemCode;
        var match = All.FirstOrDefault(l => string.Equals(l.Code, text, StringComparison.OrdinalIgnoreCase));
        return match?.Code ?? SystemCode;
    }

    public static string GetDisplayName(string? code)
    {
        var normalized = Normalize(code);
        return All.FirstOrDefault(l => l.Code == normalized)?.Name ?? "Use Windows display language";
    }
}

public sealed class BrowserSettings
{
    public const string DefaultTheme = "System";
    public const string DefaultSearchEngine = "Bing";
    public const string DefaultSidebarPosition = "Left";
    public const int MaxPinnedApps = 20;
    public const int MaxPinnedExtensions = 20;

    public const string DefaultProfileId = "default";
    public const int MaxProfiles = 8;

    public const int MaxQuickLinks = 8;
    public const string QuickLinksOneRow = "1x4";
    public const string QuickLinksTwoRows = "2x8";
    public const string DefaultQuickLinksLayout = QuickLinksTwoRows;

    public const string StartupNewTab = "NewTab";
    public const string StartupContinue = "Continue";
    public const string StartupOpenPage = "OpenPage";
    public const string DefaultStartupBehavior = StartupNewTab;
    public const int MaxStartupUrlLength = 2048;

    public const string DefaultTrackingPreventionLevel = "Balanced";
    public const string DefaultScrollBarStyle = "Default";

    public string Theme { get; set; } = DefaultTheme;
    // Accent color: when UseSystemAccentColor is true, PBrowser follows the
    // Windows accent colour. Otherwise AccentColor holds a custom hex colour.
    public bool UseSystemAccentColor { get; set; } = true;
    public string AccentColor { get; set; } = "";
    public string SearchEngine { get; set; } = DefaultSearchEngine;
    public bool UseMica { get; set; } = true;
    // Rounded page corners with a thin frame and a small gap from the window edge.
    public bool ShowPageFrame { get; set; } = true;
    public bool ShowBookmarksBar { get; set; }
    public bool AutoUpdateChromium { get; set; } = true;
    public bool AutoUpdateApp { get; set; } = true;
    public string DownloadsFolder { get; set; } = "";

    // Chrome customization
    public bool ShowSidebar { get; set; } = true;
    public string SidebarPosition { get; set; } = DefaultSidebarPosition;
    public List<string> ToolbarItems { get; set; } = DefaultToolbarItems();
    public List<string> SidebarItems { get; set; } = DefaultSidebarItems();
    public List<PinnedApp> PinnedApps { get; set; } = new();
    // Extension IDs pinned to the toolbar or the sidebar.
    public List<string> PinnedToolbarExtensions { get; set; } = new();
    public List<string> PinnedSidebarExtensions { get; set; } = new();

    // New tab page
    public bool NewTabShowQuickLinks { get; set; } = true;
    public bool NewTabShowRecent { get; set; } = true;
    public bool NewTabShowWeather { get; set; }
    public bool NewTabShowNews { get; set; }
    public List<string> NewTabNewsFeeds { get; set; } = new();
    public bool NewTabWallpaperEnabled { get; set; }
    public string NewTabWallpaperPath { get; set; } = "";
    public string NewTabWeatherCity { get; set; } = "";
    public double? NewTabWeatherLatitude { get; set; }
    public double? NewTabWeatherLongitude { get; set; }
    public bool NewTabWeatherFahrenheit { get; set; }
    public List<QuickLink> NewTabQuickLinks { get; set; } = new();
    public string NewTabQuickLinksLayout { get; set; } = DefaultQuickLinksLayout;

    // Profiles
    public List<BrowserProfile> Profiles { get; set; } = DefaultProfiles();
    public string ActiveProfileId { get; set; } = DefaultProfileId;

    // Privacy and security
    public bool SaveHistory { get; set; } = true;

    // Performance
    public bool MemorySaver { get; set; } = true;

    // On startup
    public string StartupBehavior { get; set; } = DefaultStartupBehavior;
    public string StartupUrl { get; set; } = "";

    // Languages
    public string PreferredLanguage { get; set; } = LanguageCatalog.SystemCode;

    // Flags
    public bool ForceDarkMode { get; set; }
    public bool DisableHardwareAcceleration { get; set; }

    // WebView2 page settings flags (defaults match PBrowser's previous
    // hard-coded engine settings and the WebView2 runtime defaults).
    public bool BrowserAcceleratorKeysEnabled { get; set; }
    public bool DefaultContextMenusEnabled { get; set; } = true;
    public bool ScriptDialogsEnabled { get; set; } = true;
    public bool DevToolsEnabled { get; set; } = true;
    public bool HostObjectsAllowed { get; set; } = true;
    public bool BuiltInErrorPageEnabled { get; set; } = true;
    public bool GeneralAutofillEnabled { get; set; } = true;
    public bool PasswordAutosaveEnabled { get; set; }
    public bool PinchZoomEnabled { get; set; } = true;
    public bool ReputationCheckingRequired { get; set; } = true;
    public bool ScriptEnabled { get; set; } = true;
    public bool StatusBarEnabled { get; set; } = true;
    public bool SwipeNavigationEnabled { get; set; } = true;
    public bool WebMessageEnabled { get; set; } = true;
    public bool ZoomControlEnabled { get; set; } = true;
    public bool NonClientRegionSupportEnabled { get; set; }

    // WebView2 profile and environment flags.
    public bool ServiceWorkerWebViewApisEnabled { get; set; }
    public string TrackingPreventionLevel { get; set; } = DefaultTrackingPreventionLevel;
    public string ScrollBarStyle { get; set; } = DefaultScrollBarStyle;
    public bool BrowserExtensionsEnabled { get; set; } = true;
    public bool TrackingPreventionEnabled { get; set; } = true;
    public bool SingleSignOnEnabled { get; set; }
    public bool CustomCrashReportingEnabled { get; set; }

    // Per-site zoom: site key (host without www.) -> zoom factor
    public Dictionary<string, double> SiteZoomLevels { get; set; } = new();

    // Last normal window placement
    public int? WindowX { get; set; }
    public int? WindowY { get; set; }
    public int? WindowWidth { get; set; }
    public int? WindowHeight { get; set; }
    public bool WindowMaximized { get; set; }

    [JsonIgnore]
    public BrowserProfile ActiveProfile =>
        Profiles.FirstOrDefault(p => string.Equals(p.Id, ActiveProfileId, StringComparison.OrdinalIgnoreCase))
        ?? Profiles.FirstOrDefault()
        ?? new BrowserProfile { Id = DefaultProfileId, Name = "Personal", ColorIndex = 0 };

    public static List<BrowserProfile> DefaultProfiles() => new()
    {
        new BrowserProfile { Id = DefaultProfileId, Name = "Personal", ColorIndex = 0 }
    };

    public static List<string> DefaultToolbarItems() => new() { BrowserItemIds.Home };

    public static List<string> DefaultSidebarItems() => new()
    {
        BrowserItemIds.NewTab,
        BrowserItemIds.Bookmarks,
        BrowserItemIds.History,
        BrowserItemIds.Downloads,
        BrowserItemIds.Extensions,
        BrowserItemIds.Settings
    };
}

/// <summary>Result of the last Chromium engine (WebView2 Runtime) update check.</summary>
public sealed class ChromiumUpdateState
{
    public DateTimeOffset? LastCheckedAt { get; set; }
    public string LastResult { get; set; } = "";
    public string LastCheckedVersion { get; set; } = "";
}

/// <summary>Result of the last PBrowser (app) update check against GitHub releases.</summary>
public sealed class AppUpdateState
{
    public DateTimeOffset? LastCheckedAt { get; set; }
    public string LastResult { get; set; } = "";
    public string LastCheckedVersion { get; set; } = "";
}
