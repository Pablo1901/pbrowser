using PBrowser.Core.Models;
using PBrowser.Core.Services;

namespace PBrowser.Core.Tests;

public class BookmarkStoreTests : IDisposable
{
    private readonly TempDirectory _temp = new();
    public void Dispose() => _temp.Dispose();

    [Fact]
    public async Task AddUpdateRemove_AndReload()
    {
        var path = _temp.File("bookmarks.json");
        var store = new BookmarkStore(path);

        var added = await store.AddAsync("Example", "example.com");
        Assert.Equal("https://example.com/", added.Url);
        Assert.Equal("Example", added.Title);
        Assert.NotNull(store.FindByUrl("https://example.com"));

        // Adding the same URL updates the title instead of duplicating.
        var again = await store.AddAsync("Example Renamed", "HTTPS://example.com/");
        Assert.Equal(added.Id, again.Id);
        Assert.Single(store.Items);

        var second = await store.AddAsync("", "https://docs.example.org/guide");
        Assert.Equal("", second.Title);

        Assert.True(await store.UpdateAsync(second.Id, "Docs", "https://docs.example.org/new"));
        Assert.Equal("Docs", store.FindById(second.Id)!.Title);
        Assert.Single(store.Search("docs"));

        var reloaded = new BookmarkStore(path);
        Assert.Equal(2, reloaded.Count);

        Assert.True(await reloaded.RemoveAsync(added.Id));
        Assert.False(await reloaded.RemoveAsync("missing"));
        Assert.Single(new BookmarkStore(path).Items);

        await reloaded.ClearAsync();
        Assert.Empty(new BookmarkStore(path).Items);
    }

    [Fact]
    public async Task Add_RejectsInvalidUrl()
    {
        var store = new BookmarkStore(_temp.File("bookmarks.json"));
        await Assert.ThrowsAsync<ArgumentException>(() => store.AddAsync("Bad", "javascript:alert(1)"));
        await Assert.ThrowsAsync<ArgumentException>(() => store.AddAsync("Bad", "not a url"));
    }

    [Fact]
    public async Task Update_ToExistingUrl_RemovesDuplicate()
    {
        var store = new BookmarkStore(_temp.File("bookmarks.json"));
        var a = await store.AddAsync("A", "https://a.example");
        var b = await store.AddAsync("B", "https://b.example");
        Assert.True(await store.UpdateAsync(b.Id, "B", "https://a.example"));
        Assert.Single(store.Items);
        Assert.Equal(b.Id, store.Items[0].Id);
        Assert.NotEqual(a.Id, store.Items[0].Id);

        Assert.False(await store.UpdateAsync("missing", "X", "https://x.example"));
    }
}

public class HistoryStoreTests : IDisposable
{
    private readonly TempDirectory _temp = new();
    public void Dispose() => _temp.Dispose();

    [Fact]
    public async Task AddVisit_IncrementsCountAndDeduplicatesUrl()
    {
        var path = _temp.File("history.json");
        var store = new HistoryStore(path);

        Assert.Null(await store.AddVisitAsync("chrome://settings", "Settings"));
        Assert.Null(await store.AddVisitAsync("not a url", "Bad"));

        var first = await store.AddVisitAsync("https://example.com/page#one", "Example Page");
        Assert.NotNull(first);
        Assert.Equal("https://example.com/page", first!.Url);
        Assert.Equal(1, first.VisitCount);

        var second = await store.AddVisitAsync("https://example.com/page#two", null);
        Assert.Equal(first.Id, second!.Id);
        Assert.Equal(2, second.VisitCount);
        Assert.Equal("Example Page", second.Title);

        await store.AddVisitAsync("https://other.example/", "Other");
        Assert.Equal(2, store.Count);
        Assert.Equal("https://other.example/", store.Recent(1)[0].Url);

        var reloaded = new HistoryStore(path);
        Assert.Equal(2, reloaded.Search("example").Count);
        Assert.Equal("https://example.com/page", reloaded.TopSites(2)[0].Url);
    }

