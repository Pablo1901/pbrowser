using System.Text;
using System.Text.Json;
using PBrowser.Core.Models;
using PBrowser.Core.Services;

namespace PBrowser.Core.Tests;

internal static class ImportFixtures
{
    public static string Path(string name) =>
        System.IO.Path.Combine(AppContext.BaseDirectory, "Fixtures", name);

}

public class SqliteDatabaseTests
{
    [Fact]
    public void ReadsChromiumStyleHistoryTableWithInteriorPagesAndOverflow()
    {
        var db = SqliteDatabase.Open(ImportFixtures.Path("sample.db"));
        Assert.False(db.IsEmpty);
        Assert.Contains("urls", db.TableNames);

        var rows = db.ReadTable("urls");
        Assert.Equal(302, rows.Count);

        SqliteRow? longRow = null;
        SqliteRow? unicodeRow = null;
        SqliteRow? firstRow = null;
        foreach (var row in rows)
        {
            var url = row.GetString("url") ?? "";
            if (url.StartsWith("https://long.example.com/", StringComparison.Ordinal))
                longRow = row;
            else if (url.StartsWith("https://unicode.example.com/", StringComparison.Ordinal))
                unicodeRow = row;
            else if (url == "https://site0.example.com/page/0")
                firstRow = row;
        }

        Assert.NotNull(longRow);
        Assert.Equal("Long title " .Length * 400, longRow!.GetString("title")!.Length);
        Assert.Equal("Long title Long title ", longRow.GetString("title")![..22]);
        Assert.Equal(7, longRow.GetInt64("visit_count"));
        Assert.NotNull(unicodeRow);
        Assert.Equal("Café ☃ title", unicodeRow!.GetString("title"));
        Assert.NotNull(firstRow);
        Assert.Equal("Title 0", firstRow!.GetString("title"));
        Assert.Equal(1, firstRow.GetInt64("visit_count"));

        Assert.Empty(db.ReadTable("missing_table"));
        Assert.Empty(db.ReadTable("urls", 0));
        var limited = db.ReadTable("urls", 2);
        Assert.Equal(2, limited.Count);
    }

    [Fact]
    public void AppliesCommittedWriteAheadLogFrames()
    {
        var db = SqliteDatabase.Open(ImportFixtures.Path("wal.db"));
        Assert.False(db.IsEmpty);
        var urls = db.ReadTable("urls").Select(r => r.GetString("url")).ToList();
        Assert.Contains("https://base.example.com/", urls);
        Assert.Contains("https://walonly.example.com/", urls);
        Assert.Equal(2, urls.Count);
    }

    [Fact]
    public void OpensMissingOrBrokenFilesSafely()
    {
        Assert.True(SqliteDatabase.Open(ImportFixtures.Path("does-not-exist.db")).IsEmpty);
        Assert.True(SqliteDatabase.Open(null).IsEmpty);
        var temp = new TempDirectory();
        try
        {
            var broken = temp.File("broken.db");
            File.WriteAllText(broken, "not a sqlite file at all, just some text that is long enough to pass the size check........................................................");
            Assert.True(SqliteDatabase.Open(broken).IsEmpty);
        }
        finally
        {
            temp.Dispose();
        }
    }

    [Fact]
    public void ParsesColumnNamesFromCreateTable()
    {
        var names = SqliteDatabase.ParseColumnNames(
            "CREATE TABLE \"logins\" (origin_url VARCHAR NOT NULL, username_value TEXT, [password_value] BLOB, `extra` INTEGER, PRIMARY KEY(origin_url))");
        Assert.Equal(new[] { "origin_url", "username_value", "password_value", "extra" }, names);
        Assert.Empty(SqliteDatabase.ParseColumnNames(""));
        Assert.Empty(SqliteDatabase.ParseColumnNames("CREATE TABLE x (CONSTRAINT c UNIQUE(a), UNIQUE(b), CHECK(a > 0))"));
    }
}

