using System.Collections.Concurrent;
using System.Globalization;

namespace PBrowser.Core.Services;

/// <summary>
/// Stores website icons (favicons) in a folder keyed by site host. Icons come
/// from the page's own links (the largest one wins), the WebView2 engine, or a
/// public icon service for sites that were not visited yet. A lower quality
/// icon never replaces a better cached icon for the same site.
/// </summary>
public sealed class FaviconStore
{
    public const int MaxBytes = 512 * 1024;
    public const string IconServiceFormat = "https://www.google.com/s2/favicons?domain={0}&sz=256";

    private const int MaxCandidateIcons = 10;
    private static readonly string[] KnownExtensions = { "png", "ico", "jpg", "gif", "webp" };
    private readonly string _folder;
    private readonly HttpClient _http;
    private readonly object _fileLock = new();
    private readonly ConcurrentDictionary<string, Lazy<Task<string?>>> _inflight = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, byte> _failed = new(StringComparer.Ordinal);

    /// <summary>
    /// Raised after a cached icon file changes. The argument is the site key.
    /// The event can be raised from a background thread.
    /// </summary>
    public event Action<string>? IconUpdated;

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
            lock (_fileLock)
            {
                foreach (var file in Directory.EnumerateFiles(_folder))
                {
                    try { File.Delete(file); } catch { }
                }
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
        lock (_fileLock)
        {
            return FindCachedFileByKey(key);
        }
    }

    private string? FindCachedFileByKey(string key)
    {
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

    /// <summary>
    /// Downloads the best icon from the page's candidate icon links, stores it
    /// when it is as good as or better than the cached icon, and returns the
    /// best cached file. Falls back to the cached icon or the icon service.
    /// </summary>
    public async Task<string?> FetchBestIconAsync(
        string? pageUrl,
        IEnumerable<string>? candidateUrls,
        CancellationToken cancellationToken = default)
    {
        var key = GetSiteKey(pageUrl);
        if (key is null)
            return null;

        var urls = new List<string>();
        if (candidateUrls is not null)
        {
            foreach (var candidate in candidateUrls)
            {
                var url = (candidate ?? "").Trim();
                if (url.Length == 0 || url.Length > 2048 || !IsFetchableIconUrl(url))
                    continue;
                if (urls.Contains(url, StringComparer.OrdinalIgnoreCase))
                    continue;
                urls.Add(url);
                if (urls.Count >= MaxCandidateIcons)
                    break;
            }
        }

        byte[]? bestBytes = null;
        var bestQuality = -1L;
        if (urls.Count > 0)
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(5));
            var tasks = urls.Select(url => DownloadIconAsync(url, timeout.Token)).ToArray();
            byte[]?[] results;
            try
            {
                results = await Task.WhenAll(tasks).ConfigureAwait(false);
            }
            catch
            {
                results = Array.Empty<byte[]?>();
            }

            foreach (var bytes in results)
            {
                if (bytes is null)
                    continue;
                var quality = GetIconQuality(bytes);
                if (bestBytes is null || quality > bestQuality ||
                    (quality == bestQuality && bytes.Length > bestBytes.Length))
                {
                    bestBytes = bytes;
                    bestQuality = quality;
                }
            }
        }

        if (bestBytes is not null)
        {
            var saved = SaveIcon(pageUrl, bestBytes);
            if (saved is not null)
                return saved;
        }