    [Fact]
    public async Task TopSites_RanksByVisitCount()
    {
        var store = new HistoryStore(_temp.File("history.json"));
        await store.AddVisitAsync("https://one.example/", "One");
        await store.AddVisitAsync("https://two.example/", "Two");
        await store.AddVisitAsync("https://two.example/", "Two");
        await store.AddVisitAsync("https://two.example/", "Two");

        var top = store.TopSites(2);
        Assert.Equal("https://two.example/", top[0].Url);
        Assert.Equal(3, top[0].VisitCount);
    }

    [Fact]
    public async Task UpdateTitle_RemoveAndClear()
    {
        var path = _temp.File("history.json");
        var store = new HistoryStore(path);
        await store.AddVisitAsync("https://example.com", "example.com");
        Assert.True(await store.UpdateTitleAsync("https://example.com/", "Real Title"));
        Assert.Equal("Real Title", store.Entries[0].Title);

        Assert.True(await store.RemoveUrlAsync("https://example.com"));
        Assert.Empty(new HistoryStore(path).Entries);

        await store.AddVisitAsync("https://a.example", "A");
        await store.ClearAsync();
        Assert.Empty(new HistoryStore(path).Entries);
    }

    [Fact]
    public async Task EnforcesMaxEntries()
    {
        var store = new HistoryStore(_temp.File("history.json"), maxEntries: 10);
        for (var i = 0; i < 25; i++)
            await store.AddVisitAsync($"https://site{i}.example/", $"Site {i}");

        Assert.Equal(10, store.Count);
    }
}

public class DownloadAndSettingsStoreTests : IDisposable
{
    private readonly TempDirectory _temp = new();
    public void Dispose() => _temp.Dispose();

    [Fact]
    public async Task DownloadStore_Crud()
    {
        var path = _temp.File("downloads.json");
        var store = new DownloadStore(path);
        var record = new DownloadRecord
        {
            FileName = "file.zip",
            Url = "https://example.com/file.zip",
            FullPath = @"C:\Users\test\Downloads\file.zip",
            TotalBytes = 200,
            BytesReceived = 50,
            State = DownloadState.InProgress
        };

        await store.AddAsync(record);
        Assert.Equal(0.25, store.FindById(record.Id)!.Progress);

        record.BytesReceived = 200;
        record.State = DownloadState.Completed;
        record.CompletedAt = DateTimeOffset.UtcNow;
        Assert.True(await store.UpdateAsync(record));
        Assert.Equal(DownloadState.Completed, new DownloadStore(path).FindById(record.Id)!.State);

        Assert.False(await store.UpdateAsync(new DownloadRecord { Id = "missing" }));
        Assert.True(await store.RemoveAsync(record.Id));
        Assert.Empty(store.Items);
    }

    [Fact]
    public async Task DownloadStore_MarksUnfinishedRecordsAsInterruptedOnLoad()
    {
        var path = _temp.File("downloads.json");
        var store = new DownloadStore(path);
        var running = new DownloadRecord { FileName = "a.zip", State = DownloadState.InProgress };
        var paused = new DownloadRecord { FileName = "b.zip", State = DownloadState.Paused };
        var done = new DownloadRecord { FileName = "c.zip", State = DownloadState.Completed };
        await store.AddAsync(running);
        await store.AddAsync(paused);
        await store.AddAsync(done);

        var reloaded = new DownloadStore(path);
        Assert.Equal(DownloadState.Interrupted, reloaded.FindById(running.Id)!.State);
        Assert.Equal(DownloadState.Interrupted, reloaded.FindById(paused.Id)!.State);
        Assert.Equal(DownloadState.Completed, reloaded.FindById(done.Id)!.State);
        // The repaired state is saved too.
        Assert.Equal(DownloadState.Interrupted, new DownloadStore(path).FindById(running.Id)!.State);
    }

