using System.Net;
using System.Text;
using System.Text.Json;
using PBrowser.Core.Services;

namespace PBrowser.Core.Tests;

public class FaviconStoreTests : IDisposable
{
    private readonly TempDirectory _temp = new();
    public void Dispose() => _temp.Dispose();

    private static readonly byte[] PngBytes = { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 1, 2, 3, 4 };
    private static readonly byte[] IcoBytes = { 0x00, 0x00, 0x01, 0x00, 1, 0, 1, 0 };

    private sealed class StubHandler : HttpMessageHandler
    {
        public Func<HttpRequestMessage, HttpResponseMessage> Respond { get; set; } = _ => new HttpResponseMessage(HttpStatusCode.NotFound);
        public int Requests { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests++;
            return Task.FromResult(Respond(request));
        }
    }

    private static HttpResponseMessage Bytes(byte[] bytes, string contentType = "image/png") =>
        new(HttpStatusCode.OK) { Content = new ByteArrayContent(bytes) { Headers = { { "Content-Type", contentType } } } };

    [Fact]
    public async Task FetchesCachesAndReusesIcons()
    {
        var handler = new StubHandler { Respond = _ => Bytes(PngBytes) };
        var folder = _temp.File("favicons");
        var store = new FaviconStore(folder, new HttpClient(handler));

        Assert.Null(store.FindCachedFile("https://github.com/"));
        var path = await store.GetOrFetchAsync("https://github.com/user/repo");
        Assert.NotNull(path);
        Assert.Equal(".png", Path.GetExtension(path));
        Assert.Equal(PngBytes, File.ReadAllBytes(path!));
        Assert.Equal(1, handler.Requests);

        // The next call uses the cache and the same file is returned again.
        var again = await store.GetOrFetchAsync("https://github.com/other");
        Assert.Equal(path, again);
        Assert.Equal(1, handler.Requests);
        Assert.Equal(path, store.FindCachedFile("https://www.github.com/"));
        Assert.Equal(path, new FaviconStore(folder, new HttpClient(handler)).FindCachedFile("https://github.com/"));
    }

    [Fact]
    public async Task RejectsBrokenIconsAndDoesNotRetry()
    {
        var handler = new StubHandler
        {
            Respond = _ => new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("<html>not an image</html>", Encoding.UTF8, "text/html")
            }
        };
        var store = new FaviconStore(_temp.File("favicons"), new HttpClient(handler));
        Assert.Null(await store.GetOrFetchAsync("https://broken.example.com/"));
        Assert.Equal(1, handler.Requests);
        Assert.Null(await store.GetOrFetchAsync("https://broken.example.com/page"));
        Assert.Equal(1, handler.Requests);
        Assert.Null(store.FindCachedFile("https://broken.example.com/"));
    }

    [Fact]
    public void SaveIconStoresPageFaviconsAndReplacesOlderFormat()
    {
        var store = new FaviconStore(_temp.File("favicons"), new HttpClient(new StubHandler()));
        var ico = store.SaveIcon("https://www.example.com/page", IcoBytes);
        Assert.NotNull(ico);
        Assert.Equal(".ico", Path.GetExtension(ico));
        Assert.Equal(ico, store.FindCachedFile("https://example.com/"));

        var png = store.SaveIcon("https://example.com/other", PngBytes);
        Assert.NotNull(png);
        Assert.Equal(".png", Path.GetExtension(png));
        Assert.Equal(png, store.FindCachedFile("https://example.com/"));
        Assert.False(File.Exists(ico));

        Assert.Null(store.SaveIcon("https://example.com/", new byte[] { 1, 2, 3 }));
        Assert.Null(store.SaveIcon("file:///C:/page.html", PngBytes));
        Assert.Null(store.FindCachedFile("not a url"));
    }
}

public class WeatherServiceTests : IDisposable
{
    private readonly TempDirectory _temp = new();
    public void Dispose() => _temp.Dispose();