public class BrowserImportReaderTests
{
    [Fact]
    public void ReadsChromiumHistory()
    {
        var items = BrowserImportReader.ReadChromiumHistory(ImportFixtures.Path("sample.db"));
        Assert.Equal(300, items.Count);
        Assert.DoesNotContain(items, i => i.Url.StartsWith("chrome://", StringComparison.Ordinal));
        Assert.DoesNotContain(items, i => i.Url.StartsWith("javascript:", StringComparison.Ordinal));

        var longItem = Assert.Single(items, i => i.Url.StartsWith("https://long.example.com/", StringComparison.Ordinal));
        Assert.Equal(4399, longItem.Title.Length); // trailing space is trimmed
        Assert.Equal(7, longItem.VisitCount);
        Assert.Equal(2022, longItem.VisitedAt.Year);

        var unicode = Assert.Single(items, i => i.Url.StartsWith("https://unicode.example.com/", StringComparison.Ordinal));
        Assert.Equal("Café ☃ title", unicode.Title);
        Assert.Equal(3, unicode.VisitCount);

        var limited = BrowserImportReader.ReadChromiumHistory(ImportFixtures.Path("sample.db"), 5);
        Assert.Equal(5, limited.Count);
        Assert.Empty(BrowserImportReader.ReadChromiumHistory("missing.db"));
    }

    [Fact]
    public void ReadsFirefoxHistoryAndBookmarks()
    {
        var history = BrowserImportReader.ReadFirefoxHistory(ImportFixtures.Path("places.db"));
        Assert.Equal(2, history.Count);
        Assert.Contains(history, h => h.Url == "https://firefox.example.com/" && h.Title == "Firefox Home" && h.VisitCount == 4);
        Assert.Contains(history, h => h.Url == "https://news.example.org/story" && h.Title == "Story");
        Assert.DoesNotContain(history, h => h.Url.StartsWith("about:", StringComparison.Ordinal));
        Assert.All(history, h => Assert.Equal(2023, h.VisitedAt.Year));

        var bookmarks = BrowserImportReader.ReadFirefoxBookmarks(ImportFixtures.Path("places.db"));
        Assert.Equal(2, bookmarks.Count);
        Assert.Contains(bookmarks, b => b.Url == "https://news.example.org/story" && b.Title == "My Story");
        Assert.Contains(bookmarks, b => b.Url == "https://firefox.example.com/" && b.Title == "Firefox Home");
        Assert.DoesNotContain(bookmarks, b => b.Url.StartsWith("about:", StringComparison.Ordinal));
        Assert.Empty(BrowserImportReader.ReadFirefoxBookmarks(ImportFixtures.Path("missing.db")));
    }

    [Fact]
    public void ReadsChromiumBookmarksJson()
    {
        var temp = new TempDirectory();
        try
        {
            var file = temp.File("Bookmarks");
            File.WriteAllText(file, """
                {
                  "checksum": "x",
                  "roots": {
                    "bookmark_bar": {
                      "type": "folder",
                      "name": "Bookmarks bar",
                      "children": [
                        { "type": "url", "name": "Example", "url": "https://example.com/page", "date_added": "13311648000000000" },
                        { "type": "folder", "name": "Nested", "children": [
                          { "type": "url", "name": "", "url": "https://nested.example.com/" }
                        ] }
                      ]
                    },
                    "other": {
                      "type": "folder",
                      "name": "Other",
                      "children": [
                        { "type": "url", "name": "Bad", "url": "javascript:alert(1)" },
                        { "type": "url", "name": "Other site", "url": "http://other.example.com/" }
                      ]
                    }
                  }
                }
                """);
            var items = BrowserImportReader.ReadChromiumBookmarks(file);
            Assert.Equal(3, items.Count);
            Assert.Contains(items, b => b.Title == "Example" && b.Url == "https://example.com/page" && b.DateAdded.Year == 2022);
            Assert.Contains(items, b => b.Title == "" && b.Url == "https://nested.example.com/");
            Assert.Contains(items, b => b.Title == "Other site" && b.Url == "http://other.example.com/");
            Assert.DoesNotContain(items, b => b.Url.StartsWith("javascript:", StringComparison.Ordinal));
            Assert.Equal(2, BrowserImportReader.ReadChromiumBookmarks(file, 2).Count);
            Assert.Empty(BrowserImportReader.ReadChromiumBookmarks(temp.File("missing")));
        }
        finally
        {
            temp.Dispose();
        }
    }

