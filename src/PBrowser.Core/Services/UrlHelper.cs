using System.Text.RegularExpressions;

namespace PBrowser.Core.Services;

public sealed record SearchEngineDefinition(string Name, string SearchUrlTemplate);

public static class SearchEngines
{
    public static IReadOnlyList<SearchEngineDefinition> All { get; } = new[]
    {
        new SearchEngineDefinition("Bing", "https://www.bing.com/search?q={query}"),
        new SearchEngineDefinition("Google", "https://www.google.com/search?q={query}"),
        new SearchEngineDefinition("DuckDuckGo", "https://duckduckgo.com/?q={query}"),
        new SearchEngineDefinition("Brave", "https://search.brave.com/search?q={query}"),
        new SearchEngineDefinition("Startpage", "https://www.startpage.com/sp/search?query={query}")
    };

    public static SearchEngineDefinition Get(string? name)
    {
        return All.FirstOrDefault(e => string.Equals(e.Name, name, StringComparison.OrdinalIgnoreCase)) ?? All[0];
    }
}

/// <summary>The built-in pages that PBrowser opens from its own addresses.</summary>
public enum InternalPageKind
{
    NewTab,
    Settings,
    Hub,
    Flags
}

/// <summary>A parsed built-in address, such as pbrowser://flags or ://settings/privacy.</summary>
public sealed record InternalPage(InternalPageKind Kind, string Url, string Section)
{
    public string Title => Kind switch
    {
        InternalPageKind.NewTab => "New tab",
        InternalPageKind.Flags => "Flags",
        InternalPageKind.Settings => SettingsSectionTitle(Section) is { Length: > 0 } name ? name : "Settings",
        _ => char.ToUpperInvariant(Section.Length > 0 ? Section[0] : 'p') + (Section.Length > 0 ? Section[1..] : "browser")
    };

    public static string SettingsSectionTitle(string? section) => section switch
    {
        "profiles" => "Profiles",
        "autofill" => "Autofill and passwords",
        "privacy" => "Privacy and security",
        "performance" => "Performance",
        "appearance" => "Appearance",
        "searchengines" => "Search engines",
        "onstartup" => "On startup",
        "languages" => "Languages",
        "about" => "About",
        "flags" => "Flags",
        _ => ""
    };
}

/// <summary>
/// Turns omnibox text into a web address or a search URL, and provides the
/// URL normalisation rules shared by history, bookmarks and password matching.
/// </summary>
public static class UrlHelper
{
    public const string NewTabUrl = "pbbrowser://newtab";
    public const string SettingsUrl = "pbbrowser://settings";
    public const string FlagsUrl = "pbbrowser://flags";
    public const string HistoryUrl = "pbbrowser://history";
    public const string DownloadsUrl = "pbbrowser://downloads";
    public const string BookmarksUrl = "pbbrowser://bookmarks";
    public const string PasswordsUrl = "pbbrowser://passwords";
    public const string ExtensionsUrl = "pbbrowser://extensions";

    // pbrowser:// is the documented scheme. The short forms pbrowser:// and
    // :// are accepted in the address bar so typing a built-in page is easy.
    private static readonly string[] InternalSchemes = { "pbbrowser://", "pbrowser://", "://" };