        var cached = FindCachedFile(pageUrl);
        if (cached is not null)
            return cached;
        return await GetOrFetchAsync(pageUrl).ConfigureAwait(false);
    }

    private static bool IsFetchableIconUrl(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri))
            return false;
        return uri.Scheme.Equals(Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase) ||
               uri.Scheme.Equals(Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase);
    }

    private async Task<byte[]?> DownloadIconAsync(string url, CancellationToken cancellationToken)
    {
        try
        {
            using var response = await _http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, cancellationToken)
                .ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
                return null;
            if (response.Content.Headers.ContentLength is long declared && declared > MaxBytes)
                return null;
            var bytes = await ReadLimitedAsync(response.Content, MaxBytes, cancellationToken).ConfigureAwait(false);
            if (bytes is null || DetectImageExtension(bytes) is null)
                return null;
            return bytes;
        }
        catch
        {
            return null;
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
            string? saved = null;
            var updated = false;
            if (bytes is not null)
                saved = SaveIconBytes(key, bytes, out updated);
            if (saved is null)
                _failed[key] = 0;
            else if (updated)
                NotifyIconUpdated(key);
            return saved;
        }
        catch
        {
            _failed[key] = 0;
            return null;
        }
    }

    private static async Task<byte[]?> ReadLimitedAsync(
        HttpContent content,
        int maxBytes,
        CancellationToken cancellationToken = default)
    {
        await using var stream = await content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        using var memory = new MemoryStream();
        var buffer = new byte[8192];
        int read;
        while ((read = await stream.ReadAsync(buffer, cancellationToken).ConfigureAwait(false)) > 0)
        {
            if (memory.Length + read > maxBytes)
                return null;
            memory.Write(buffer, 0, read);
        }
        return memory.Length == 0 ? null : memory.ToArray();
    }

    /// <summary>
    /// Stores icon bytes for the site of <paramref name="url"/> when they are
    /// at least as good as the cached icon. Used with the favicon that the
    /// WebView2 engine reads from a visited page and with page icon links.
    /// </summary>
    public string? SaveIcon(string? url, byte[]? bytes)
    {
        var key = GetSiteKey(url);
        if (key is null || bytes is null || bytes.Length == 0 || bytes.Length > MaxBytes)
            return null;
        var saved = SaveIconBytes(key, bytes, out var updated);
        if (saved is not null)
            _failed.TryRemove(key, out _);
        if (updated)
            NotifyIconUpdated(key);
        return saved;
    }

    private string? SaveIconBytes(string key, byte[] bytes, out bool updated)
    {
        updated = false;
        var extension = DetectImageExtension(bytes);
        if (extension is null)
            return null;
        lock (_fileLock)
        {
            try
            {
                Directory.CreateDirectory(_folder);
                var existingPath = FindCachedFileByKey(key);
                if (existingPath is not null)
                {
                    byte[]? existingBytes = null;
                    try { existingBytes = File.ReadAllBytes(existingPath); } catch { }
                    if (existingBytes is not null)
                    {
                        if (existingBytes.AsSpan().SequenceEqual(bytes))
                            return existingPath;
                        // Keep a higher resolution icon when the new one is smaller.
                        if (GetIconQuality(bytes) < GetIconQuality(existingBytes))
                            return existingPath;
                    }
                }

                var target = Path.Combine(_folder, key + "." + extension);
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
                updated = true;
                return target;
            }
            catch
            {
                return null;
            }
        }
    }

    private void NotifyIconUpdated(string key)
    {
        try { IconUpdated?.Invoke(key); } catch { }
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

    /// <summary>
    /// Returns the largest pixel width and height of a supported icon format,
    /// or (0, 0) when the format or its header cannot be read.
    /// </summary>
    public static (int Width, int Height) GetIconSize(ReadOnlySpan<byte> bytes)
    {
        try
        {
            // PNG: IHDR chunk starts at byte 12.
            if (bytes.Length >= 24 && bytes[0] == 0x89 && bytes[1] == 0x50 && bytes[2] == 0x4E && bytes[3] == 0x47
                && bytes[12] == 'I' && bytes[13] == 'H' && bytes[14] == 'D' && bytes[15] == 'R')
            {
                var width = (bytes[16] << 24) | (bytes[17] << 16) | (bytes[18] << 8) | bytes[19];
                var height = (bytes[20] << 24) | (bytes[21] << 16) | (bytes[22] << 8) | bytes[23];
                return PositiveSize(width, height);
            }

            // ICO: directory entries hold one size per image. 0 means 256.
            if (bytes.Length >= 22 && bytes[0] == 0 && bytes[1] == 0 && bytes[2] == 1 && bytes[3] == 0)
            {
                var count = bytes[4] | (bytes[5] << 8);
                if (count <= 0 || bytes.Length < 6 + count * 16)
                    return (0, 0);
                var bestWidth = 0;
                var bestHeight = 0;
                long bestArea = 0;
                for (var i = 0; i < count; i++)
                {
                    var offset = 6 + i * 16;
                    var width = bytes[offset] == 0 ? 256 : bytes[offset];
                    var height = bytes[offset + 1] == 0 ? 256 : bytes[offset + 1];
                    long area = (long)width * height;
                    if (area > bestArea)
                    {
                        bestArea = area;
                        bestWidth = width;
                        bestHeight = height;
                    }
                }
                return PositiveSize(bestWidth, bestHeight);
            }

            // GIF: logical screen size.
            if (bytes.Length >= 10 && bytes[0] == 'G' && bytes[1] == 'I' && bytes[2] == 'F' && bytes[3] == '8')
            {
                var width = bytes[6] | (bytes[7] << 8);
                var height = bytes[8] | (bytes[9] << 8);
                return PositiveSize(width, height);
            }

            // JPEG: read the first start-of-frame marker.
            if (bytes.Length >= 4 && bytes[0] == 0xFF && bytes[1] == 0xD8)
            {
                var i = 2;
                while (i + 3 < bytes.Length)
                {
                    if (bytes[i] != 0xFF)
                    {
                        i++;
                        continue;
                    }
                    while (i < bytes.Length && bytes[i] == 0xFF)
                        i++;
                    if (i >= bytes.Length)
                        break;
                    var marker = bytes[i++];
                    if (marker == 0x01 || (marker >= 0xD0 && marker <= 0xD9))
                        continue;
                    if (i + 1 >= bytes.Length)
                        break;
                    var length = (bytes[i] << 8) | bytes[i + 1];
                    if (length < 2)
                        break;
                    if ((marker >= 0xC0 && marker <= 0xC3) || (marker >= 0xC5 && marker <= 0xC7) ||
                        (marker >= 0xC9 && marker <= 0xCB) || (marker >= 0xCD && marker <= 0xCF))
                    {
                        if (i + 6 < bytes.Length)
                        {
                            var height = (bytes[i + 3] << 8) | bytes[i + 4];
                            var width = (bytes[i + 5] << 8) | bytes[i + 6];
                            return PositiveSize(width, height);
                        }
                        break;
                    }
                    i += length;
                }
                return (0, 0);
            }

            // WebP: extended, lossy, or lossless header.
            if (bytes.Length >= 25 && bytes[0] == 'R' && bytes[1] == 'I' && bytes[2] == 'F' && bytes[3] == 'F'
                && bytes[8] == 'W' && bytes[9] == 'E' && bytes[10] == 'B' && bytes[11] == 'P')
            {
                if (bytes[12] == 'V' && bytes[13] == 'P' && bytes[14] == '8' && bytes[15] == 'X' && bytes.Length >= 30)
                {
                    var width = 1 + (bytes[24] | (bytes[25] << 8) | (bytes[26] << 16));
                    var height = 1 + (bytes[27] | (bytes[28] << 8) | (bytes[29] << 16));
                    return PositiveSize(width, height);
                }
                if (bytes[12] == 'V' && bytes[13] == 'P' && bytes[14] == '8' && bytes[15] == ' ' && bytes.Length >= 30)
                {
                    var width = (bytes[26] | (bytes[27] << 8)) & 0x3FFF;
                    var height = (bytes[28] | (bytes[29] << 8)) & 0x3FFF;
                    return PositiveSize(width, height);
                }
                if (bytes[12] == 'V' && bytes[13] == 'P' && bytes[14] == '8' && bytes[15] == 'L' && bytes[20] == 0x2F)
                {
                    uint bits = (uint)(bytes[21] | (bytes[22] << 8) | (bytes[23] << 16) | (bytes[24] << 24));
                    var width = (int)(bits & 0x3FFF) + 1;
                    var height = (int)((bits >> 14) & 0x3FFF) + 1;
                    return PositiveSize(width, height);
                }
            }
        }
        catch { }
        return (0, 0);
    }

    private static (int Width, int Height) PositiveSize(int width, int height) =>
        width > 0 && height > 0 ? (width, height) : (0, 0);

    /// <summary>Returns a pixel-area score used to compare icon quality.</summary>
    public static long GetIconQuality(ReadOnlySpan<byte> bytes)
    {
        var (width, height) = GetIconSize(bytes);
        return (long)width * height;
    }
}