    [Fact]
    public void ReadsProfileDataThroughTheSelection()
    {
        var temp = new TempDirectory();
        try
        {
            var folder = System.IO.Path.Combine(temp.Path, "profile");
            Directory.CreateDirectory(folder);
            File.Copy(ImportFixtures.Path("places.db"), System.IO.Path.Combine(folder, "places.sqlite"));

            var browser = new DetectedBrowser
            {
                Id = "firefox",
                Name = "Mozilla Firefox",
                Family = BrowserFamily.Firefox,
                Profiles = new[]
                {
                    new ImportProfile
                    {
                        Id = "default", Name = "default", Folder = folder,
                        HasBookmarks = true, HasHistory = true
                    }
                }
            };
            var profile = browser.Profiles[0];
            var data = BrowserImportReader.Read(browser, profile, new BrowserImportSelection(Bookmarks: true, History: false));
            Assert.Equal(2, data.Bookmarks.Count);
            Assert.Empty(data.History);

            var onlyHistory = BrowserImportReader.Read(browser, profile, new BrowserImportSelection(false, true));
            Assert.Empty(onlyHistory.Bookmarks);
            Assert.Equal(2, onlyHistory.History.Count);
        }
        finally
        {
            temp.Dispose();
        }
    }

    [Fact]
    public void DetectsChromiumAndFirefoxProfiles()
    {
        var temp = new TempDirectory();
        try
        {
            var local = System.IO.Path.Combine(temp.Path, "Local");
            var roaming = System.IO.Path.Combine(temp.Path, "Roaming");

            var chrome = System.IO.Path.Combine(local, "Google", "Chrome", "User Data");
            var chromeDefault = System.IO.Path.Combine(chrome, "Default");
            var chromeSecond = System.IO.Path.Combine(chrome, "Profile 1");
            var chromeGuest = System.IO.Path.Combine(chrome, "Guest Profile");
            Directory.CreateDirectory(chromeDefault);
            Directory.CreateDirectory(chromeSecond);
            Directory.CreateDirectory(chromeGuest);
            var edgeDefault = System.IO.Path.Combine(local, "Microsoft", "Edge", "User Data", "Default");
            Directory.CreateDirectory(edgeDefault);
            File.WriteAllText(System.IO.Path.Combine(edgeDefault, "Preferences"), "{}");
            File.WriteAllText(System.IO.Path.Combine(edgeDefault, "Login Data"), "");

            File.WriteAllText(System.IO.Path.Combine(chromeDefault, "Preferences"), "{}");
            File.WriteAllText(System.IO.Path.Combine(chromeDefault, "Bookmarks"), "{}");
            File.WriteAllText(System.IO.Path.Combine(chromeSecond, "History"), "");
            File.WriteAllText(System.IO.Path.Combine(chromeSecond, "Login Data"), "");
            File.WriteAllText(System.IO.Path.Combine(chrome, "Local State"), """
                {"profile":{"info_cache":{"Default":{"name":"Work"},"Profile 1":{"name":"Home"}}}}
                """);

            var firefoxRoot = System.IO.Path.Combine(roaming, "Mozilla", "Firefox");
            var firefoxDefault = System.IO.Path.Combine(firefoxRoot, "Profiles", "abcd.default-release");
            var firefoxOther = System.IO.Path.Combine(firefoxRoot, "Profiles", "wxyz.dev-edition");
            Directory.CreateDirectory(firefoxDefault);
            Directory.CreateDirectory(firefoxOther);
            File.WriteAllText(System.IO.Path.Combine(firefoxDefault, "places.sqlite"), "");
            File.WriteAllText(System.IO.Path.Combine(firefoxOther, "places.sqlite"), "");
            File.WriteAllText(System.IO.Path.Combine(firefoxRoot, "profiles.ini"), """
                [Install4F96D1932A9F858E]
                Default=Profiles/abcd.default-release
                Locked=1

                [Profile0]
                Name=default-release
                IsRelative=1
                Path=Profiles/abcd.default-release
                Default=1

                [Profile1]
                Name=dev-edition
                IsRelative=1
                Path=Profiles/wxyz.dev-edition

                [Profile2]
                Name=Missing
                IsRelative=1
                Path=Profiles/does-not-exist
                """);

            var browsers = new BrowserImportDetector(local, roaming).Detect();
            Assert.Equal(new[] { "chrome", "edge", "firefox" }, browsers.Select(b => b.Id).ToArray());

            var chromeBrowser = browsers.Single(b => b.Id == "chrome");
            Assert.Equal("Google Chrome", chromeBrowser.Name);
            Assert.Equal(BrowserFamily.Chromium, chromeBrowser.Family);
            Assert.Equal(2, chromeBrowser.Profiles.Count);
            Assert.Equal("Work", chromeBrowser.Profiles[0].Name);
            Assert.True(chromeBrowser.Profiles[0].IsDefault);
            Assert.True(chromeBrowser.Profiles[0].HasBookmarks);
            Assert.False(chromeBrowser.Profiles[0].HasHistory);
            Assert.Equal("Home", chromeBrowser.Profiles[1].Name);
            Assert.True(chromeBrowser.Profiles[1].HasHistory);
            Assert.Equal(chromeDefault, chromeBrowser.Profiles[0].Folder);
            Assert.DoesNotContain(chromeBrowser.Profiles, p => p.Folder.Contains("Guest Profile", StringComparison.Ordinal));

            var edge = browsers.Single(b => b.Id == "edge");
            Assert.Equal("Microsoft Edge", edge.Name);
            Assert.Single(edge.Profiles);

            var firefox = browsers.Single(b => b.Id == "firefox");
            Assert.Equal(BrowserFamily.Firefox, firefox.Family);
            Assert.Equal(2, firefox.Profiles.Count);
            Assert.Equal("default-release", firefox.Profiles[0].Name);
            Assert.True(firefox.Profiles[0].IsDefault);
            Assert.True(firefox.Profiles[0].HasBookmarks);
            Assert.Equal("dev-edition", firefox.Profiles[1].Name);
            Assert.False(firefox.Profiles[1].IsDefault);

            // Empty AppData folders find no browsers.
            Assert.Empty(new BrowserImportDetector(System.IO.Path.Combine(temp.Path, "Empty"), System.IO.Path.Combine(temp.Path, "Empty2")).Detect());
        }
        finally
        {
            temp.Dispose();
        }
    }
}