    private sealed class StubHandler : HttpMessageHandler
    {
        public Func<HttpRequestMessage, HttpResponseMessage> Respond { get; set; } = _ => new HttpResponseMessage(HttpStatusCode.NotFound);

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(Respond(request));
    }

    private static HttpResponseMessage Json(string json) =>
        new(HttpStatusCode.OK) { Content = new StringContent(json, Encoding.UTF8, "application/json") };

    [Fact]
    public async Task FindsAPlaceAndReadsTheWeather()
    {
        var seen = new List<string>();
        var handler = new StubHandler
        {
            Respond = request =>
            {
                seen.Add(request.RequestUri!.ToString());
                if (request.RequestUri!.ToString().StartsWith(WeatherService.GeocodingUrl, StringComparison.Ordinal))
                {
                    return Json("""
                        {"results":[{"name":"Berlin","latitude":52.52437,"longitude":13.41053,"country":"Germany"}]}
                        """);
                }
                return Json("""
                    {"current":{"temperature_2m":1.5,"weather_code":3,"wind_speed_10m":7.3},
                     "daily":{"temperature_2m_max":[4.2],"temperature_2m_min":[-1.1]}}
                    """);
            }
        };
        var service = new WeatherService(new HttpClient(handler));
        var place = await service.FindPlaceAsync(" Berlin ");
        Assert.NotNull(place);
        Assert.Equal("Berlin", place!.Name);
        Assert.Equal("Germany", place.Country);
        Assert.Equal("Berlin, Germany", place.DisplayName);
        Assert.Equal(52.52437, place.Latitude, 4);
        Assert.Contains(Uri.EscapeDataString("Berlin"), seen[0]);

        var report = await service.GetWeatherAsync(place);
        Assert.NotNull(report);
        Assert.Equal(1.5, report!.TemperatureC, 3);
        Assert.Equal(4.2, report.HighC, 3);
        Assert.Equal(-1.1, report.LowC, 3);
        Assert.Equal(7.3, report.WindKmh, 3);
        Assert.Equal("Overcast", report.Description);
        Assert.Equal("\uE753", report.Glyph);
        Assert.Contains("latitude=52.5244", seen[1]);
    }

    [Fact]
    public async Task ReturnsNullWhenThePlaceIsUnknownOrTheRequestFails()
    {
        var handler = new StubHandler
        {
            Respond = _ => Json("""{"results":[]}""")
        };
        var service = new WeatherService(new HttpClient(handler));
        Assert.Null(await service.FindPlaceAsync("Nowhereville"));
        Assert.Null(await service.FindPlaceAsync("   "));
        Assert.Null(await service.GetWeatherAsync(null));
        Assert.Null(await service.GetWeatherAsync(new WeatherPlace("Bad", "", 200, 0)));

        var failing = new WeatherService(new HttpClient(new StubHandler
        {
            Respond = _ => throw new HttpRequestException("offline")
        }));
        Assert.Null(await failing.FindPlaceAsync("Berlin"));

        // A forecast without current data is not usable.
        var empty = new WeatherService(new HttpClient(new StubHandler { Respond = _ => Json("{}") }));
        Assert.Null(await empty.GetWeatherAsync(new WeatherPlace("Berlin", "", 52.5, 13.4)));
    }

    [Fact]
    public void DescribesWeatherCodes()
    {
        Assert.Equal("Clear sky", WeatherService.Describe(0));
        Assert.Equal("Rain", WeatherService.Describe(63));
        Assert.Equal("Thunderstorm with hail", WeatherService.Describe(99));
        Assert.Equal("Weather", WeatherService.Describe(-1));
        Assert.Equal("\uE706", WeatherService.GlyphFor(0));
        Assert.Equal("\uE7BA", WeatherService.GlyphFor(95));
        Assert.Equal("\uE753", WeatherService.GlyphFor(3));
    }
}