    [Fact]
    public async Task SettingsStore_SanitizesAndPersists()
    {
        var path = _temp.File("settings.json");
        var store = new SettingsStore(path);
        var settings = store.Current;
        settings.Theme = "dark";
        settings.SearchEngine = "duckduckgo";
        settings.ShowBookmarksBar = true;
        settings.AutoUpdateChromium = false;
        settings.BrowserAcceleratorKeysEnabled = true;
        settings.PasswordAutosaveEnabled = true;
        settings.NonClientRegionSupportEnabled = true;
        settings.TrackingPreventionLevel = "strict";
        settings.ScrollBarStyle = "fluentoverlay";
        settings.BrowserExtensionsEnabled = false;
        settings.CustomCrashReportingEnabled = true;
        await store.SaveAsync(settings);

        var reloaded = new SettingsStore(path);
        Assert.Equal("Dark", reloaded.Current.Theme);
        Assert.Equal("DuckDuckGo", reloaded.Current.SearchEngine);
        Assert.True(reloaded.Current.ShowBookmarksBar);
        Assert.False(reloaded.Current.AutoUpdateChromium);
        Assert.True(reloaded.Current.UseMica);
        Assert.True(reloaded.Current.BrowserAcceleratorKeysEnabled);
        Assert.True(reloaded.Current.PasswordAutosaveEnabled);
        Assert.True(reloaded.Current.NonClientRegionSupportEnabled);
        Assert.Equal("Strict", reloaded.Current.TrackingPreventionLevel);
        Assert.Equal("FluentOverlay", reloaded.Current.ScrollBarStyle);
        Assert.False(reloaded.Current.BrowserExtensionsEnabled);
        Assert.True(reloaded.Current.CustomCrashReportingEnabled);
        Assert.True(reloaded.Current.DefaultContextMenusEnabled);
        Assert.True(reloaded.Current.WebMessageEnabled);

        await reloaded.ResetAsync();
        var reset = new SettingsStore(path).Current;
        Assert.Equal("System", reset.Theme);
        Assert.True(reset.AutoUpdateChromium);
    }

    [Fact]
    public async Task SettingsStore_UnknownValuesFallBack()
    {
        var path = _temp.File("settings.json");
        await File.WriteAllTextAsync(path, """
            { "theme": "neon", "searchEngine": "nope", "useMica": false }
            """);
        var store = new SettingsStore(path);
        Assert.Equal("System", store.Current.Theme);
        Assert.Equal("Bing", store.Current.SearchEngine);
        Assert.False(store.Current.UseMica);
        Assert.True(store.Current.AutoUpdateChromium);
        Assert.Equal("Left", store.Current.SidebarPosition);
        Assert.True(store.Current.ShowSidebar);
        Assert.Equal("Balanced", store.Current.TrackingPreventionLevel);
        Assert.Equal("Default", store.Current.ScrollBarStyle);
        Assert.Equal(new[] { "home" }, store.Current.ToolbarItems);
        Assert.Contains("bookmarks", store.Current.SidebarItems);
        Assert.Empty(store.Current.PinnedApps);
    }

    [Fact]
    public async Task SettingsStore_SanitizesChromeCustomization()
    {
        var path = _temp.File("settings.json");
        var store = new SettingsStore(path);
        var settings = store.Current;
        settings.SidebarPosition = "right";
        settings.ShowSidebar = false;
        settings.ToolbarItems = new List<string> { "bookmarks", "unknown", "Bookmarks", "newtab", "history" };
        settings.SidebarItems = new List<string> { "settings", "nope" };
        settings.PinnedApps = new List<PinnedApp>
        {
            new() { Title = "  Docs  ", Url = "docs.example.org" },
            new() { Title = "Docs again", Url = "https://docs.example.org/" },
            new() { Title = "Bad", Url = "javascript:alert(1)" },
            new() { Title = "", Url = "https://news.example.com/" }
        };
        await store.SaveAsync(settings);

        var reloaded = new SettingsStore(path).Current;
        Assert.Equal("Right", reloaded.SidebarPosition);
        Assert.False(reloaded.ShowSidebar);
        // Canonical order, no duplicates, no unknown IDs, and New tab stays off the toolbar.
        Assert.Equal(new[] { "bookmarks", "history" }, reloaded.ToolbarItems);
        Assert.Equal(new[] { "settings" }, reloaded.SidebarItems);
        Assert.Equal(2, reloaded.PinnedApps.Count);
        Assert.Equal("Docs", reloaded.PinnedApps[0].Title);
        Assert.Equal("https://docs.example.org/", reloaded.PinnedApps[0].Url);
        Assert.Equal("news.example.com", reloaded.PinnedApps[1].Title);

        // Clone must not share the mutable lists with the store.
        var copy = SettingsStore.Clone(reloaded);
        copy.ToolbarItems.Add("downloads");
        copy.PinnedApps.Clear();
        Assert.Equal(2, reloaded.ToolbarItems.Count);
        Assert.Equal(2, reloaded.PinnedApps.Count);
    }
}

