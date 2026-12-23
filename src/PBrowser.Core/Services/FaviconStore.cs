using System.Collections.Concurrent;
using System.Globalization;

namespace PBrowser.Core.Services;

/// <summary>
/// Stores small website icons (favicons) in a folder keyed by site host. Icons
/// come from the page's own favicon when a site is visited, or from a public
/// icon service for sites that were not visited in this session yet.
/// </summary>
public sealed class FaviconStore
{
    public const int MaxBytes = 512 * 1024;
    public const string IconServiceFormat = "https://icons.duckduckgo.com/ip3/{0}.ico";

    private static readonly string[] KnownExtensions = { "png", "ico", "jpg", "gif", "webp" };
    private readonly string _folder;
    private readonly HttpClient _http;
    private readonly ConcurrentDictionary<string, Lazy<Task<string?>>> _inflight = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, byte> _failed = new(StringComparer.Ordinal);

    public FaviconStore(string folder, HttpClient? httpClient = null)
    {
        _folder = folder;
        _http = httpClient ?? CreateHttpClient();
    }

    /// <summary>Deletes every cached favicon file.</summary>
    public void ClearAll()
    {
        try
        {
            if (!Directory.Exists(_folder))
                return;
            foreach (var file in Directory.EnumerateFiles(_folder))
            {
                try { File.Delete(file); } catch { }
            }
        }
        catch { }
    }

    public static HttpClient CreateHttpClient()
    {
        var handler = new HttpClientHandler { AllowAutoRedirect = true };
        var client = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(12) };
        client.DefaultRequestHeaders.TryAddWithoutValidation(
            "User-Agent",
            "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0.0.0 Safari/537.36 Edg/131.0.0.0");
        client.DefaultRequestHeaders.TryAddWithoutValidation("Accept", "image/*,*/*;q=0.8");
        return client;
    }

    /// <summary>Returns the cache key for a site URL (its host without www.), or null.</summary>
    public static string? GetSiteKey(string? url)
    {
        var key = UrlHelper.GetSiteKey(url);
        if (key.Length == 0 || key.Length > 255)
            return null;
        foreach (var ch in key)
        {
            if (!char.IsAsciiLetterOrDigit(ch) && ch is not '.' and not '-')
                return null;
        }
        return key;
    }

    /// <summary>Returns the cached icon file for a site URL, or null when none is stored.</summary>
    public string? FindCachedFile(string? url)
    {
        var key = GetSiteKey(url);
        if (key is null)
            return null;
        foreach (var ext in KnownExtensions)
        {
            var path = Path.Combine(_folder, key + "." + ext);
            try
            {
                if (File.Exists(path))
                    return path;
            }
            catch { }
        }
        return null;
    }

    /// <summary>
    /// Returns the cached icon file for a site, or fetches it from the icon
    /// service and stores it. Returns null when no icon is available.
    /// </summary>
    public async Task<string?> GetOrFetchAsync(string? url)
    {
        var cached = FindCachedFile(url);
        if (cached is not null)
            return cached;

        var key = GetSiteKey(url);
        if (key is null || _failed.ContainsKey(key))
            return null;

        var lazy = _inflight.GetOrAdd(key, k => new Lazy<Task<string?>>(() => FetchAsync(k)));
        try
        {
            return await lazy.Value.ConfigureAwait(false);
        }
        finally
        {
            _inflight.TryRemove(key, out _);
        }
    }

    private async Task<string?> FetchAsync(string key)
    {
        try
        {
            var requestUrl = string.Format(CultureInfo.InvariantCulture, IconServiceFormat, Uri.EscapeDataString(key));
            using var response = await _http.GetAsync(requestUrl).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                _failed[key] = 0;
                return null;
            }
            if (response.Content.Headers.ContentLength is long declared && declared > MaxBytes)
            {
                _failed[key] = 0;
                return null;
            }
            var bytes = await ReadLimitedAsync(response.Content, MaxBytes).ConfigureAwait(false);
            var saved = bytes is null ? null : SaveIconBytes(key, bytes);
            if (saved is null)
                _failed[key] = 0;
            return saved;
        }
        catch
        {
            _failed[key] = 0;
            return null;
        }
    }

    private static async Task<byte[]?> ReadLimitedAsync(HttpContent content, int maxBytes)
    {
        await using var stream = await content.ReadAsStreamAsync().ConfigureAwait(false);
        using var memory = new MemoryStream();
        var buffer = new byte[8192];
        int read;
        while ((read = await stream.ReadAsync(buffer).ConfigureAwait(false)) > 0)
        {
            if (memory.Length + read > maxBytes)
                return null;
            memory.Write(buffer, 0, read);
        }
        return memory.Length == 0 ? null : memory.ToArray();
    }

    /// <summary>
    /// Stores icon bytes for the site of <paramref name="url"/>. Used with the
    /// favicon that the WebView2 engine reads from a visited page.
    /// </summary>
    public string? SaveIcon(string? url, byte[]? bytes)
    {
        var key = GetSiteKey(url);
        if (key is null || bytes is null || bytes.Length == 0 || bytes.Length > MaxBytes)
            return null;
        var saved = SaveIconBytes(key, bytes);
        if (saved is not null)
            _failed.TryRemove(key, out _);
        return saved;
    }

    private string? SaveIconBytes(string key, byte[] bytes)
    {
        var extension = DetectImageExtension(bytes);
        if (extension is null)
            return null;
        try
        {
            Directory.CreateDirectory(_folder);
            var target = Path.Combine(_folder, key + "." + extension);
            try
            {
                if (File.Exists(target) && new FileInfo(target).Length == bytes.Length)
                {
                    var existing = File.ReadAllBytes(target);
                    if (existing.AsSpan().SequenceEqual(bytes))
                        return target;
                }
            }
            catch { }

            var temp = target + ".tmp-" + Guid.NewGuid().ToString("N");
            File.WriteAllBytes(temp, bytes);
            File.Move(temp, target, overwrite: true);

            // Keep one file per site so a changed format replaces the old icon.
            foreach (var other in KnownExtensions)
            {
                if (other == extension)
                    continue;
                var path = Path.Combine(_folder, key + "." + other);
                try
                {
                    if (File.Exists(path))
                        File.Delete(path);
                }
                catch { }
            }
            return target;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>Returns the file extension for a supported image format, or null.</summary>
    public static string? DetectImageExtension(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length >= 8 && bytes[0] == 0x89 && bytes[1] == 0x50 && bytes[2] == 0x4E && bytes[3] == 0x47)
            return "png";
        if (bytes.Length >= 4 && bytes[0] == 0x00 && bytes[1] == 0x00 && bytes[2] == 0x01 && bytes[3] == 0x00)
            return "ico";
        if (bytes.Length >= 3 && bytes[0] == 0xFF && bytes[1] == 0xD8 && bytes[2] == 0xFF)
            return "jpg";
        if (bytes.Length >= 6 && bytes[0] == 'G' && bytes[1] == 'I' && bytes[2] == 'F' && bytes[3] == '8')
            return "gif";
        if (bytes.Length >= 12 && bytes[0] == 'R' && bytes[1] == 'I' && bytes[2] == 'F' && bytes[3] == 'F'
            && bytes[8] == 'W' && bytes[9] == 'E' && bytes[10] == 'B' && bytes[11] == 'P')
            return "webp";
        return null;
    }
}