public class NewsServiceTests
{
    private const string Feed = """
        <?xml version="1.0" encoding="UTF-8"?>
        <rss version="2.0"><channel><title>Top stories</title>
        <item><title>First headline</title><link>https://news.example.com/first</link><source url="https://example.com">Example News</source><pubDate>Wed, 23 Dec 2026 09:30:00 GMT</pubDate></item>
        <item><title>Second headline - Other Source</title><link>https://news.example.com/second</link></item>
        <item><title>Relative link is skipped</title><link>/relative</link></item>
        <item><title>Third headline</title><link>https://news.example.com/third</link></item>
        </channel></rss>
        """;

    [Fact]
    public void ParsesRssItems()
    {
        var items = NewsService.ParseFeed(Feed, 2);
        Assert.Equal(2, items.Count);
        Assert.Equal("First headline", items[0].Title);
        Assert.Equal("https://news.example.com/first", items[0].Link);
        Assert.Equal("Example News", items[0].Source);
        Assert.NotNull(items[0].PublishedAt);
        Assert.Equal("Second headline", items[1].Title);
        Assert.Equal("Other Source", items[1].Source);
        Assert.Null(items[1].PublishedAt);

        var all = NewsService.ParseFeed(Feed, 10);
        Assert.Equal(3, all.Count);
        Assert.DoesNotContain(all, item => item.Link.Contains("relative", StringComparison.Ordinal));
        Assert.Empty(NewsService.ParseFeed("not xml"));
        Assert.Empty(NewsService.ParseFeed(Feed, 0));
    }

    [Fact]
    public async Task ReadsHeadlinesFromTheFeed()
    {
        var requested = "";
        var handler = new StubHandler(request =>
        {
            requested = request.RequestUri!.ToString();
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(Feed, Encoding.UTF8, "application/xml")
            };
        });
        var service = new NewsService(new HttpClient(handler));
        var items = await service.GetHeadlinesAsync(2);
        Assert.Equal(2, items.Count);
        Assert.Equal("First headline", items[0].Title);
        Assert.Equal(NewsService.DefaultFeedUrl, requested);

        var failing = new NewsService(new HttpClient(new StubHandler(_ =>
            new HttpResponseMessage(HttpStatusCode.ServiceUnavailable))));
        Assert.Empty(await failing.GetHeadlinesAsync(3));
    }

    private sealed class StubHandler : HttpMessageHandler
    {
        private readonly Func<HttpRequestMessage, HttpResponseMessage> _respond;
        public StubHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) => _respond = respond;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(_respond(request));
    }
}

public class MediaSessionMessagesTests
{
    private static JsonElement Parse(string json)
    {
        using var document = JsonDocument.Parse(json);
        return document.RootElement.Clone();
    }

    [Fact]
    public void ParsesPlayingState()
    {
        var info = MediaSessionMessages.Parse(Parse("""
            {"title":"  Song title ","artist":"Artist","album":"Album","artwork":"https://img.example.com/a.jpg",
             "playing":true,"position":42.5,"duration":180,"canNext":true,"canPrevious":false}
            """));
        Assert.NotNull(info);
        Assert.Equal("Song title", info!.Title);
        Assert.Equal("Artist", info.Artist);
        Assert.Equal("Album", info.Album);
        Assert.Equal("https://img.example.com/a.jpg", info.ArtworkUrl);
        Assert.True(info.IsPlaying);
        Assert.Equal(42.5, info.PositionSeconds, 3);
        Assert.Equal(180, info.DurationSeconds, 3);
        Assert.True(info.CanNext);
        Assert.False(info.CanPrevious);
    }

    [Fact]
    public void ClampsValuesAndRejectsEmptyState()
    {
        var clamped = MediaSessionMessages.Parse(Parse("""
            {"title":"Film","artist":42,"artwork":"javascript:alert(1)","playing":false,"position":500,"duration":100,"canNext":"yes"}
            """));
        Assert.NotNull(clamped);
        Assert.Equal("Film", clamped!.Title);
        Assert.Equal("", clamped.Artist);
        Assert.Equal("", clamped.ArtworkUrl);
        Assert.Equal(100, clamped.PositionSeconds, 3);
        Assert.False(clamped.IsPlaying);
        Assert.False(clamped.CanNext);

        Assert.Null(MediaSessionMessages.Parse(Parse("""{"title":"","playing":false}""")));
        Assert.Null(MediaSessionMessages.Parse(Parse("[]")));
        Assert.Null(MediaSessionMessages.Parse(Parse("\"text\"")));

        var negative = MediaSessionMessages.Parse(Parse("""{"title":"X","playing":true,"position":-5,"duration":-1}"""));
        Assert.NotNull(negative);
        Assert.Equal(0, negative!.PositionSeconds, 3);
        Assert.Equal(0, negative.DurationSeconds, 3);
    }
}