public class ChromiumUpdateStoreTests : IDisposable
{
    private readonly TempDirectory _temp = new();
    public void Dispose() => _temp.Dispose();

    [Fact]
    public async Task SavesAndReloadsLastCheck()
    {
        var path = _temp.File("chromium-update.json");
        var store = new ChromiumUpdateStore(path);
        Assert.Null(store.Current.LastCheckedAt);
        Assert.Equal("", store.Current.LastResult);

        var checkedAt = new DateTimeOffset(2026, 12, 23, 10, 30, 0, TimeSpan.Zero);
        await store.SaveAsync(new ChromiumUpdateState
        {
            LastCheckedAt = checkedAt,
            LastResult = "  Chromium engine 159.0.4402.78 is up to date.  ",
            LastCheckedVersion = " 159.0.4402.78 "
        });

        var reloaded = new ChromiumUpdateStore(path);
        Assert.Equal(checkedAt, reloaded.Current.LastCheckedAt);
        Assert.Equal("Chromium engine 159.0.4402.78 is up to date.", reloaded.Current.LastResult);
        Assert.Equal("159.0.4402.78", reloaded.Current.LastCheckedVersion);

        // Saving must not keep a reference to the caller's object.
        var state = new ChromiumUpdateState { LastResult = "First" };
        await reloaded.SaveAsync(state);
        state.LastResult = "Changed";
        Assert.Equal("First", reloaded.Current.LastResult);
    }

    [Fact]
    public void InvalidFileFallsBackToEmptyState()
    {
        var path = _temp.File("chromium-update.json");
        File.WriteAllText(path, "not json");
        var store = new ChromiumUpdateStore(path);
        Assert.Null(store.Current.LastCheckedAt);
        Assert.Equal("", store.Current.LastResult);
        Assert.Equal("", store.Current.LastCheckedVersion);
    }
}

public class SettingsProfilesStartupAndSessionTests : IDisposable
{
    private readonly TempDirectory _temp = new();
    public void Dispose() => _temp.Dispose();

    [Fact]
    public async Task SettingsStore_SanitizesProfilesStartupAndLanguage()
    {
        var path = _temp.File("settings.json");
        var store = new SettingsStore(path);

        // Defaults for existing settings files that have no profile fields.
        Assert.Equal("default", store.Current.ActiveProfileId);
        Assert.Single(store.Current.Profiles);
        Assert.Equal("Personal", store.Current.Profiles[0].Name);
        Assert.True(store.Current.SaveHistory);
        Assert.True(store.Current.MemorySaver);
        Assert.Equal("NewTab", store.Current.StartupBehavior);
        Assert.Equal("", store.Current.StartupUrl);
        Assert.Equal("", store.Current.PreferredLanguage);

        var settings = store.Current;
        settings.Profiles = new List<BrowserProfile>
        {
            new() { Id = "default", Name = "  Work  ", ColorIndex = 99 },
            new() { Id = "default", Name = "", ColorIndex = -3 },
            new() { Id = "bad id!", Name = new string('x', 60), ColorIndex = 2 },
            null!
        };
        settings.ActiveProfileId = "DEFAULT";
        settings.StartupBehavior = "openpage";
        settings.StartupUrl = " example.com/start ";
        settings.PreferredLanguage = "de-de";
        settings.SaveHistory = false;
        settings.MemorySaver = false;
        await store.SaveAsync(settings);

        var reloaded = new SettingsStore(path).Current;
        Assert.Equal(3, reloaded.Profiles.Count);
        Assert.Equal("default", reloaded.Profiles[0].Id);
        Assert.Equal("Work", reloaded.Profiles[0].Name);
        Assert.Equal(BrowserProfile.ColorCount - 1, reloaded.Profiles[0].ColorIndex);
        Assert.NotEqual("default", reloaded.Profiles[1].Id);
        Assert.Equal(32, reloaded.Profiles[1].Id.Length);
        Assert.Equal("Profile 2", reloaded.Profiles[1].Name);
        Assert.Equal(0, reloaded.Profiles[1].ColorIndex);
        Assert.Equal(40, reloaded.Profiles[2].Name.Length);
        Assert.Equal(2, reloaded.Profiles[2].ColorIndex);
        Assert.Equal("default", reloaded.ActiveProfileId);
        Assert.Equal("OpenPage", reloaded.StartupBehavior);
        Assert.Equal("https://example.com/start", reloaded.StartupUrl);
        Assert.Equal("de-DE", reloaded.PreferredLanguage);
        Assert.False(reloaded.SaveHistory);
        Assert.False(reloaded.MemorySaver);
        Assert.Equal("Work", reloaded.ActiveProfile.Name);

        // Clone must not share the profile list with the store.
        var copy = SettingsStore.Clone(reloaded);
        copy.Profiles.Clear();
        copy.Profiles.Add(new BrowserProfile { Id = "other", Name = "Other" });
        Assert.Equal(3, reloaded.Profiles.Count);
    }

