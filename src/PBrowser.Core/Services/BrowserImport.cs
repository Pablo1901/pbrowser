using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using PBrowser.Core.Models;

namespace PBrowser.Core.Services;

public enum BrowserFamily
{
    Chromium,
    Firefox
}

/// <summary>One browser profile found on this PC.</summary>
public sealed class ImportProfile
{
    public string Id { get; init; } = "";
    public string Name { get; init; } = "";
    public string Folder { get; init; } = "";
    public bool HasBookmarks { get; init; }
    public bool HasHistory { get; init; }
    public bool HasPasswords { get; init; }
    public bool IsDefault { get; init; }
}

/// <summary>A browser installed or used on this PC, with its local profiles.</summary>
public sealed class DetectedBrowser
{
    public string Id { get; init; } = "";
    public string Name { get; init; } = "";
    public BrowserFamily Family { get; init; }
    public string LocalStatePath { get; init; } = "";
    public IReadOnlyList<ImportProfile> Profiles { get; init; } = Array.Empty<ImportProfile>();
    public bool SupportsPasswords => Family == BrowserFamily.Chromium;
}

public sealed record BrowserImportSelection(bool Bookmarks, bool History, bool Passwords);

/// <summary>Data read from one browser profile, ready to add to PBrowser.</summary>
public sealed class BrowserImportData
{
    public IReadOnlyList<BookmarkEntry> Bookmarks { get; init; } = Array.Empty<BookmarkEntry>();
    public IReadOnlyList<HistoryEntry> History { get; init; } = Array.Empty<HistoryEntry>();
    public IReadOnlyList<PasswordEntry> Passwords { get; init; } = Array.Empty<PasswordEntry>();

    /// <summary>True when saved passwords exist but cannot be decrypted on this PC.</summary>
    public bool PasswordsLocked { get; init; }
}

/// <summary>
/// Finds browsers with local profile data on this PC: Chrome, Edge, Brave,
/// Opera, Opera GX, Vivaldi, Chromium, and Firefox. The current user's
/// AppData folders are scanned; no browser process is started.
/// </summary>
public sealed class BrowserImportDetector
{
    private readonly string _localAppData;
    private readonly string _roamingAppData;

    public BrowserImportDetector(string? localAppData = null, string? roamingAppData = null)
    {
        _localAppData = localAppData ?? Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        _roamingAppData = roamingAppData ?? Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
    }

    public IReadOnlyList<DetectedBrowser> Detect()
    {
        var browsers = new List<DetectedBrowser>();
        if (string.IsNullOrWhiteSpace(_localAppData) && string.IsNullOrWhiteSpace(_roamingAppData))
            return browsers;

        AddChromium(browsers, "chrome", "Google Chrome", Combine(_localAppData, "Google", "Chrome", "User Data"), singleProfile: false);
        AddChromium(browsers, "edge", "Microsoft Edge", Combine(_localAppData, "Microsoft", "Edge", "User Data"), singleProfile: false);
        AddChromium(browsers, "brave", "Brave", Combine(_localAppData, "BraveSoftware", "Brave-Browser", "User Data"), singleProfile: false);
        AddChromium(browsers, "vivaldi", "Vivaldi", Combine(_localAppData, "Vivaldi", "User Data"), singleProfile: false);
        AddChromium(browsers, "chromium", "Chromium", Combine(_localAppData, "Chromium", "User Data"), singleProfile: false);
        AddChromium(browsers, "opera", "Opera", Combine(_roamingAppData, "Opera Software", "Opera Stable"), singleProfile: true);
        AddChromium(browsers, "opera-gx", "Opera GX", Combine(_roamingAppData, "Opera Software", "Opera GX Stable"), singleProfile: true);
        AddFirefox(browsers);
        return browsers;
    }

    private static string Combine(string root, params string[] parts)
    {
        if (string.IsNullOrWhiteSpace(root))
            return "";
        var path = root;
        foreach (var part in parts)
            path = Path.Combine(path, part);
        return path;
    }