public class ImportStoreTests : IDisposable
{
    private readonly TempDirectory _temp = new();
    public void Dispose() => _temp.Dispose();

    [Fact]
    public async Task ImportsBookmarksAndSkipsDuplicates()
    {
        var store = new BookmarkStore(_temp.File("bookmarks.json"));
        await store.AddAsync("Existing", "https://existing.example.com/");

        var added = await store.ImportAsync(new[]
        {
            new BookmarkEntry { Title = "Existing again", Url = "https://existing.example.com", DateAdded = DateTimeOffset.UtcNow },
            new BookmarkEntry { Title = "Example", Url = "https://example.com/", DateAdded = new DateTimeOffset(2022, 5, 1, 0, 0, 0, TimeSpan.Zero) },
            new BookmarkEntry { Title = "Example duplicate", Url = "https://example.com", DateAdded = DateTimeOffset.UtcNow },
            new BookmarkEntry { Title = "Bad", Url = "javascript:alert(1)", DateAdded = DateTimeOffset.UtcNow },
            new BookmarkEntry { Title = "", Url = "https://untitled.example.com/", DateAdded = DateTimeOffset.UtcNow }
        });
        Assert.Equal(2, added);
        Assert.Equal(3, store.Count);
        var example = store.FindByUrl("https://example.com/");
        Assert.NotNull(example);
        Assert.Equal("Example", example!.Title);
        Assert.Equal(2022, example.DateAdded.Year);
        Assert.Equal("", store.FindByUrl("https://untitled.example.com/")!.Title);

        var reloaded = new BookmarkStore(_temp.File("bookmarks.json"));
        Assert.Equal(3, reloaded.Count);
    }

    [Fact]
    public async Task ImportsHistoryAndMergesVisits()
    {
        var store = new HistoryStore(_temp.File("history.json"));
        await store.AddVisitAsync("https://existing.example.com/page", "Existing page");

        var old = DateTimeOffset.UtcNow.AddDays(-30);
        var added = await store.ImportAsync(new[]
        {
            new HistoryEntry { Title = "Existing page title", Url = "https://existing.example.com/page", VisitCount = 9, VisitedAt = old },
            new HistoryEntry { Title = "Imported", Url = "https://imported.example.com/story#part", VisitCount = 3, VisitedAt = old.AddDays(1) },
            new HistoryEntry { Title = "Duplicate", Url = "https://imported.example.com/story", VisitCount = 1, VisitedAt = old.AddDays(2) },
            new HistoryEntry { Title = "Not web", Url = "javascript:alert(1)", VisitCount = 1, VisitedAt = old }
        });
        Assert.Equal(1, added);
        Assert.Equal(2, store.Count);

        var existing = store.Entries.Single(h => h.Url.StartsWith("https://existing.example.com/", StringComparison.Ordinal));
        Assert.Equal(9, existing.VisitCount);
        Assert.Equal("Existing page", existing.Title); // an existing real title is kept

        var imported = store.Entries.Single(h => h.Url.StartsWith("https://imported.example.com/", StringComparison.Ordinal));
        Assert.Equal(3, imported.VisitCount); // the duplicate keeps the larger count
        Assert.DoesNotContain("#", imported.Url);

        // The newest visited page is first.
        Assert.StartsWith("https://existing.example.com/", store.Entries[0].Url);

        var reloaded = new HistoryStore(_temp.File("history.json"));
        Assert.Equal(2, reloaded.Count);
    }