    [Fact]
    public async Task SettingsStore_ProfileAndStartupFallbacks()
    {
        var path = _temp.File("settings.json");
        await File.WriteAllTextAsync(path, """
            {
              "startupBehavior": "nope",
              "startupUrl": "javascript:alert(1)",
              "preferredLanguage": "xx-YY",
              "activeProfileId": "missing",
              "profiles": []
            }
            """);
        var store = new SettingsStore(path);
        Assert.Equal("NewTab", store.Current.StartupBehavior);
        Assert.Equal("", store.Current.StartupUrl);
        Assert.Equal("", store.Current.PreferredLanguage);
        Assert.Single(store.Current.Profiles);
        Assert.Equal("default", store.Current.ActiveProfileId);
        Assert.Equal("default", store.Current.Profiles[0].Id);

        // More than MaxProfiles entries are cut off, and a missing active ID falls back to the first profile.
        var settings = store.Current;
        settings.Profiles = Enumerable.Range(0, 12)
            .Select(i => new BrowserProfile { Id = "p" + i, Name = "Profile " + i, ColorIndex = i })
            .ToList();
        settings.ActiveProfileId = "p9";
        await store.SaveAsync(settings);

        var reloaded = new SettingsStore(path).Current;
        Assert.Equal(BrowserSettings.MaxProfiles, reloaded.Profiles.Count);
        Assert.Equal("p0", reloaded.ActiveProfileId);
        Assert.Equal("Profile 3", reloaded.Profiles[3].Name);
    }

    [Fact]
    public void LanguageCatalog_NormalizesCodes()
    {
        Assert.Equal("", LanguageCatalog.Normalize(null));
        Assert.Equal("", LanguageCatalog.Normalize("unknown"));
        Assert.Equal("de-DE", LanguageCatalog.Normalize("de-de"));
        Assert.Equal("en-GB", LanguageCatalog.Normalize(" EN-gb "));
        Assert.Equal("Use Windows display language", LanguageCatalog.GetDisplayName(""));
        Assert.Equal("Deutsch", LanguageCatalog.GetDisplayName("de-DE"));
        Assert.Equal("pbbrowser://settings", UrlHelper.NormalizeAddress("pbbrowser://settings"));
    }

    [Fact]
    public void SessionStore_SanitizesAndReloads()
    {
        var path = _temp.File("session.json");
        var store = new SessionStore(path);
        Assert.Empty(store.Load());

        store.Save(new[]
        {
            "https://example.com/page#frag",
            "not a url",
            "https://example.com/page",
            "http://two.example/",
            "javascript:alert(1)"
        });
        var loaded = store.Load();
        Assert.Equal(new[] { "https://example.com/page", "http://two.example/" }, loaded);

        store.Save(Enumerable.Range(0, 40).Select(i => $"https://site{i}.example/"));
        Assert.Equal(SessionStore.MaxUrls, store.Load().Count);

        var badPath = _temp.File("bad-session.json");
        File.WriteAllText(badPath, "oops");
        Assert.Empty(new SessionStore(badPath).Load());
    }
}