    private static void AddChromium(List<DetectedBrowser> browsers, string id, string name, string userData, bool singleProfile)
    {
        if (string.IsNullOrWhiteSpace(userData) || !Directory.Exists(userData))
            return;

        var localState = Path.Combine(userData, "Local State");
        var profiles = new List<ImportProfile>();
        if (singleProfile)
        {
            if (!LooksLikeChromiumProfile(userData))
                return;
            profiles.Add(CreateChromiumProfile(userData, "Default", "Default", isDefault: true));
        }
        else
        {
            var names = ReadProfileNames(userData);
            var folders = new List<string>();
            try
            {
                foreach (var dir in Directory.EnumerateDirectories(userData))
                {
                    var leaf = Path.GetFileName(dir);
                    if (leaf.Equals("System Profile", StringComparison.OrdinalIgnoreCase) ||
                        leaf.Equals("Guest Profile", StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }
                    if (LooksLikeChromiumProfile(dir))
                        folders.Add(leaf);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Keep the profiles found so far.
            }

            folders.Sort((a, b) =>
            {
                if (a.Equals("Default", StringComparison.OrdinalIgnoreCase) != b.Equals("Default", StringComparison.OrdinalIgnoreCase))
                    return a.Equals("Default", StringComparison.OrdinalIgnoreCase) ? -1 : 1;
                return string.Compare(a, b, StringComparison.OrdinalIgnoreCase);
            });

            var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var leaf in folders)
            {
                var folder = Path.Combine(userData, leaf);
                var display = names.TryGetValue(leaf, out var savedName) && savedName.Length > 0 ? savedName : leaf;
                if (!used.Add(display))
                {
                    display = display + " (" + leaf + ")";
                    used.Add(display);
                }
                profiles.Add(CreateChromiumProfile(folder, leaf, display, leaf.Equals("Default", StringComparison.OrdinalIgnoreCase)));
            }
        }

        if (profiles.Count == 0)
            return;
        browsers.Add(new DetectedBrowser
        {
            Id = id,
            Name = name,
            Family = BrowserFamily.Chromium,
            LocalStatePath = localState,
            Profiles = profiles
        });
    }

    private static ImportProfile CreateChromiumProfile(string folder, string id, string name, bool isDefault) => new()
    {
        Id = id,
        Name = name,
        Folder = folder,
        HasBookmarks = File.Exists(Path.Combine(folder, "Bookmarks")),
        HasHistory = File.Exists(Path.Combine(folder, "History")),
        HasPasswords = File.Exists(Path.Combine(folder, "Login Data")),
        IsDefault = isDefault
    };

    private static bool LooksLikeChromiumProfile(string folder) =>
        File.Exists(Path.Combine(folder, "Preferences")) ||
        File.Exists(Path.Combine(folder, "Bookmarks")) ||
        File.Exists(Path.Combine(folder, "History")) ||
        File.Exists(Path.Combine(folder, "Login Data"));

    private static Dictionary<string, string> ReadProfileNames(string userData)
    {
        var names = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            var path = Path.Combine(userData, "Local State");
            if (!File.Exists(path))
                return names;
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var document = JsonDocument.Parse(stream, new JsonDocumentOptions
            {
                AllowTrailingCommas = true,
                CommentHandling = JsonCommentHandling.Skip
            });
            if (!document.RootElement.TryGetProperty("profile", out var profile) || profile.ValueKind != JsonValueKind.Object)
                return names;
            if (!profile.TryGetProperty("info_cache", out var cache) || cache.ValueKind != JsonValueKind.Object)
                return names;
            foreach (var entry in cache.EnumerateObject())
            {
                if (entry.Value.ValueKind != JsonValueKind.Object)
                    continue;
                var name = "";
                if (entry.Value.TryGetProperty("name", out var nameElement) && nameElement.ValueKind == JsonValueKind.String)
                    name = (nameElement.GetString() ?? "").Trim();
                if (name.Length == 0 &&
                    entry.Value.TryGetProperty("shortcut_name", out var shortcut) && shortcut.ValueKind == JsonValueKind.String)
                {
                    name = (shortcut.GetString() ?? "").Trim();
                }
                if (name.Length > 0)
                    names[entry.Name] = name;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            // Profile folder names are used when the Local State file cannot be read.
        }
        return names;
    }

    private void AddFirefox(List<DetectedBrowser> browsers)
    {
        if (string.IsNullOrWhiteSpace(_roamingAppData))
            return;
        var root = Path.Combine(_roamingAppData, "Mozilla", "Firefox");
        if (!Directory.Exists(root))
            return;

        var profiles = new List<ImportProfile>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var ini = Path.Combine(root, "profiles.ini");
        if (File.Exists(ini))
        {
            try
            {
                foreach (var entry in ParseProfilesIni(ini))
                {
                    string folder;
                    try
                    {
                        folder = Path.GetFullPath(entry.IsRelative ? Path.Combine(root, entry.Path) : entry.Path);
                    }
                    catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
                    {
                        continue;
                    }
                    if (!Directory.Exists(folder) || !LooksLikeFirefoxProfile(folder) || !seen.Add(folder))
                        continue;
                    var leaf = Path.GetFileName(folder.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
                    var display = !string.IsNullOrWhiteSpace(entry.Name) ? entry.Name.Trim() : leaf;
                    if (profiles.Any(p => string.Equals(p.Name, display, StringComparison.OrdinalIgnoreCase)))
                        display = display + " (" + leaf + ")";
                    profiles.Add(CreateFirefoxProfile(folder, leaf, display, entry.IsDefault));
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Fall back to the Profiles folder below.
            }
        }

        if (profiles.Count == 0)
        {
            var profilesRoot = Path.Combine(root, "Profiles");
            try
            {
                if (Directory.Exists(profilesRoot))
                {
                    foreach (var folder in Directory.EnumerateDirectories(profilesRoot))
                    {
                        if (!LooksLikeFirefoxProfile(folder))
                            continue;
                        var leaf = Path.GetFileName(folder);
                        profiles.Add(CreateFirefoxProfile(folder, leaf, leaf, leaf.Contains("default", StringComparison.OrdinalIgnoreCase)));
                    }
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Keep the profiles found so far.
            }
        }

        if (profiles.Count == 0)
            return;
        browsers.Add(new DetectedBrowser
        {
            Id = "firefox",
            Name = "Mozilla Firefox",
            Family = BrowserFamily.Firefox,
            Profiles = profiles.OrderByDescending(p => p.IsDefault).ThenBy(p => p.Name, StringComparer.OrdinalIgnoreCase).ToList()
        });
    }

    private static ImportProfile CreateFirefoxProfile(string folder, string id, string name, bool isDefault)
    {
        var places = File.Exists(Path.Combine(folder, "places.sqlite"));
        return new ImportProfile
        {
            Id = id,
            Name = name,
            Folder = folder,
            HasBookmarks = places,
            HasHistory = places,
            HasPasswords = false,
            IsDefault = isDefault
        };
    }

    private static bool LooksLikeFirefoxProfile(string folder) =>
        File.Exists(Path.Combine(folder, "places.sqlite")) ||
        File.Exists(Path.Combine(folder, "logins.json")) ||
        File.Exists(Path.Combine(folder, "key4.db"));

    private static List<(string Name, string Path, bool IsRelative, bool IsDefault)> ParseProfilesIni(string path)
    {
        var result = new List<(string, string, bool, bool)>();
        string? name = null;
        string? relativePath = null;
        bool? relative = null;
        var isDefault = false;
        var inProfile = false;

        void Flush()
        {
            if (inProfile && !string.IsNullOrWhiteSpace(relativePath))
                result.Add((name ?? "", relativePath!, relative ?? true, isDefault));
            name = null;
            relativePath = null;
            relative = null;
            isDefault = false;
            inProfile = false;
        }

        foreach (var raw in File.ReadLines(path))
        {
            var line = raw.Trim();
            if (line.Length == 0 || line.StartsWith(';') || line.StartsWith('#'))
                continue;
            if (line.StartsWith('['))
            {
                Flush();
                inProfile = line.StartsWith("[Profile", StringComparison.OrdinalIgnoreCase);
                continue;
            }
            if (!inProfile)
                continue;
            var equals = line.IndexOf('=');
            if (equals <= 0)
                continue;
            var key = line[..equals].Trim();
            var value = line[(equals + 1)..].Trim();
            if (key.Equals("Name", StringComparison.OrdinalIgnoreCase))
                name = value;
            else if (key.Equals("Path", StringComparison.OrdinalIgnoreCase))
                relativePath = value;
            else if (key.Equals("IsRelative", StringComparison.OrdinalIgnoreCase))
                relative = value == "1";
            else if (key.Equals("Default", StringComparison.OrdinalIgnoreCase))
                isDefault = value == "1";
        }
        Flush();
        return result;
    }
}

/// <summary>Reads bookmarks, history, and saved logins from a detected browser profile.</summary>
public static class BrowserImportReader
{
    public const int MaxBookmarks = 5000;
    public const int MaxHistory = 3000;
    public const int MaxPasswords = 5000;

    private const long UnixEpochOffsetSeconds = 11644473600L;
    private const long MinUnixSeconds = 315532800L;   // 1980-01-01
    private const long MaxUnixSeconds = 4102444800L;  // 2100-01-01

    public static BrowserImportData Read(DetectedBrowser browser, ImportProfile profile, BrowserImportSelection selection)
    {
        var bookmarks = new List<BookmarkEntry>();
        var history = new List<HistoryEntry>();
        var passwords = new List<PasswordEntry>();
        var passwordsLocked = false;

        try
        {
            if (browser.Family == BrowserFamily.Chromium)
            {
                if (selection.Bookmarks)
                    bookmarks.AddRange(ReadChromiumBookmarks(Path.Combine(profile.Folder, "Bookmarks")));
                if (selection.History)
                    history.AddRange(ReadChromiumHistory(Path.Combine(profile.Folder, "History")));
                if (selection.Passwords)
                {
                    var key = ChromiumPasswordCrypto.GetKeyFromLocalState(browser.LocalStatePath);
                    if (key is null)
                        passwordsLocked = File.Exists(Path.Combine(profile.Folder, "Login Data"));
                    else
                        passwords.AddRange(ReadChromiumPasswords(Path.Combine(profile.Folder, "Login Data"), key, browser.Name));
                }
            }
            else
            {
                var places = Path.Combine(profile.Folder, "places.sqlite");
                if (selection.Bookmarks)
                    bookmarks.AddRange(ReadFirefoxBookmarks(places));
                if (selection.History)
                    history.AddRange(ReadFirefoxHistory(places));
                if (selection.Passwords)
                    passwordsLocked = true;
            }
        }
        catch
        {
            // A profile that changes while it is read returns what was read so far.
        }

        return new BrowserImportData
        {
            Bookmarks = bookmarks,
            History = history,
            Passwords = passwords,
            PasswordsLocked = passwordsLocked
        };
    }

    // ------------------------------------------------------------------
    // Chromium bookmarks (JSON)
    // ------------------------------------------------------------------

    public static IReadOnlyList<BookmarkEntry> ReadChromiumBookmarks(string? file, int max = MaxBookmarks)
    {
        var result = new List<BookmarkEntry>();
        if (max <= 0 || string.IsNullOrWhiteSpace(file) || !File.Exists(file))
            return result;
        try
        {
            using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var document = JsonDocument.Parse(stream, new JsonDocumentOptions
            {
                AllowTrailingCommas = true,
                CommentHandling = JsonCommentHandling.Skip
            });
            if (document.RootElement.ValueKind != JsonValueKind.Object ||
                !document.RootElement.TryGetProperty("roots", out var roots) ||
                roots.ValueKind != JsonValueKind.Object)
            {
                return result;
            }
            foreach (var root in roots.EnumerateObject())
                ReadChromiumBookmarkNode(root.Value, result, max, 0);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            // A damaged bookmarks file returns the bookmarks read so far.
        }
        return result;
    }

    private static void ReadChromiumBookmarkNode(JsonElement node, List<BookmarkEntry> result, int max, int depth)
    {
        if (result.Count >= max || depth > 32 || node.ValueKind != JsonValueKind.Object)
            return;
        if (ReadString(node, "type").Equals("url", StringComparison.OrdinalIgnoreCase))
        {
            var url = ReadString(node, "url");
            if (!UrlHelper.TryNormalizeSiteUrl(url, out var normalized))
                return;
            var added = 0L;
            if (node.TryGetProperty("date_added", out var date))
            {
                if (date.ValueKind == JsonValueKind.String)
                    long.TryParse(date.GetString(), out added);
                else if (date.ValueKind == JsonValueKind.Number)
                    date.TryGetInt64(out added);
            }
            result.Add(new BookmarkEntry
            {
                Title = ReadString(node, "name"),
                Url = normalized,
                DateAdded = WebbrowserTime(added)
            });
            return;
        }
        if (node.TryGetProperty("children", out var children) && children.ValueKind == JsonValueKind.Array)
        {
            foreach (var child in children.EnumerateArray())
            {
                if (result.Count >= max)
                    break;
                ReadChromiumBookmarkNode(child, result, max, depth + 1);
            }
        }
    }

    // ------------------------------------------------------------------
    // Chromium history (SQLite)
    // ------------------------------------------------------------------

    public static IReadOnlyList<HistoryEntry> ReadChromiumHistory(string? file, int max = MaxHistory)
    {
        var result = new List<HistoryEntry>();
        if (max <= 0 || string.IsNullOrWhiteSpace(file) || !File.Exists(file))
            return result;
        var db = SqliteDatabase.Open(file);
        if (db.IsEmpty)
            return result;
        foreach (var row in db.ReadTable("urls", max * 4))
        {
            if (result.Count >= max)
                break;
            var url = row.GetString("url");
            if (!UrlHelper.TryNormalizeSiteUrl(url, out var normalized) || !UrlHelper.IsHttpUrl(normalized))
                continue;
            var visits = row.GetInt64("visit_count", 1);
            result.Add(new HistoryEntry
            {
                Title = (row.GetString("title") ?? "").Trim(),
                Url = normalized,
                VisitCount = (int)Math.Clamp(visits <= 0 ? 1 : visits, 1, 1_000_000),
                VisitedAt = WebbrowserTime(row.GetInt64("last_visit_time", 0))
            });
        }
        return result;
    }

    // ------------------------------------------------------------------
    // Firefox bookmarks and history (places.sqlite)
    // ------------------------------------------------------------------

    public static IReadOnlyList<BookmarkEntry> ReadFirefoxBookmarks(string? placesDb, int max = MaxBookmarks)
    {
        var result = new List<BookmarkEntry>();
        if (max <= 0 || string.IsNullOrWhiteSpace(placesDb) || !File.Exists(placesDb))
            return result;
        var db = SqliteDatabase.Open(placesDb);
        if (db.IsEmpty)
            return result;

        var places = new Dictionary<long, (string Url, string Title)>();
        foreach (var row in db.ReadTable("moz_places", 200000))
        {
            var url = row.GetString("url");
            if (string.IsNullOrWhiteSpace(url))
                continue;
            places[row.RowId] = (url!, (row.GetString("title") ?? "").Trim());
        }

        foreach (var row in db.ReadTable("moz_bookmarks", 200000))
        {
            if (result.Count >= max)
                break;
            if (row.GetInt64("type", 0) != 1)
                continue;
            var fk = row.GetInt64("fk", 0);
            if (fk == 0 || !places.TryGetValue(fk, out var place))
                continue;
            if (!UrlHelper.TryNormalizeSiteUrl(place.Url, out var normalized))
                continue;
            var title = (row.GetString("title") ?? "").Trim();
            if (title.Length == 0)
                title = place.Title;
            result.Add(new BookmarkEntry
            {
                Title = title,
                Url = normalized,
                DateAdded = UnixTime(row.GetInt64("dateAdded", 0))
            });
        }
        return result;
    }

    public static IReadOnlyList<HistoryEntry> ReadFirefoxHistory(string? placesDb, int max = MaxHistory)
    {
        var result = new List<HistoryEntry>();
        if (max <= 0 || string.IsNullOrWhiteSpace(placesDb) || !File.Exists(placesDb))
            return result;
        var db = SqliteDatabase.Open(placesDb);
        if (db.IsEmpty)
            return result;
        foreach (var row in db.ReadTable("moz_places", 200000))
        {
            if (result.Count >= max)
                break;
            var url = row.GetString("url");
            if (!UrlHelper.TryNormalizeSiteUrl(url, out var normalized) || !UrlHelper.IsHttpUrl(normalized))
                continue;
            var visits = row.GetInt64("visit_count", 0);
            if (visits <= 0)
                continue;
            result.Add(new HistoryEntry
            {
                Title = (row.GetString("title") ?? "").Trim(),
                Url = normalized,
                VisitCount = (int)Math.Clamp(visits, 1, 1_000_000),
                VisitedAt = UnixTime(row.GetInt64("last_visit_date", 0))
            });
        }
        return result;
    }

    // ------------------------------------------------------------------
    // Chromium saved passwords (Login Data)
    // ------------------------------------------------------------------

    public static IReadOnlyList<PasswordEntry> ReadChromiumPasswords(string? loginDb, byte[]? key, string browserName, int max = MaxPasswords)
    {
        var result = new List<PasswordEntry>();
        if (max <= 0 || key is null || key.Length is not (16 or 24 or 32) ||
            string.IsNullOrWhiteSpace(loginDb) || !File.Exists(loginDb))
        {
            return result;
        }
        var db = SqliteDatabase.Open(loginDb);
        if (db.IsEmpty)
            return result;
        foreach (var row in db.ReadTable("logins", max * 4))
        {
            if (result.Count >= max)
                break;
            var origin = row.GetString("origin_url");
            var encrypted = row.GetBlob("password_value");
            if (encrypted is null || encrypted.Length == 0)
                continue;
            if (!UrlHelper.TryNormalizeSiteUrl(origin, out var url))
                continue;
            var password = ChromiumPasswordCrypto.Decrypt(encrypted, key);
            if (string.IsNullOrEmpty(password))
                continue;
            result.Add(new PasswordEntry
            {
                Title = UrlHelper.GetDisplayHost(url),
                Url = url,
                Username = (row.GetString("username_value") ?? "").Trim(),
                Password = password!,
                Notes = "Imported from " + browserName
            });
        }
        return result;
    }

    // ------------------------------------------------------------------
    // Time helpers
    // ------------------------------------------------------------------

    // Chromium stores time in microseconds since 1601-01-01 UTC.
    private static DateTimeOffset WebbrowserTime(long microseconds)
    {
        if (microseconds <= 0)
            return DateTimeOffset.UtcNow;
        var seconds = microseconds / 1_000_000L - UnixEpochOffsetSeconds;
        if (seconds < MinUnixSeconds || seconds > MaxUnixSeconds)
            return DateTimeOffset.UtcNow;
        return DateTimeOffset.FromUnixTimeSeconds(seconds);
    }

    // Firefox stores time in microseconds since 1970-01-01 UTC.
    private static DateTimeOffset UnixTime(long microseconds)
    {
        if (microseconds <= 0)
            return DateTimeOffset.UtcNow;
        var seconds = microseconds / 1_000_000L;
        if (seconds < MinUnixSeconds || seconds > MaxUnixSeconds)
            return DateTimeOffset.UtcNow;
        return DateTimeOffset.FromUnixTimeSeconds(seconds);
    }

    private static string ReadString(JsonElement node, string property)
    {
        return node.TryGetProperty(property, out var element) && element.ValueKind == JsonValueKind.String
            ? (element.GetString() ?? "").Trim()
            : "";
    }
}

/// <summary>
/// Decrypts Chromium saved passwords. Modern Chromium browsers encrypt each
/// password with AES-256-GCM using a key that Windows DPAPI protects in the
/// browser's Local State file. Older passwords are protected with DPAPI alone.
/// Reading the key needs Windows; decryption with a known key works anywhere.
/// </summary>
public static class ChromiumPasswordCrypto
{
    [StructLayout(LayoutKind.Sequential)]
    private struct DataBlob
    {
        public int Size;
        public IntPtr Data;
    }

    [DllImport("crypt32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CryptUnprotectData(
        ref DataBlob dataIn,
        IntPtr description,
        IntPtr entropy,
        IntPtr reserved,
        IntPtr prompt,
        int flags,
        out DataBlob dataOut);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr LocalFree(IntPtr memory);

    /// <summary>Reads and decrypts the Chromium password key from Local State. Returns null on failure.</summary>
    public static byte[]? GetKeyFromLocalState(string? localStatePath)
    {
        if (!OperatingSystem.IsWindows() || string.IsNullOrWhiteSpace(localStatePath) || !File.Exists(localStatePath))
            return null;
        try
        {
            using var stream = new FileStream(localStatePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var document = JsonDocument.Parse(stream, new JsonDocumentOptions
            {
                AllowTrailingCommas = true,
                CommentHandling = JsonCommentHandling.Skip
            });
            if (!document.RootElement.TryGetProperty("os_crypt", out var osCrypt) || osCrypt.ValueKind != JsonValueKind.Object)
                return null;
            if (!osCrypt.TryGetProperty("encrypted_key", out var encryptedKey) || encryptedKey.ValueKind != JsonValueKind.String)
                return null;
            var raw = Convert.FromBase64String(encryptedKey.GetString() ?? "");
            if (raw.Length <= 5 || raw[0] != (byte)'D' || raw[1] != (byte)'P' || raw[2] != (byte)'A' || raw[3] != (byte)'P' || raw[4] != (byte)'I')
                return null;
            var stripped = new byte[raw.Length - 5];
            Buffer.BlockCopy(raw, 5, stripped, 0, stripped.Length);
            var key = UnprotectDpapi(stripped);
            return key is { Length: 16 or 24 or 32 } ? key : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or FormatException)
        {
            return null;
        }
    }

    /// <summary>Decrypts one Login Data password value with the given AES key.</summary>
    public static string? Decrypt(byte[]? encrypted, byte[]? key)
    {
        if (encrypted is null || encrypted.Length == 0)
            return null;

        if (encrypted.Length >= 3 && encrypted[0] == (byte)'v' && encrypted[1] == (byte)'1' &&
            (encrypted[2] == (byte)'0' || encrypted[2] == (byte)'1'))
        {
            if (key is null || key.Length is not (16 or 24 or 32) || encrypted.Length < 3 + 12 + 16)
                return null;
            try
            {
                var nonce = encrypted.AsSpan(3, 12);
                var tag = encrypted.AsSpan(encrypted.Length - 16, 16);
                var cipher = encrypted.AsSpan(15, encrypted.Length - 15 - 16);
                var plain = new byte[cipher.Length];
                using (var aes = new AesGcm(key, 16))
                    aes.Decrypt(nonce, cipher, tag, plain);
                return Encoding.UTF8.GetString(plain);
            }
            catch (CryptographicException)
            {
                return null;
            }
            catch (ArgumentException)
            {
                return null;
            }
        }

        // Chrome 127 and later can use app-bound encryption ("v20"); it cannot be
        // read outside the browser process, so that entry is skipped.
        if (encrypted.Length >= 3 && encrypted[0] == (byte)'v' && encrypted[1] == (byte)'2' && encrypted[2] == (byte)'0')
            return null;

        var legacy = UnprotectDpapi(encrypted);
        return legacy is { Length: > 0 } ? Encoding.UTF8.GetString(legacy) : null;
    }

    /// <summary>Decrypts data protected by the current Windows user with DPAPI.</summary>
    public static byte[]? UnprotectDpapi(byte[]? data)
    {
        if (data is null || data.Length == 0 || !OperatingSystem.IsWindows())
            return null;
        var input = IntPtr.Zero;
        var output = default(DataBlob);
        try
        {
            input = Marshal.AllocHGlobal(data.Length);
            Marshal.Copy(data, 0, input, data.Length);
            var blob = new DataBlob { Size = data.Length, Data = input };
            if (!CryptUnprotectData(ref blob, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, 0x01, out output) ||
                output.Data == IntPtr.Zero || output.Size <= 0)
            {
                return null;
            }
            var result = new byte[output.Size];
            Marshal.Copy(output.Data, result, 0, output.Size);
            return result;
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException)
        {
            return null;
        }
        finally
        {
            if (output.Data != IntPtr.Zero)
                LocalFree(output.Data);
            if (input != IntPtr.Zero)
                Marshal.FreeHGlobal(input);
        }
    }
}