public class SitePermissionStoreTests
{
    [Fact]
    public void StoresAndResetsDecisionsPerSite()
    {
        var store = new SitePermissionStore();
        Assert.Null(store.Get("https://example.com", "Camera"));
        store.Set("https://example.com", "Camera", true);
        store.Set("https://Example.com/", "Microphone", false);
        store.Set("https://other.example.com", "Camera", false);

        Assert.True(store.Get("https://example.com/", "Camera"));
        Assert.False(store.Get("https://example.com", "Microphone"));
        Assert.False(store.Get("https://other.example.com", "Camera"));

        store.Reset("https://example.com");
        Assert.Null(store.Get("https://example.com", "Camera"));
        Assert.Null(store.Get("https://example.com", "Microphone"));
        Assert.False(store.Get("https://other.example.com", "Camera"));

        // Decisions without an origin are ignored.
        store.Set("", "Camera", true);
        Assert.Null(store.Get("", "Camera"));
    }
}

public class NewTabSettingsTests : IDisposable
{
    private readonly TempDirectory _temp = new();
    public void Dispose() => _temp.Dispose();

    [Fact]
    public async Task SavesNewTabSettingsAndSanitizesThem()
    {
        var file = _temp.File("settings.json");
        var store = new SettingsStore(file);
        Assert.True(store.Current.NewTabShowQuickLinks);
        Assert.True(store.Current.NewTabShowRecent);
        Assert.False(store.Current.NewTabShowWeather);
        Assert.False(store.Current.NewTabShowNews);
        Assert.False(store.Current.NewTabWallpaperEnabled);
        Assert.Equal("", store.Current.NewTabWallpaperPath);

        var settings = SettingsStore.Clone(store.Current);
        settings.NewTabShowQuickLinks = false;
        settings.NewTabShowRecent = false;
        settings.NewTabShowWeather = true;
        settings.NewTabShowNews = true;
        settings.NewTabWallpaperEnabled = true;
        settings.NewTabWallpaperPath = "  C:\\wallpapers\\sky.png  ";
        settings.NewTabWeatherCity = "  Berlin, Germany  ";
        settings.NewTabWeatherLatitude = 52.52437;
        settings.NewTabWeatherLongitude = 13.41053;
        await store.SaveAsync(settings);

        var reloaded = new SettingsStore(file).Current;
        Assert.False(reloaded.NewTabShowQuickLinks);
        Assert.False(reloaded.NewTabShowRecent);
        Assert.True(reloaded.NewTabShowWeather);
        Assert.True(reloaded.NewTabShowNews);
        Assert.True(reloaded.NewTabWallpaperEnabled);
        Assert.Equal("C:\\wallpapers\\sky.png", reloaded.NewTabWallpaperPath);
        Assert.Equal("Berlin, Germany", reloaded.NewTabWeatherCity);
        Assert.Equal(52.52437, reloaded.NewTabWeatherLatitude!.Value, 4);

        // Coordinates outside the valid range are dropped, together.
        var bad = SettingsStore.Clone(reloaded);
        bad.NewTabWeatherLatitude = 200;
        bad.NewTabWeatherLongitude = 13;
        await store.SaveAsync(bad);
        var sanitized = new SettingsStore(file).Current;
        Assert.Null(sanitized.NewTabWeatherLatitude);
        Assert.Null(sanitized.NewTabWeatherLongitude);
        Assert.True(sanitized.NewTabShowWeather);
    }
}
