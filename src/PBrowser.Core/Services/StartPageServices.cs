using System.Globalization;
using System.Text.Json;
using System.Xml;
using System.Xml.Linq;

namespace PBrowser.Core.Services;

/// <summary>A place for the weather card on the new tab page.</summary>
public sealed record WeatherPlace(string Name, string Country, double Latitude, double Longitude)
{
    public string DisplayName => string.IsNullOrWhiteSpace(Country) ? Name : $"{Name}, {Country}";
}

/// <summary>Current weather and today's high and low for a place.</summary>
public sealed record WeatherReport(
    double TemperatureC,
    double HighC,
    double LowC,
    double WindKmh,
    int WeatherCode,
    string Description,
    string Glyph,
    DateTimeOffset FetchedAt);

/// <summary>
/// Reads weather data from Open-Meteo, a free forecast service that needs no API
/// key. The new tab page asks for a city once and stores its coordinates.
/// </summary>
public sealed class WeatherService
{
    public const string GeocodingUrl = "https://geocoding-api.open-meteo.com/v1/search";
    public const string ForecastUrl = "https://api.open-meteo.com/v1/forecast";

    private readonly HttpClient _http;

    public WeatherService(HttpClient? httpClient = null)
    {
        _http = httpClient ?? new HttpClient { Timeout = TimeSpan.FromSeconds(12) };
    }

    /// <summary>Finds a city by name. Returns null when the city is not found.</summary>
    public async Task<WeatherPlace?> FindPlaceAsync(string? query, CancellationToken cancellationToken = default)
    {
        var text = (query ?? "").Trim();
        if (text.Length == 0 || text.Length > 100)
            return null;

        var url = $"{GeocodingUrl}?name={Uri.EscapeDataString(text)}&count=1&language=en&format=json";
        try
        {
            using var response = await _http.GetAsync(url, cancellationToken).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
                return null;
            await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
            using var document = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken).ConfigureAwait(false);
            if (!document.RootElement.TryGetProperty("results", out var results)
                || results.ValueKind != JsonValueKind.Array
                || results.GetArrayLength() == 0)
            {
                return null;
            }

            var first = results[0];
            var name = ReadString(first, "name");
            if (name.Length == 0)
                return null;
            if (!first.TryGetProperty("latitude", out var latitudeElement)
                || !first.TryGetProperty("longitude", out var longitudeElement)
                || !latitudeElement.TryGetDouble(out var latitude)
                || !longitudeElement.TryGetDouble(out var longitude))
            {
                return null;
            }
            return new WeatherPlace(name, ReadString(first, "country"), latitude, longitude);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException or IOException)
        {
            return null;
        }
    }

    /// <summary>Reads the current weather for a place. Returns null when it is not available.</summary>
    public async Task<WeatherReport?> GetWeatherAsync(WeatherPlace? place, CancellationToken cancellationToken = default)
    {
        if (place is null || place.Latitude is < -90 or > 90 || place.Longitude is < -180 or > 180)
            return null;

        var latitude = place.Latitude.ToString("0.####", CultureInfo.InvariantCulture);
        var longitude = place.Longitude.ToString("0.####", CultureInfo.InvariantCulture);
        var url = $"{ForecastUrl}?latitude={latitude}&longitude={longitude}" +
            "&current=temperature_2m,weather_code,wind_speed_10m" +
            "&daily=temperature_2m_max,temperature_2m_min&timezone=auto&forecast_days=1";
        try
        {
            using var response = await _http.GetAsync(url, cancellationToken).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
                return null;
            await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
            using var document = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken).ConfigureAwait(false);
            var root = document.RootElement;
            if (!root.TryGetProperty("current", out var current) || current.ValueKind != JsonValueKind.Object)
                return null;
            if (!current.TryGetProperty("temperature_2m", out var temperatureElement) || !temperatureElement.TryGetDouble(out var temperature))
                return null;

            var code = current.TryGetProperty("weather_code", out var codeElement) && codeElement.TryGetInt32(out var parsedCode)
                ? parsedCode
                : -1;
            var wind = current.TryGetProperty("wind_speed_10m", out var windElement) && windElement.TryGetDouble(out var parsedWind)
                ? parsedWind
                : 0;

            double high = temperature;
            double low = temperature;
            if (root.TryGetProperty("daily", out var daily) && daily.ValueKind == JsonValueKind.Object)
            {
                var highs = ReadFirstDouble(daily, "temperature_2m_max");
                var lows = ReadFirstDouble(daily, "temperature_2m_min");
                if (highs is double h)
                    high = h;
                if (lows is double l)
                    low = l;
            }

            return new WeatherReport(temperature, high, low, wind, code, Describe(code), GlyphFor(code), DateTimeOffset.UtcNow);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException or IOException)
        {
            return null;
        }
    }

    /// <summary>A short text for a WMO weather code.</summary>
    public static string Describe(int code) => code switch
    {
        0 => "Clear sky",
        1 => "Mainly clear",
        2 => "Partly cloudy",
        3 => "Overcast",
        45 or 48 => "Fog",
        >= 51 and <= 57 => "Drizzle",
        >= 61 and <= 67 => "Rain",
        >= 71 and <= 77 => "Snow",
        80 or 81 or 82 => "Rain showers",
        85 or 86 => "Snow showers",
        95 => "Thunderstorm",
        96 or 99 => "Thunderstorm with hail",
        _ => "Weather"
    };

    /// <summary>A Segoe Fluent Icons glyph for a WMO weather code.</summary>
    public static string GlyphFor(int code) => code switch
    {
        0 or 1 => "\uE706",
        95 or 96 or 99 => "\uE7BA",
        _ => "\uE753"
    };

    private static string ReadString(JsonElement root, string property)
    {
        return root.TryGetProperty(property, out var element) && element.ValueKind == JsonValueKind.String
            ? (element.GetString() ?? "").Trim()
            : "";
    }

    private static double? ReadFirstDouble(JsonElement root, string property)
    {
        if (!root.TryGetProperty(property, out var element) || element.ValueKind != JsonValueKind.Array || element.GetArrayLength() == 0)
            return null;
        return element[0].ValueKind == JsonValueKind.Number && element[0].TryGetDouble(out var value) ? value : null;
    }
}

