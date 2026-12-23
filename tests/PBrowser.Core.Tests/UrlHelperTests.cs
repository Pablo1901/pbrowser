using PBrowser.Core.Services;

namespace PBrowser.Core.Tests;

public class UrlHelperTests
{
    private const string Bing = "https://www.bing.com/search?q={query}";
    private const string Duck = "https://duckduckgo.com/?q={query}";

    [Theory]
    [InlineData("github.com", "https://github.com/")]
    [InlineData("www.example.com/path?x=1", "https://www.example.com/path?x=1")]
    [InlineData("example.com:8080/login", "https://example.com:8080/login")]
    [InlineData("localhost:3000", "http://localhost:3000/")]
    [InlineData("127.0.0.1:8080/test", "http://127.0.0.1:8080/test")]
    [InlineData("http://example.com", "http://example.com/")]
    [InlineData("HTTPS://Example.COM/Path", "https://example.com/Path")]
    public void NormalizeAddress_ReturnsWebAddresses(string input, string expected)
    {
        Assert.Equal(expected, UrlHelper.NormalizeAddress(input, Bing));
    }

    [Theory]
    [InlineData("hello world", "https://www.bing.com/search?q=hello%20world")]
    [InlineData("weather", "https://www.bing.com/search?q=weather")]
    [InlineData("c# async await", "https://www.bing.com/search?q=c%23%20async%20await")]
    [InlineData("  spaced  out  ", "https://www.bing.com/search?q=spaced%20%20out")]
    public void NormalizeAddress_UsesSearchForQueries(string input, string expected)
    {
        Assert.Equal(expected, UrlHelper.NormalizeAddress(input, Bing));
    }

    [Fact]
    public void NormalizeAddress_UsesSelectedSearchEngine()
    {
        Assert.Equal("https://duckduckgo.com/?q=winui%20mica", UrlHelper.NormalizeAddress("winui mica", Duck));
    }

    [Fact]
    public void NormalizeAddress_EmptyInput_ReturnsEmpty()
    {
        Assert.Equal("", UrlHelper.NormalizeAddress("   ", Bing));
    }

    [Fact]
    public void NormalizeAddress_NewTabUrl_IsPreserved()
    {
        Assert.Equal(UrlHelper.NewTabUrl, UrlHelper.NormalizeAddress("pbbrowser://newtab", Bing));
    }

    [Theory]
    [InlineData("pbrowser://flags", "pbbrowser://flags")]
    [InlineData("PBROWSER://FLAGS", "pbbrowser://flags")]
    [InlineData("pbbrowser://flags", "pbbrowser://flags")]
    [InlineData("://settings", "pbbrowser://settings")]
    [InlineData("://settings/", "pbbrowser://settings")]
    [InlineData("pbrowser://settings", "pbbrowser://settings")]
    [InlineData("://settings/privacy", "pbbrowser://settings/privacy")]
    [InlineData("pbbrowser://settings/on-startup", "pbbrowser://settings/onstartup")]
    [InlineData("pbrowser://settings/passwords", "pbbrowser://settings/autofill")]
    [InlineData("pbrowser://settings/flags", "pbbrowser://flags")]
    [InlineData("://history", "pbbrowser://history")]
    [InlineData("pbrowser://downloads", "pbbrowser://downloads")]
    [InlineData("://bookmarks", "pbbrowser://bookmarks")]
    [InlineData("pbrowser://passwords", "pbbrowser://passwords")]
    [InlineData("://extensions", "pbbrowser://extensions")]
    [InlineData("pbrowser://newtab", "pbbrowser://newtab")]
    [InlineData("://home", "pbbrowser://newtab")]
    [InlineData("  ://settings?x=1  ", "pbbrowser://settings")]
    public void NormalizeAddress_AcceptsInternalAddresses(string input, string expected)
    {
        Assert.Equal(expected, UrlHelper.NormalizeAddress(input, Bing));
    }

    [Theory]
    [InlineData("https://example.com/flags")]
    [InlineData("pbrowser:flags")]
    [InlineData("://unknown")]
    [InlineData("://")]
    [InlineData("settings")]
    [InlineData("flags")]
    public void TryParseInternalUrl_RejectsOtherInput(string input)
    {
        Assert.False(UrlHelper.TryParseInternalUrl(input, out _));
    }