    private static readonly Regex LocalhostRegex = new(
        @"^localhost(:\d{1,5})?([/?#].*)?$",
        RegexOptions.IgnoreCase | RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex Ipv4Regex = new(
        @"^(\d{1,3}\.){3}\d{1,3}(:\d{1,5})?([/?#].*)?$",
        RegexOptions.IgnoreCase | RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex DomainRegex = new(
        @"^[A-Za-z0-9\u00A1-\uFFFF-]+(\.[A-Za-z0-9\u00A1-\uFFFF-]+)+$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    public static string BuildSearchUrl(string searchUrlTemplate, string query)
    {
        var template = string.IsNullOrWhiteSpace(searchUrlTemplate)
            ? SearchEngines.All[0].SearchUrlTemplate
            : searchUrlTemplate;
        return template.Replace("{query}", Uri.EscapeDataString(query.Trim()), StringComparison.OrdinalIgnoreCase);
    }

    public static string BuildSearchUrl(string query) => BuildSearchUrl(SearchEngines.All[0].SearchUrlTemplate, query);

    /// <summary>
    /// Converts user input from the address bar into a URL to navigate to.
    /// Returns an empty string for empty input.
    /// </summary>
    public static string NormalizeAddress(string? input, string? searchUrlTemplate = null)
    {
        var text = (input ?? "").Trim();
        if (text.Length == 0)
            return "";

        if (TryParseInternalUrl(text, out var internalPage))
            return internalPage.Url;

        if (TryCreateExplicitUri(text, out var explicitUri))
            return explicitUri.AbsoluteUri;

        if (text.Any(char.IsWhiteSpace))
            return BuildSearchUrl(searchUrlTemplate ?? SearchEngines.All[0].SearchUrlTemplate, text);

        if (LocalhostRegex.IsMatch(text) || Ipv4Regex.IsMatch(text) || text.StartsWith('['))
        {
            if (Uri.TryCreate("http://" + text, UriKind.Absolute, out var localUri))
                return localUri.AbsoluteUri;
        }

        if (LooksLikeDomain(text) && Uri.TryCreate("https://" + text, UriKind.Absolute, out var webUri))
            return webUri.AbsoluteUri;

        return BuildSearchUrl(searchUrlTemplate ?? SearchEngines.All[0].SearchUrlTemplate, text);
    }

    /// <summary>
    /// Reads a built-in PBrowser address. Accepts pbbrowser://, pbrowser:// and
    /// the :// shorthand, for example ://settings, pbrowser://flags, or
    /// pbbrowser://settings/privacy. Returns false for other input.
    /// </summary>
    public static bool TryParseInternalUrl(string? input, out InternalPage page)
    {
        page = null!;
        var text = (input ?? "").Trim();
        if (text.Length == 0)
            return false;

        var matched = false;
        var rest = "";
        foreach (var scheme in InternalSchemes)
        {
            if (text.StartsWith(scheme, StringComparison.OrdinalIgnoreCase))
            {
                rest = text[scheme.Length..];
                matched = true;
                break;
            }
        }
        if (!matched)
            return false;

        var cut = rest.IndexOfAny(new[] { '?', '#' });
        if (cut >= 0)
            rest = rest[..cut];
        rest = rest.Trim('/');
        if (rest.Length == 0)
            return false;

        var parts = rest.Split('/', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (parts.Length == 0)
            return false;
        var name = parts[0].ToLowerInvariant();
        var extra = parts.Length > 1 ? parts[1] : "";

        switch (name)
        {
            case "newtab":
            case "new-tab":
            case "home":
            case "start":
                page = new InternalPage(InternalPageKind.NewTab, NewTabUrl, "");
                return true;
            case "settings":
            case "options":
            case "preferences":
            {
                var key = NormalizeSettingsSection(extra, out var kind);
                page = kind == InternalPageKind.Flags
                    ? new InternalPage(InternalPageKind.Flags, FlagsUrl, "flags")
                    : new InternalPage(InternalPageKind.Settings,
                        key.Length > 0 ? SettingsUrl + "/" + key : SettingsUrl, key);
                return true;
            }
            case "flags":
            case "experiments":
                page = new InternalPage(InternalPageKind.Flags, FlagsUrl, "flags");
                return true;
            case "history":
                page = new InternalPage(InternalPageKind.Hub, HistoryUrl, "history");
                return true;
            case "downloads":
                page = new InternalPage(InternalPageKind.Hub, DownloadsUrl, "downloads");
                return true;
            case "bookmarks":
                page = new InternalPage(InternalPageKind.Hub, BookmarksUrl, "bookmarks");
                return true;
            case "passwords":
                page = new InternalPage(InternalPageKind.Hub, PasswordsUrl, "passwords");
                return true;
            case "extensions":
            case "addons":
                page = new InternalPage(InternalPageKind.Hub, ExtensionsUrl, "extensions");
                return true;
            default:
                return false;
        }
    }

    /// <summary>The canonical built-in address for a settings category key.</summary>
    public static string GetSettingsUrl(string? section)
    {
        var key = NormalizeSettingsSection(section, out var kind);
        if (kind == InternalPageKind.Flags)
            return FlagsUrl;
        return key.Length > 0 ? SettingsUrl + "/" + key : SettingsUrl;
    }

    /// <summary>Returns the settings category key, or the empty string when unknown.</summary>
    public static string NormalizeSettingsSection(string? section) =>
        NormalizeSettingsSection(section, out _);

    private static string NormalizeSettingsSection(string? section, out InternalPageKind kind)
    {
        kind = InternalPageKind.Settings;
        var key = new string((section ?? "").Trim().ToLowerInvariant().Where(char.IsLetterOrDigit).ToArray());
        switch (key)
        {
            case "": return "";
            case "profile":
            case "profiles": return "profiles";
            case "autofill":
            case "password":
            case "passwords":
            case "autofillandpasswords": return "autofill";
            case "privacy":
            case "security":
            case "privacyandsecurity": return "privacy";
            case "performance": return "performance";
            case "appearance":
            case "theme": return "appearance";
            case "search":
            case "searchengines": return "searchengines";
            case "startup":
            case "onstartup": return "onstartup";
            case "language":
            case "languages": return "languages";
            case "about": return "about";
            case "flags":
            case "experiments":
                kind = InternalPageKind.Flags;
                return "flags";
            default:
                return "";
        }
    }

    private static bool TryCreateExplicitUri(string text, out Uri uri)
    {
        uri = null!;
        var colon = text.IndexOf(':');
        if (colon <= 1)
            return false;

        var scheme = text[..colon];
        if (!scheme.All(c => char.IsLetterOrDigit(c) || c is '+' or '-' or '.'))
            return false;

        if (scheme.Equals("http", StringComparison.OrdinalIgnoreCase) ||
            scheme.Equals("https", StringComparison.OrdinalIgnoreCase))
        {
            if (Uri.TryCreate(text, UriKind.Absolute, out var webUri) &&
                (webUri.Scheme == Uri.UriSchemeHttp || webUri.Scheme == Uri.UriSchemeHttps) &&
                !string.IsNullOrWhiteSpace(webUri.Host))
            {
                uri = webUri;
                return true;
            }
            return false;
        }

        if (scheme.Equals("file", StringComparison.OrdinalIgnoreCase) && Uri.TryCreate(text, UriKind.Absolute, out var fileUri) && fileUri.IsFile)
        {
            uri = fileUri;
            return true;
        }

        return false;
    }

    private static bool LooksLikeDomain(string text)
    {
        var hostPart = text.Split('/', '?', '#')[0];
        if (hostPart.Count(c => c == ':') == 1)
        {
            var colon = hostPart.LastIndexOf(':');
            var port = hostPart[(colon + 1)..];
            if (port.Length == 0 || !port.All(char.IsDigit))
                return false;
            hostPart = hostPart[..colon];
        }

        if (!DomainRegex.IsMatch(hostPart))
            return false;

        var tld = hostPart[(hostPart.LastIndexOf('.') + 1)..];
        return tld.Length >= 2 &&
               (tld.All(char.IsLetter) || tld.StartsWith("xn--", StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// Normalises an HTTP(S) URL. If the scheme is missing, https:// is added.
    /// </summary>
    public static bool TryNormalizeSiteUrl(string? input, out string normalized)
    {
        normalized = "";
        var text = (input ?? "").Trim();
        if (text.Length == 0)
            return false;

        if (!text.Contains("://", StringComparison.Ordinal))
            text = "https://" + text;

        if (!Uri.TryCreate(text, UriKind.Absolute, out var uri))
            return false;

        if (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps)
            return false;

        if (string.IsNullOrWhiteSpace(uri.Host))
            return false;

        normalized = uri.AbsoluteUri;
        return true;
    }

    public static bool IsHttpUrl(string? url)
    {
        return Uri.TryCreate(url, UriKind.Absolute, out var uri) &&
               (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps);
    }

    public static string CanonicalizeHttpUrl(string url)
    {
        if (!IsHttpUrl(url))
            return url.Trim();

        var uri = new Uri(url);
        // Fragments are client-side only and should not split history entries.
        var builder = new UriBuilder(uri) { Fragment = "" };
        return builder.Uri.AbsoluteUri;
    }

    public static string NormalizeForCompare(string? url)
    {
        var text = (url ?? "").Trim();
        if (Uri.TryCreate(text, UriKind.Absolute, out var uri))
        {
            var authority = uri.IsDefaultPort ? uri.Host.ToLowerInvariant() : $"{uri.Host.ToLowerInvariant()}:{uri.Port}";
            return $"{uri.Scheme.ToLowerInvariant()}://{authority}{uri.PathAndQuery.TrimEnd('/')}";
        }
        return text.TrimEnd('/').ToLowerInvariant();
    }

    public static string GetHost(string? url)
    {
        if (Uri.TryCreate(url, UriKind.Absolute, out var uri) && !string.IsNullOrWhiteSpace(uri.Host))
            return uri.Host.ToLowerInvariant().TrimEnd('.');
        return "";
    }

    public static string GetSiteKey(string? url)
    {
        var host = GetHost(url);
        return host.StartsWith("www.", StringComparison.Ordinal) && host.Length > 4 ? host[4..] : host;
    }

    public static string GetDisplayHost(string? url)
    {
        var key = GetSiteKey(url);
        return key.Length > 0 ? key : (url ?? "");
    }

    public static string GetOrigin(string url)
    {
        if (Uri.TryCreate(url, UriKind.Absolute, out var uri) &&
            (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps))
        {
            return uri.GetLeftPart(UriPartial.Authority);
        }
        return url;
    }

    /// <summary>
    /// True when the host of requestUrl is the saved host, or a subdomain of it.
    /// Saved hosts match subdomains; a saved host never matches a parent domain.
    /// </summary>
    public static bool HostMatches(string requestUrl, string savedUrl)
    {
        var requestHost = GetHost(requestUrl);
        var savedHost = GetHost(savedUrl);
        if (requestHost.Length == 0 || savedHost.Length == 0)
            return false;

        if (requestHost.Equals(savedHost, StringComparison.OrdinalIgnoreCase))
            return true;

        // Do not let an IP address match through the subdomain rule.
        if (System.Net.IPAddress.TryParse(requestHost, out _) || System.Net.IPAddress.TryParse(savedHost, out _))
            return false;

        return requestHost.EndsWith("." + savedHost, StringComparison.OrdinalIgnoreCase);
    }

    public static string GetInitial(string? title, string? url = null)
    {
        var source = !string.IsNullOrWhiteSpace(title) && title != "New tab"
            ? title.Trim()
            : GetSiteKey(url);

        if (source.StartsWith("www.", StringComparison.OrdinalIgnoreCase))
            source = source[4..];

        foreach (var ch in source)
        {
            if (char.IsLetterOrDigit(ch))
                return char.ToUpperInvariant(ch).ToString();
        }
        return "?";
    }
}