/// <summary>One headline on the new tab news card.</summary>
public sealed record NewsItem(string Title, string Link, string Source, DateTimeOffset? PublishedAt, string? ImageUrl = null);

/// <summary>Reads top news headlines from the BBC News RSS feed.</summary>
public sealed class NewsService
{
    public const string DefaultFeedUrl = "https://feeds.bbci.co.uk/news/rss.xml";

    private readonly HttpClient _http;

    public NewsService(HttpClient? httpClient = null)
    {
        _http = httpClient ?? new HttpClient { Timeout = TimeSpan.FromSeconds(12) };
        if (!_http.DefaultRequestHeaders.UserAgent.Any())
        {
            _http.DefaultRequestHeaders.TryAddWithoutValidation(
                "User-Agent",
                "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0.0.0 Safari/537.36 Edg/131.0.0.0");
        }
    }

    public async Task<IReadOnlyList<NewsItem>> GetHeadlinesAsync(int max = 6, IEnumerable<string>? feedUrls = null, CancellationToken cancellationToken = default)
    {
        var urls = (feedUrls ?? Array.Empty<string>())
            .Select(u => (u ?? "").Trim())
            .Where(u => u.Length > 0 && UrlHelper.IsHttpUrl(u))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        if (urls.Count == 0)
            urls.Add(DefaultFeedUrl);

        var all = new List<NewsItem>();
        foreach (var url in urls)
        {
            try
            {
                using var response = await _http.GetAsync(url, cancellationToken).ConfigureAwait(false);
                if (!response.IsSuccessStatusCode)
                    continue;
                var xml = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
                all.AddRange(ParseFeed(xml, max));
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or IOException)
            {
                // Try the next feed.
            }
        }

        // Deduplicate by link and keep the newest items first.
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var result = new List<NewsItem>();
        foreach (var item in all.OrderByDescending(i => i.PublishedAt ?? DateTimeOffset.MinValue))
        {
            if (result.Count >= max)
                break;
            if (!seen.Add(item.Link))
                continue;
            result.Add(item);
        }
        return result;
    }

