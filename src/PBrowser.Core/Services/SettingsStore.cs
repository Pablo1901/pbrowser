using PBrowser.Core.Models;

namespace PBrowser.Core.Services;

public sealed class SettingsStore
{
    private static readonly string[] ValidThemes = { "System", "Light", "Dark" };
    private static readonly string[] ValidSidebarPositions = { "Left", "Right" };
    private static readonly string[] ValidStartupBehaviors =
        { BrowserSettings.StartupNewTab, BrowserSettings.StartupContinue, BrowserSettings.StartupOpenPage };
    private static readonly string[] ValidTrackingPreventionLevels = { "None", "Basic", "Balanced", "Strict" };
    private static readonly string[] ValidScrollBarStyles = { "Default", "FluentOverlay" };

    private readonly string _filePath;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public SettingsStore(string filePath)
    {
        _filePath = filePath;
        Current = JsonFile.Read<BrowserSettings>(filePath) ?? new BrowserSettings();
        Sanitize(Current);
    }

    public BrowserSettings Current { get; private set; }

    public async Task SaveAsync(BrowserSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        var copy = Clone(settings);
        Sanitize(copy);

        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            Current = copy;
            await JsonFile.WriteAsync(_filePath, copy).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task ResetAsync()
    {
        var defaults = new BrowserSettings();
        await SaveAsync(defaults).ConfigureAwait(false);
    }

    public static BrowserSettings Clone(BrowserSettings settings) => new()
    {
        Theme = settings.Theme,
        UseSystemAccentColor = settings.UseSystemAccentColor,
        AccentColor = settings.AccentColor,
        SearchEngine = settings.SearchEngine,
        UseMica = settings.UseMica,
        ShowPageFrame = settings.ShowPageFrame,
        ShowBookmarksBar = settings.ShowBookmarksBar,
        AutoUpdateChromium = settings.AutoUpdateChromium,
        AutoUpdateApp = settings.AutoUpdateApp,
        DownloadsFolder = settings.DownloadsFolder,
        ShowSidebar = settings.ShowSidebar,
        SidebarPosition = settings.SidebarPosition,
        ToolbarItems = settings.ToolbarItems is null ? BrowserSettings.DefaultToolbarItems() : new List<string>(settings.ToolbarItems),
        SidebarItems = settings.SidebarItems is null ? BrowserSettings.DefaultSidebarItems() : new List<string>(settings.SidebarItems),
        PinnedApps = settings.PinnedApps is null
            ? new List<PinnedApp>()
            : settings.PinnedApps.Where(a => a is not null).Select(a => a.Clone()).ToList(),
        PinnedToolbarExtensions = settings.PinnedToolbarExtensions is null ? new List<string>() : new List<string>(settings.PinnedToolbarExtensions),
        PinnedSidebarExtensions = settings.PinnedSidebarExtensions is null ? new List<string>() : new List<string>(settings.PinnedSidebarExtensions),
        NewTabShowQuickLinks = settings.NewTabShowQuickLinks,
        NewTabShowRecent = settings.NewTabShowRecent,
        NewTabShowWeather = settings.NewTabShowWeather,
        NewTabShowNews = settings.NewTabShowNews,
        NewTabNewsFeeds = settings.NewTabNewsFeeds is null ? new List<string>() : new List<string>(settings.NewTabNewsFeeds),
        NewTabWallpaperEnabled = settings.NewTabWallpaperEnabled,
        NewTabWallpaperPath = settings.NewTabWallpaperPath,
        NewTabWeatherCity = settings.NewTabWeatherCity,
        NewTabWeatherLatitude = settings.NewTabWeatherLatitude,
        NewTabWeatherLongitude = settings.NewTabWeatherLongitude,
        NewTabWeatherFahrenheit = settings.NewTabWeatherFahrenheit,
        NewTabQuickLinks = settings.NewTabQuickLinks is null
            ? new List<QuickLink>()
            : settings.NewTabQuickLinks.Where(l => l is not null).Select(l => l.Clone()).ToList(),
        NewTabQuickLinksLayout = settings.NewTabQuickLinksLayout,
        Profiles = settings.Profiles is null
            ? BrowserSettings.DefaultProfiles()
            : settings.Profiles.Where(p => p is not null).Select(p => p.Clone()).ToList(),
        ActiveProfileId = settings.ActiveProfileId,
        SaveHistory = settings.SaveHistory,
        MemorySaver = settings.MemorySaver,
        StartupBehavior = settings.StartupBehavior,
        StartupUrl = settings.StartupUrl,
        PreferredLanguage = settings.PreferredLanguage,
        ForceDarkMode = settings.ForceDarkMode,
        DisableHardwareAcceleration = settings.DisableHardwareAcceleration,
        BrowserAcceleratorKeysEnabled = settings.BrowserAcceleratorKeysEnabled,
        DefaultContextMenusEnabled = settings.DefaultContextMenusEnabled,
        ScriptDialogsEnabled = settings.ScriptDialogsEnabled,
        DevToolsEnabled = settings.DevToolsEnabled,
        HostObjectsAllowed = settings.HostObjectsAllowed,
        BuiltInErrorPageEnabled = settings.BuiltInErrorPageEnabled,
        GeneralAutofillEnabled = settings.GeneralAutofillEnabled,
        PasswordAutosaveEnabled = settings.PasswordAutosaveEnabled,
        PinchZoomEnabled = settings.PinchZoomEnabled,
        ReputationCheckingRequired = settings.ReputationCheckingRequired,
        ScriptEnabled = settings.ScriptEnabled,
        StatusBarEnabled = settings.StatusBarEnabled,
        SwipeNavigationEnabled = settings.SwipeNavigationEnabled,
        WebMessageEnabled = settings.WebMessageEnabled,
        ZoomControlEnabled = settings.ZoomControlEnabled,
        NonClientRegionSupportEnabled = settings.NonClientRegionSupportEnabled,
        ServiceWorkerWebViewApisEnabled = settings.ServiceWorkerWebViewApisEnabled,
        TrackingPreventionLevel = settings.TrackingPreventionLevel,
        ScrollBarStyle = settings.ScrollBarStyle,
        BrowserExtensionsEnabled = settings.BrowserExtensionsEnabled,
        TrackingPreventionEnabled = settings.TrackingPreventionEnabled,
        SingleSignOnEnabled = settings.SingleSignOnEnabled,
        CustomCrashReportingEnabled = settings.CustomCrashReportingEnabled,
        SiteZoomLevels = settings.SiteZoomLevels is null
            ? new Dictionary<string, double>()
            : new Dictionary<string, double>(settings.SiteZoomLevels),
        WindowX = settings.WindowX,
        WindowY = settings.WindowY,
        WindowWidth = settings.WindowWidth,
        WindowHeight = settings.WindowHeight,
        WindowMaximized = settings.WindowMaximized
    };

    private static void Sanitize(BrowserSettings settings)
    {
        if (!ValidThemes.Contains(settings.Theme, StringComparer.OrdinalIgnoreCase))
            settings.Theme = BrowserSettings.DefaultTheme;
        else
            settings.Theme = ValidThemes.First(t => t.Equals(settings.Theme, StringComparison.OrdinalIgnoreCase));

        var engine = SearchEngines.Get(settings.SearchEngine);
        settings.SearchEngine = engine.Name;

        settings.DownloadsFolder = (settings.DownloadsFolder ?? "").Trim();

        if (!ValidSidebarPositions.Contains(settings.SidebarPosition, StringComparer.OrdinalIgnoreCase))
            settings.SidebarPosition = BrowserSettings.DefaultSidebarPosition;
        else
            settings.SidebarPosition = ValidSidebarPositions.First(p => p.Equals(settings.SidebarPosition, StringComparison.OrdinalIgnoreCase));

        settings.ToolbarItems = SanitizeItems(settings.ToolbarItems, BrowserItemIds.ToolbarChoices);
        settings.SidebarItems = SanitizeItems(settings.SidebarItems, BrowserItemIds.All);
        settings.PinnedApps = SanitizePinnedApps(settings.PinnedApps);
        settings.PinnedToolbarExtensions = SanitizeExtensionIds(settings.PinnedToolbarExtensions);
        settings.PinnedSidebarExtensions = SanitizeExtensionIds(settings.PinnedSidebarExtensions);

        settings.NewTabWallpaperPath = (settings.NewTabWallpaperPath ?? "").Trim();
        if (settings.NewTabWallpaperPath.Length > 1024)
            settings.NewTabWallpaperPath = settings.NewTabWallpaperPath[..1024];
        settings.NewTabWeatherCity = (settings.NewTabWeatherCity ?? "").Trim();
        if (settings.NewTabWeatherCity.Length > 80)
            settings.NewTabWeatherCity = settings.NewTabWeatherCity[..80];
        if (settings.NewTabWeatherLatitude is not double latitude || latitude is < -90 or > 90 || double.IsNaN(latitude)
            || settings.NewTabWeatherLongitude is not double longitude || longitude is < -180 or > 180 || double.IsNaN(longitude))
        {
            settings.NewTabWeatherLatitude = null;
            settings.NewTabWeatherLongitude = null;
        }
        settings.NewTabQuickLinksLayout = string.Equals(
            settings.NewTabQuickLinksLayout, BrowserSettings.QuickLinksOneRow, StringComparison.OrdinalIgnoreCase)
            ? BrowserSettings.QuickLinksOneRow
            : BrowserSettings.QuickLinksTwoRows;
        settings.NewTabQuickLinks = SanitizeQuickLinks(settings.NewTabQuickLinks);

        var feeds = new List<string>();
        if (settings.NewTabNewsFeeds is not null)
        {
            foreach (var feed in settings.NewTabNewsFeeds)
            {
                if (feeds.Count >= 10)
                    break;
                var url = (feed ?? "").Trim();
                if (url.Length == 0 || url.Length > 2048)
                    continue;
                if (!UrlHelper.IsHttpUrl(url))
                    continue;
                if (feeds.Contains(url, StringComparer.OrdinalIgnoreCase))
                    continue;
                feeds.Add(url);
            }
        }
        settings.NewTabNewsFeeds = feeds;

        settings.Profiles = SanitizeProfiles(settings.Profiles);
        var activeProfile = settings.Profiles.FirstOrDefault(p =>
            string.Equals(p.Id, settings.ActiveProfileId, StringComparison.OrdinalIgnoreCase));
        settings.ActiveProfileId = (activeProfile ?? settings.Profiles[0]).Id;

        if (!ValidStartupBehaviors.Contains(settings.StartupBehavior, StringComparer.OrdinalIgnoreCase))
            settings.StartupBehavior = BrowserSettings.DefaultStartupBehavior;
        else
            settings.StartupBehavior = ValidStartupBehaviors.First(b =>
                b.Equals(settings.StartupBehavior, StringComparison.OrdinalIgnoreCase));

        var startupUrl = (settings.StartupUrl ?? "").Trim();
        if (startupUrl.Length > BrowserSettings.MaxStartupUrlLength)
            startupUrl = startupUrl[..BrowserSettings.MaxStartupUrlLength];
        settings.StartupUrl = UrlHelper.TryNormalizeSiteUrl(startupUrl, out var normalizedStartupUrl) ? normalizedStartupUrl : "";

        settings.PreferredLanguage = LanguageCatalog.Normalize(settings.PreferredLanguage);

        if (!ValidTrackingPreventionLevels.Contains(settings.TrackingPreventionLevel, StringComparer.OrdinalIgnoreCase))
            settings.TrackingPreventionLevel = BrowserSettings.DefaultTrackingPreventionLevel;
        else
            settings.TrackingPreventionLevel = ValidTrackingPreventionLevels.First(level =>
                level.Equals(settings.TrackingPreventionLevel, StringComparison.OrdinalIgnoreCase));

        if (!ValidScrollBarStyles.Contains(settings.ScrollBarStyle, StringComparer.OrdinalIgnoreCase))
            settings.ScrollBarStyle = BrowserSettings.DefaultScrollBarStyle;
        else
            settings.ScrollBarStyle = ValidScrollBarStyles.First(style =>
                style.Equals(settings.ScrollBarStyle, StringComparison.OrdinalIgnoreCase));

        var zoom = new Dictionary<string, double>();
        if (settings.SiteZoomLevels is not null)
        {
            foreach (var pair in settings.SiteZoomLevels)
            {
                if (zoom.Count >= 200)
                    break;
                var key = (pair.Key ?? "").Trim().ToLowerInvariant();
                if (key.Length == 0 || key.Length > 255 || double.IsNaN(pair.Value) || double.IsInfinity(pair.Value))
                    continue;
                var factor = Math.Clamp(Math.Round(pair.Value, 2), 0.25, 5.0);
                if (Math.Abs(factor - 1.0) < 0.001)
                    continue;
                zoom[key] = factor;
            }
        }
        settings.SiteZoomLevels = zoom;

        if (settings.WindowWidth is < 640 or > 20000) settings.WindowWidth = null;
        if (settings.WindowHeight is < 480 or > 20000) settings.WindowHeight = null;
        if (settings.WindowX is < -100000 or > 100000) settings.WindowX = null;
        if (settings.WindowY is < -100000 or > 100000) settings.WindowY = null;

        // Accent colour: a custom value must be a valid #RRGGBB (or #AARRGGBB) hex colour.
        settings.AccentColor = (settings.AccentColor ?? "").Trim();
        if (!settings.UseSystemAccentColor && !IsValidHexColor(settings.AccentColor))
        {
            settings.AccentColor = "#0078D4";
        }
    }

    private static bool IsValidHexColor(string value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return false;
        if (value.StartsWith("#", StringComparison.Ordinal))
            value = value[1..];
        if (value.Length != 6 && value.Length != 8)
            return false;
        foreach (var c in value)
        {
            if (!((c >= '0' && c <= '9') || (c >= 'a' && c <= 'f') || (c >= 'A' && c <= 'F')))
                return false;
        }
        return true;
    }

    private static List<QuickLink> SanitizeQuickLinks(List<QuickLink>? links)
    {
        var result = new List<QuickLink>();
        if (links is null)
            return result;
        foreach (var link in links)
        {
            if (result.Count >= BrowserSettings.MaxQuickLinks)
                break;
            if (link is null || !UrlHelper.TryNormalizeSiteUrl(link.Url, out var url))
                continue;
            if (result.Any(l => UrlHelper.NormalizeForCompare(l.Url) == UrlHelper.NormalizeForCompare(url)))
                continue;
            var title = (link.Title ?? "").Trim();
            if (title.Length == 0)
                title = UrlHelper.GetDisplayHost(url);
            if (title.Length > 80)
                title = title[..80];
            result.Add(new QuickLink { Title = title, Url = url });
        }
        return result;
    }

    private static List<BrowserProfile> SanitizeProfiles(List<BrowserProfile>? profiles)
    {
        var result = new List<BrowserProfile>();
        if (profiles is null)
            return BrowserSettings.DefaultProfiles();

        foreach (var profile in profiles)
        {
            if (result.Count >= BrowserSettings.MaxProfiles)
                break;
            if (profile is null)
                continue;

            // Profile IDs become part of the WebView2 profile name, so keep them
            // to letters, digits, dashes, and underscores.
            var id = SanitizeProfileId(profile.Id);
            if (id.Length == 0 || result.Any(p => p.Id.Equals(id, StringComparison.OrdinalIgnoreCase)))
                id = Guid.NewGuid().ToString("N");

            var name = (profile.Name ?? "").Trim();
            if (name.Length == 0)
                name = result.Count == 0 ? "Personal" : "Profile " + (result.Count + 1);
            if (name.Length > 40)
                name = name[..40];

            result.Add(new BrowserProfile
            {
                Id = id,
                Name = name,
                ColorIndex = Math.Clamp(profile.ColorIndex, 0, BrowserProfile.ColorCount - 1),
                PicturePath = SanitizeProfilePicture(profile.PicturePath)
            });
        }

        return result.Count > 0 ? result : BrowserSettings.DefaultProfiles();
    }

    private static string SanitizeProfileId(string? id)
    {
        var text = (id ?? "").Trim();
        if (text.Length == 0 || text.Length > 40)
            return "";
        foreach (var ch in text)
        {
            if (!char.IsAsciiLetterOrDigit(ch) && ch is not '-' and not '_')
                return "";
        }
        return text;
    }

    private static string SanitizeProfilePicture(string? path)
    {
        var text = (path ?? "").Trim();
        return text.Length > 1024 ? "" : text;
    }

    private static List<string> SanitizeItems(List<string>? items, string[] allowed)
    {
        var result = new List<string>();
        if (items is null)
            return result;
        foreach (var item in items)
        {
            var match = allowed.FirstOrDefault(a => a.Equals(item, StringComparison.OrdinalIgnoreCase));
            if (match is not null && !result.Contains(match))
                result.Add(match);
        }
        // Store in the canonical order so older files and mixed casing stay stable.
        return allowed.Where(a => result.Contains(a)).ToList();
    }

    private static List<string> SanitizeExtensionIds(List<string>? ids)
    {
        var result = new List<string>();
        if (ids is null)
            return result;
        foreach (var raw in ids)
        {
            if (result.Count >= BrowserSettings.MaxPinnedExtensions)
                break;
            var id = (raw ?? "").Trim().ToLowerInvariant();
            if (!ExtensionStoreLinks.IsValidExtensionId(id) || result.Contains(id))
                continue;
            result.Add(id);
        }
        return result;
    }

    private static List<PinnedApp> SanitizePinnedApps(List<PinnedApp>? apps)
    {
        var result = new List<PinnedApp>();
        if (apps is null)
            return result;
        foreach (var app in apps)
        {
            if (result.Count >= BrowserSettings.MaxPinnedApps)
                break;
            if (app is null || !UrlHelper.TryNormalizeSiteUrl(app.Url, out var url))
                continue;
            if (result.Any(p => UrlHelper.NormalizeForCompare(p.Url) == UrlHelper.NormalizeForCompare(url)))
                continue;
            var title = (app.Title ?? "").Trim();
            if (title.Length == 0)
                title = UrlHelper.GetDisplayHost(url);
            if (title.Length > 80)
                title = title[..80];
            result.Add(new PinnedApp { Title = title, Url = url });
        }
        return result;
    }
}