    [Fact]
    public async Task ImportHistoryDropsEntriesBeyondTheStoreLimit()
    {
        var store = new HistoryStore(_temp.File("history.json"), maxEntries: 10);
        var now = DateTimeOffset.UtcNow;
        var entries = Enumerable.Range(0, 20)
            .Select(i => new HistoryEntry
            {
                Title = "Page " + i,
                Url = $"https://page{i}.example.com/",
                VisitedAt = now.AddMinutes(-i),
                VisitCount = 1
            })
            .ToList();
        var added = await store.ImportAsync(entries);
        Assert.Equal(10, added);
        Assert.Equal(10, store.Count);
        Assert.Contains(store.Entries, h => h.Url == "https://page0.example.com/");
        Assert.DoesNotContain(store.Entries, h => h.Url == "https://page19.example.com/");
    }

}

public class PageFrameSettingsTests : IDisposable
{
    private readonly TempDirectory _temp = new();
    public void Dispose() => _temp.Dispose();

    [Fact]
    public async Task PageFrameSettingDefaultsOnAndRoundTrips()
    {
        var file = _temp.File("settings.json");
        var store = new SettingsStore(file);
        Assert.True(store.Current.ShowPageFrame);

        var updated = SettingsStore.Clone(store.Current);
        updated.ShowPageFrame = false;
        await store.SaveAsync(updated);

        var reloaded = new SettingsStore(file).Current;
        Assert.False(reloaded.ShowPageFrame);
        Assert.False(SettingsStore.Clone(reloaded).ShowPageFrame);
    }
}

public class QuickLinkSettingsTests : IDisposable
{
    private readonly TempDirectory _temp = new();
    public void Dispose() => _temp.Dispose();

    [Fact]
    public async Task SavesQuickLinksAndLayoutWithSanitizing()
    {
        var file = _temp.File("settings.json");
        var store = new SettingsStore(file);
        Assert.Equal(BrowserSettings.QuickLinksTwoRows, store.Current.NewTabQuickLinksLayout);
        Assert.Empty(store.Current.NewTabQuickLinks);

        var settings = SettingsStore.Clone(store.Current);
        settings.NewTabQuickLinksLayout = "1x4";
        settings.NewTabQuickLinks = new List<QuickLink>
        {
            new() { Title = "  GitHub  ", Url = "  github.com  " },
            new() { Title = "", Url = "https://example.com/" },
            new() { Title = "Duplicate", Url = "https://github.com" },
            new() { Title = "Bad", Url = "javascript:alert(1)" },
            new() { Title = new string('x', 120), Url = "https://long-title.example.com/" }
        };
        for (var i = 0; i < 10; i++)
            settings.NewTabQuickLinks.Add(new QuickLink { Title = "Extra " + i, Url = $"https://extra{i}.example.com/" });
        await store.SaveAsync(settings);

        var reloaded = new SettingsStore(file).Current;
        Assert.Equal(BrowserSettings.QuickLinksOneRow, reloaded.NewTabQuickLinksLayout);
        Assert.Equal(BrowserSettings.MaxQuickLinks, reloaded.NewTabQuickLinks.Count);
        Assert.Equal("GitHub", reloaded.NewTabQuickLinks[0].Title);
        Assert.Equal("https://github.com/", reloaded.NewTabQuickLinks[0].Url);
        Assert.Equal("example.com", reloaded.NewTabQuickLinks[1].Title);
        Assert.DoesNotContain(reloaded.NewTabQuickLinks, l => l.Title == "Duplicate");
        Assert.DoesNotContain(reloaded.NewTabQuickLinks, l => l.Url.StartsWith("javascript:", StringComparison.Ordinal));
        Assert.Equal(80, reloaded.NewTabQuickLinks[2].Title.Length);

        // An unknown layout falls back to 2 rows of 8.
        var badLayout = SettingsStore.Clone(reloaded);
        badLayout.NewTabQuickLinksLayout = "3x12";
        await store.SaveAsync(badLayout);
        Assert.Equal(BrowserSettings.QuickLinksTwoRows, new SettingsStore(file).Current.NewTabQuickLinksLayout);
    }
}