    [Fact]
    public void TryParseInternalUrl_ReadsPagesSectionsAndTitles()
    {
        Assert.True(UrlHelper.TryParseInternalUrl("Pbrowser://Flags", out var flags));
        Assert.Equal(InternalPageKind.Flags, flags.Kind);
        Assert.Equal("Flags", flags.Title);

        Assert.True(UrlHelper.TryParseInternalUrl("://settings/privacy", out var privacy));
        Assert.Equal(InternalPageKind.Settings, privacy.Kind);
        Assert.Equal("privacy", privacy.Section);
        Assert.Equal("Privacy and security", privacy.Title);
        Assert.Equal(UrlHelper.SettingsUrl + "/privacy", privacy.Url);

        Assert.True(UrlHelper.TryParseInternalUrl("pbrowser://settings/unknown", out var plain));
        Assert.Equal(UrlHelper.SettingsUrl, plain.Url);
        Assert.Equal("", plain.Section);

        Assert.True(UrlHelper.TryParseInternalUrl(": //not a page", out _) == false);
        Assert.True(UrlHelper.TryParseInternalUrl("://downloads", out var hub));
        Assert.Equal(InternalPageKind.Hub, hub.Kind);
        Assert.Equal("downloads", hub.Section);
        Assert.Equal("Downloads", hub.Title);
        Assert.Equal("pbbrowser://downloads", hub.Url);

        Assert.Equal("pbbrowser://flags", UrlHelper.GetSettingsUrl("flags"));
        Assert.Equal("pbbrowser://settings/appearance", UrlHelper.GetSettingsUrl("Appearance"));
        Assert.Equal("pbbrowser://settings", UrlHelper.GetSettingsUrl(null));
    }

    [Theory]
    [InlineData("example.com", true, "https://example.com/")]
    [InlineData("https://example.com/login", true, "https://example.com/login")]
    [InlineData("http://localhost:5000", true, "http://localhost:5000/")]
    [InlineData("javascript:alert(1)", false, "")]
    [InlineData("file:///C:/secret.txt", false, "")]
    [InlineData("not a host", false, "")]
    [InlineData("", false, "")]
    public void TryNormalizeSiteUrl_AcceptsOnlyHttp(string input, bool expectedOk, string expectedUrl)
    {
        var ok = UrlHelper.TryNormalizeSiteUrl(input, out var normalized);
        Assert.Equal(expectedOk, ok);
        if (expectedOk)
            Assert.Equal(expectedUrl, normalized);
    }

    [Theory]
    [InlineData("https://login.example.com/auth", "https://example.com/", true)]
    [InlineData("https://example.com/", "https://example.com/login", true)]
    [InlineData("https://example.com/", "https://www.example.com/", false)]
    [InlineData("https://notexample.com/", "https://example.com/", false)]
    [InlineData("https://example.com.evil.test/", "https://example.com/", false)]
    [InlineData("http://127.0.0.1:8080/", "http://127.0.0.1/", true)]
    [InlineData("http://10.0.0.2/", "http://10.0.0.1/", false)]
    public void HostMatches_RespectsHostBoundaries(string requestUrl, string savedUrl, bool expected)
    {
        Assert.Equal(expected, UrlHelper.HostMatches(requestUrl, savedUrl));
    }

    [Fact]
    public void HostMatches_RejectsParentDomainOfSavedHost()
    {
        Assert.False(UrlHelper.HostMatches("https://example.com/", "https://login.example.com/"));
    }

    [Theory]
    [InlineData("https://www.example.com/a", "example.com")]
    [InlineData("https://sub.example.co.uk/a", "sub.example.co.uk")]
    [InlineData("not a url", "not a url")]
    public void GetDisplayHost_StripsWww(string url, string expected)
    {
        Assert.Equal(expected, UrlHelper.GetDisplayHost(url));
    }

    [Fact]
    public void BuildSearchUrl_EncodesQuery()
    {
        Assert.Equal("https://search.test/?q=a%26b%20c", UrlHelper.BuildSearchUrl("https://search.test/?q={query}", "a&b c"));
    }

    [Fact]
    public void CanonicalizeHttpUrl_RemovesFragment()
    {
        Assert.Equal("https://example.com/page?id=2", UrlHelper.CanonicalizeHttpUrl("https://example.com/page?id=2#section"));
    }
}