    /// <summary>Reads the headlines from an RSS document.</summary>
    public static IReadOnlyList<NewsItem> ParseFeed(string? xml, int max = 6)
    {
        var items = new List<NewsItem>();
        if (max <= 0 || string.IsNullOrWhiteSpace(xml))
            return items;

        try
        {
            var document = XDocument.Parse(xml);
            foreach (var item in document.Descendants("item"))
            {
                if (items.Count >= max)
                    break;
                var title = ((string?)item.Element("title") ?? "").Trim();
                var link = ((string?)item.Element("link") ?? "").Trim();
                if (title.Length == 0 || link.Length == 0 || !UrlHelper.IsHttpUrl(link))
                    continue;

                var source = ((string?)item.Element("source") ?? "").Trim();

                // Look for a cover image in the feed item. Google News and many
                // other feeds expose it through media tags, an enclosure, or an
                // image inside the description.
                string? imageUrl = null;
                var enclosure = item.Element("enclosure");
                if (enclosure is not null)
                {
                    var type = enclosure.Attribute("type")?.Value ?? "";
                    if (type.StartsWith("image/", StringComparison.OrdinalIgnoreCase))
                        imageUrl = enclosure.Attribute("url")?.Value;
                }
                if (string.IsNullOrWhiteSpace(imageUrl))
                {
                    XNamespace media = "http://search.yahoo.com/mrss/";
                    foreach (var element in item.Descendants())
                    {
                        if (element.Name != media + "content" && element.Name != media + "thumbnail")
                            continue;
                        var candidate = element.Attribute("url")?.Value;
                        if (!string.IsNullOrWhiteSpace(candidate))
                        {
                            imageUrl = candidate;
                            break;
                        }
                    }
                }
                if (string.IsNullOrWhiteSpace(imageUrl))
                {
                    var description = (string?)item.Element("description") ?? "";
                    var match = System.Text.RegularExpressions.Regex.Match(
                        description,
                        "<img[^>]+src\\s*=\\s*[\"']([^\"']+)[\"']",
                        System.Text.RegularExpressions.RegexOptions.IgnoreCase);
                    if (match.Success)
                        imageUrl = match.Groups[1].Value;
                }
                if (!string.IsNullOrWhiteSpace(imageUrl) && !UrlHelper.IsHttpUrl(imageUrl))
                    imageUrl = null;

                if (source.Length == 0)
                {
                    // Google News titles end with " - Source" when the item has no
                    // separate source element.
                    var dash = title.LastIndexOf(" - ", StringComparison.Ordinal);
                    if (dash > 0)
                    {
                        source = title[(dash + 3)..].Trim();
                        title = title[..dash].Trim();
                    }
                }

                DateTimeOffset? published = null;
                if (DateTimeOffset.TryParse(
                        (string?)item.Element("pubDate"),
                        CultureInfo.InvariantCulture,
                        DateTimeStyles.AllowWhiteSpaces,
                        out var parsed))
                {
                    published = parsed;
                }
                items.Add(new NewsItem(title, link, source, published, imageUrl));
            }
        }
        catch (XmlException)
        {
            // A broken feed shows no news headlines.
        }
        return items;
    }
}

/// <summary>
/// Per-site allow or deny decisions for WebView2 permission requests, such as
/// camera, microphone, location, notifications, and clipboard access.
/// </summary>
public sealed class SitePermissionStore
{
    private readonly Dictionary<string, bool> _decisions = new(StringComparer.OrdinalIgnoreCase);
    private readonly object _gate = new();

    private static string Key(string? origin, string? kind) =>
        ((origin ?? "").Trim().TrimEnd('/').ToLowerInvariant()) + "|" + (kind ?? "").Trim();

    public bool? Get(string? origin, string? kind)
    {
        var key = Key(origin, kind);
        if (key.StartsWith('|'))
            return null;
        lock (_gate)
            return _decisions.TryGetValue(key, out var decision) ? decision : null;
    }

    public void Set(string? origin, string? kind, bool allow)
    {
        var key = Key(origin, kind);
        if (key.StartsWith('|'))
            return;
        lock (_gate)
            _decisions[key] = allow;
    }

    /// <summary>Forgets every saved permission decision.</summary>
    public void ClearAll()
    {
        lock (_gate)
            _decisions.Clear();
    }

    /// <summary>Forgets every decision for one site.</summary>
    public void Reset(string? origin)
    {
        var prefix = (origin ?? "").Trim().TrimEnd('/').ToLowerInvariant() + "|";
        if (prefix == "|")
            return;
        lock (_gate)
        {
            foreach (var key in _decisions.Keys.Where(k => k.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)).ToList())
                _decisions.Remove(key);
        }
    }
}
