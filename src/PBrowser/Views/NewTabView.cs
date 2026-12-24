using System.Globalization;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using PBrowser.Core.Models;
using PBrowser.Core.Services;
using PBrowser.Ui;
using Windows.System;
using Windows.UI;

namespace PBrowser.Views;

/// <summary>
/// The native WinUI new-tab page. It sits directly on the Mica backdrop unless
/// the user turns on a wallpaper. The visual tree is built once; Refresh only
/// updates the dynamic parts, so typing in the search box keeps focus and the
/// text that was already typed. Sections (quick links, recent history, weather,
/// news) can be turned off from the Customize dialog.
/// </summary>
public sealed class NewTabView : UserControl
{
    private const double MaxPanelWidth = 760;
    private const int NewsCount = 5;

    private readonly AppServices _services;
    private readonly Grid _root = new();
    private readonly Grid _center = new();
    private readonly StackPanel _panel = new();
    private readonly StackPanel _greeting = new() { Spacing = 6 };
    private readonly Border _privatePill;
    private readonly TextBlock _greetingTitle;
    private readonly TextBlock _greetingSubtitle;
    private readonly TextBox _searchBox;
    private readonly Border _searchBorder;
    private readonly StackPanel _quickBlock = new() { Spacing = 8 };
    private readonly Grid _quickGrid = new() { ColumnSpacing = 12, RowSpacing = 12 };
    private readonly TextBlock _quickTitle;
    private readonly HyperlinkButton _manageBookmarks;
    private readonly StackPanel _recentBlock = new() { Spacing = 8 };
    private readonly StackPanel _recentList = new() { Spacing = 2 };
    private readonly Grid _privateNote = new() { ColumnSpacing = 8, Margin = new Thickness(2, 4, 2, 0) };

    // Wallpaper
    private readonly Image _wallpaper = new()
    {
        Stretch = Stretch.UniformToFill,
        HorizontalAlignment = HorizontalAlignment.Stretch,
        VerticalAlignment = VerticalAlignment.Stretch,
        IsHitTestVisible = false,
        Visibility = Visibility.Collapsed
    };
    private readonly Border _wallpaperScrim = new()
    {
        IsHitTestVisible = false,
        Visibility = Visibility.Collapsed
    };
    private readonly Button _customizeButton;

    // Weather (a small widget in the top-left corner of the page)
    private readonly StackPanel _weatherBlock = new() { Spacing = 6 };
    private readonly Border _weatherMessageCard;
    private readonly Border _weatherContentCard;
    private readonly TextBlock _weatherMessage;
    private readonly Grid _weatherContent;
    private readonly FontIcon _weatherGlyph;
    private readonly TextBlock _weatherTemp;
    private readonly TextBlock _weatherDesc;
    private readonly TextBlock _weatherMeta;

    // News
    private readonly StackPanel _newsBlock = new() { Spacing = 8 };
    private readonly TextBlock _newsStatus;
    private readonly StackPanel _newsList = new() { Orientation = Orientation.Horizontal, Spacing = 12 };

    private List<(string Title, string Url)> _quickLinks = new();
    private int _linkColumns = 4;
    private int _quickLimit = 8;
    private bool _isPrivate;
    private string _wallpaperPath = "";
    private string? _quickSignature;
    private string? _recentSignature;
    private string? _newsSignature;
    private bool? _wallpaperScrimDark;

    private bool _weatherLoaded;
    private string _weatherCacheKey = "";
    private string _weatherLoadingKey = "";
    private DateTimeOffset _weatherCacheAt;
    private WeatherReport? _weatherCacheReport;

    private IReadOnlyList<NewsItem> _newsCache = Array.Empty<NewsItem>();
    private DateTimeOffset _newsCacheAt;
    private bool _newsLoading;

    private static readonly (string Title, string Url)[] SuggestedSites =
    {
        ("Bing", "https://www.bing.com/"),
        ("GitHub", "https://github.com/"),
        ("Wikipedia", "https://www.wikipedia.org/"),
        ("YouTube", "https://www.youtube.com/"),
        ("Outlook", "https://outlook.live.com/"),
        ("Reddit", "https://www.reddit.com/"),
        ("Stack Overflow", "https://stackoverflow.com/"),
        ("Microsoft Learn", "https://learn.microsoft.com/")
    };

    public NewTabView(AppServices services)
    {
        _services = services;
        HorizontalAlignment = HorizontalAlignment.Stretch;
        VerticalAlignment = VerticalAlignment.Stretch;
        IsTabStop = false;

        _root.Background = Palette.NtpBackground;
        _center.HorizontalAlignment = HorizontalAlignment.Stretch;
        _center.VerticalAlignment = VerticalAlignment.Stretch;
        _panel.HorizontalAlignment = HorizontalAlignment.Center;
        _panel.VerticalAlignment = VerticalAlignment.Center;
        _panel.Width = 720;
        _panel.Margin = new Thickness(0, 28, 0, 24);
        _panel.Spacing = 20;

        // Greeting
        _privatePill = Fluent.Pill("InPrivate", Palette.CardBackgroundStrong, Palette.TextPrimary);
        _privatePill.HorizontalAlignment = HorizontalAlignment.Left;
        _privatePill.Visibility = Visibility.Collapsed;
        _greetingTitle = Fluent.Text("", 32, FontWeights.SemiBold, wrap: true);
        _greetingSubtitle = Fluent.Text("", 14, null, Palette.TextSecondary, wrap: true);
        _greeting.Children.Add(_privatePill);
        _greeting.Children.Add(_greetingTitle);
        _greeting.Children.Add(_greetingSubtitle);
        _panel.Children.Add(_greeting);

        // Search / address field
        var searchGrid = new Grid();
        searchGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        searchGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var searchIcon = Fluent.Icon("\uE721", 17, Palette.TextSecondary);
        searchIcon.Margin = new Thickness(16, 0, 10, 0);
        Grid.SetColumn(searchIcon, 0);
        searchGrid.Children.Add(searchIcon);

        _searchBox = new TextBox
        {
            PlaceholderText = "Search the web or enter an address",
            Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
            BorderThickness = new Thickness(0),
            Foreground = Palette.TextPrimary,
            FontSize = 15,
            Padding = new Thickness(0),
            MinHeight = 0,
            Height = 42,
            VerticalAlignment = VerticalAlignment.Center,
            VerticalContentAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 14, 0)
        };
        Fluent.CenterTextBoxText(_searchBox);
        var transparentBrush = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
        foreach (var key in new[] { "TextControlBackground", "TextControlBackgroundPointerOver", "TextControlBackgroundFocused", "TextControlBackgroundDisabled", "TextControlBorderBrush", "TextControlBorderBrushPointerOver", "TextControlBorderBrushFocused", "TextControlBorderBrushDisabled" })
            _searchBox.Resources[key] = transparentBrush;
        Grid.SetColumn(_searchBox, 1);
        _searchBox.KeyDown += (_, e) =>
        {
            if (e.Key == VirtualKey.Enter)
            {
                var text = _searchBox.Text.Trim();
                if (text.Length > 0)
                {
                    _searchBox.Text = "";
                    NavigateRequested?.Invoke(text);
                    e.Handled = true;
                }
            }
        };
        searchGrid.Children.Add(_searchBox);

        _searchBorder = new Border
        {
            Height = 50,
            CornerRadius = new CornerRadius(25),
            Background = Palette.InputFill,
            BorderBrush = Palette.CardStroke,
            BorderThickness = new Thickness(1),
            Child = searchGrid,
            Margin = new Thickness(0, 4, 0, 0)
        };
        _searchBox.GotFocus += (_, _) => _searchBorder.BorderBrush = Palette.Accent;
        _searchBox.LostFocus += (_, _) => _searchBorder.BorderBrush = Palette.CardStroke;
        // Clicking the icon or padding of the pill also focuses the search box.
        _searchBorder.Tapped += (_, _) =>
        {
            if (_searchBox.FocusState == FocusState.Unfocused)
                _searchBox.Focus(FocusState.Programmatic);
        };
        _panel.Children.Add(_searchBorder);

        // Weather widget: a small card in the top-left corner of the page.
        _weatherMessage = Fluent.Caption("", wrap: true);
        _weatherMessageCard = Fluent.Card(_weatherMessage, padding: 10, radius: 10);
        _weatherMessageCard.MaxWidth = 230;
        _weatherBlock.Children.Add(_weatherMessageCard);
        _weatherGlyph = Fluent.Icon("\uE753", 20, Palette.AccentText);
        _weatherGlyph.VerticalAlignment = VerticalAlignment.Center;
        _weatherTemp = Fluent.Text("", 18, FontWeights.SemiBold, Palette.TextPrimary);
        _weatherTemp.VerticalAlignment = VerticalAlignment.Center;
        _weatherDesc = Fluent.Text("", 12, FontWeights.SemiBold, Palette.TextPrimary);
        _weatherMeta = Fluent.Text("", 11, null, Palette.TextSecondary, ellipsis: true);
        var weatherText = new StackPanel { Spacing = 0, VerticalAlignment = VerticalAlignment.Center };
        weatherText.Children.Add(_weatherDesc);
        weatherText.Children.Add(_weatherMeta);
        _weatherContent = new Grid { ColumnSpacing = 8 };
        _weatherContent.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        _weatherContent.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        _weatherContent.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        Grid.SetColumn(_weatherGlyph, 0);
        _weatherContent.Children.Add(_weatherGlyph);
        Grid.SetColumn(_weatherTemp, 1);
        _weatherContent.Children.Add(_weatherTemp);
        Grid.SetColumn(weatherText, 2);
        _weatherContent.Children.Add(weatherText);
        _weatherContentCard = Fluent.Card(_weatherContent, padding: 10, radius: 10);
        _weatherContentCard.MaxWidth = 230;
        _weatherContentCard.Visibility = Visibility.Collapsed;
        _weatherBlock.Children.Add(_weatherContentCard);
        _weatherBlock.HorizontalAlignment = HorizontalAlignment.Left;
        _weatherBlock.VerticalAlignment = VerticalAlignment.Top;
        _weatherBlock.Margin = new Thickness(16, 12, 0, 0);
        _weatherBlock.MaxWidth = 240;
        _weatherBlock.Visibility = Visibility.Collapsed;

        // Quick links
        var quickHeader = new Grid();
        quickHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        quickHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        _quickTitle = Fluent.Strong("Quick links", 14);
        quickHeader.Children.Add(_quickTitle);
        _manageBookmarks = new HyperlinkButton
        {
            Content = "Manage bookmarks",
            FontSize = 12,
            Padding = new Thickness(8, 0, 0, 0),
            Foreground = Palette.AccentText,
            VerticalAlignment = VerticalAlignment.Center
        };
        _manageBookmarks.Click += (_, _) => OpenHubRequested?.Invoke(HubSection.Bookmarks);
        Grid.SetColumn(_manageBookmarks, 1);
        quickHeader.Children.Add(_manageBookmarks);
        _quickBlock.Children.Add(quickHeader);
        _quickBlock.Children.Add(_quickGrid);
        _panel.Children.Add(_quickBlock);

        // Recent history (never shown in InPrivate)
        var recentHeader = new Grid();
        recentHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        recentHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        recentHeader.Children.Add(Fluent.Strong("Recent history", 14));
        var seeAll = new HyperlinkButton
        {
            Content = "See all",
            FontSize = 12,
            Padding = new Thickness(8, 0, 0, 0),
            Foreground = Palette.AccentText,
            VerticalAlignment = VerticalAlignment.Center
        };
        seeAll.Click += (_, _) => OpenHubRequested?.Invoke(HubSection.History);
        Grid.SetColumn(seeAll, 1);
        recentHeader.Children.Add(seeAll);
        _recentBlock.Children.Add(recentHeader);
        _recentBlock.Children.Add(Fluent.Card(_recentList, padding: 6));
        _panel.Children.Add(_recentBlock);

        // News section
        var newsHeader = new Grid();
        newsHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        newsHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        newsHeader.Children.Add(Fluent.Strong("Top stories", 14));
        var newsHint = Fluent.Caption("BBC News");
        newsHint.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(newsHint, 1);
        newsHeader.Children.Add(newsHint);
        _newsBlock.Children.Add(newsHeader);
        _newsStatus = Fluent.Caption("Loading news…");
        _newsList.Visibility = Visibility.Collapsed;
        var newsScroll = new ScrollViewer
        {
            HorizontalScrollBarVisibility = ScrollBarVisibility.Hidden,
            VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
            HorizontalScrollMode = ScrollMode.Auto,
            VerticalScrollMode = ScrollMode.Disabled,
            Content = _newsList
        };
        _newsBlock.Children.Add(Fluent.Card(new StackPanel { Children = { _newsStatus, newsScroll } }, padding: 6));
        _newsBlock.Visibility = Visibility.Collapsed;
        _panel.Children.Add(_newsBlock);

        // InPrivate note
        var noteIcon = Fluent.Icon("\uE727", 14, Palette.TextSecondary);
        noteIcon.VerticalAlignment = VerticalAlignment.Top;
        noteIcon.Margin = new Thickness(0, 2, 0, 0);
        _privateNote.Children.Add(noteIcon);
        var noteText = Fluent.Caption("History, cookies, and site data from this window are not kept after you close it.", wrap: true);
        Grid.SetColumn(noteText, 1);
        _privateNote.Children.Add(noteText);
        _privateNote.Visibility = Visibility.Collapsed;
        _panel.Children.Add(_privateNote);

        _center.Children.Add(_panel);
        var scroll = new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            VerticalScrollMode = ScrollMode.Auto,
            HorizontalScrollMode = ScrollMode.Disabled,
            Content = _center
        };

        // Customize button in the top right corner of the page.
        _customizeButton = Fluent.IconButton(
            "\uE713",
            "Customize new tab page",
            (_, _) => CustomizeRequested?.Invoke(),
            16,
            34,
            34,
            8,
            Palette.CardBackgroundStrong,
            Palette.TextPrimary);
        _customizeButton.HorizontalAlignment = HorizontalAlignment.Right;
        _customizeButton.VerticalAlignment = VerticalAlignment.Top;
        _customizeButton.Margin = new Thickness(0, 12, 16, 0);

        _root.Children.Add(_wallpaper);
        _root.Children.Add(_wallpaperScrim);
        _root.Children.Add(scroll);
        _root.Children.Add(_weatherBlock);
        _root.Children.Add(_customizeButton);
        Content = _root;

        _root.SizeChanged += (_, e) => UpdateResponsive(e.NewSize.Width, e.NewSize.Height);
        _root.Loaded += (_, _) => UpdateResponsive(_root.ActualWidth, _root.ActualHeight);

        Refresh(false);
    }

    public event Action<string>? NavigateRequested;
    public event Action<string>? OpenInNewTabRequested;
    public event Action<HubSection>? OpenHubRequested;
    public event Action? CustomizeRequested;

    /// <summary>
    /// Updates the wallpaper, greeting, sections, and the section content. The
    /// search box is never rebuilt, so focus and typed text survive the refresh.
    /// </summary>
    public void Refresh(bool isPrivate)
    {
        _isPrivate = isPrivate;
        var settings = _services.Settings.Current;

        _root.Background = isPrivate ? Palette.PrivateBackground : Palette.NtpBackground;
        UpdateWallpaper(isPrivate);
        _customizeButton.Visibility = isPrivate ? Visibility.Collapsed : Visibility.Visible;

        _privatePill.Visibility = isPrivate ? Visibility.Visible : Visibility.Collapsed;
        _privateNote.Visibility = isPrivate ? Visibility.Visible : Visibility.Collapsed;
        if (isPrivate)
        {
            _greetingTitle.Text = "InPrivate browsing";
            _greetingSubtitle.Text = "This window keeps its cookies and history separate.";
        }
        else
        {
            var hour = DateTime.Now.Hour;
            _greetingTitle.Text = hour < 12 ? "Good morning" : hour < 18 ? "Good afternoon" : "Good evening";
            _greetingSubtitle.Text = "Search the web, open a favorite, or pick up where you left off.";
        }

        _quickTitle.Text = isPrivate ? "Suggested sites" : "Quick links";
        _manageBookmarks.Visibility = isPrivate ? Visibility.Collapsed : Visibility.Visible;
        _quickLimit = settings.NewTabQuickLinksLayout == BrowserSettings.QuickLinksOneRow ? 4 : 8;
        _quickLinks = BuildQuickLinks(isPrivate);
        RenderQuickLinks();
        RenderRecent(isPrivate);
        UpdateWeather(isPrivate);
        UpdateNews(isPrivate);
    }

    public void FocusSearch()
    {
        _searchBox.Focus(FocusState.Programmatic);
    }

    // ------------------------------------------------------------------
    // Wallpaper
    // ------------------------------------------------------------------

    private void UpdateWallpaper(bool isPrivate)
    {
        var settings = _services.Settings.Current;
        var path = settings.NewTabWallpaperPath ?? "";
        var show = !isPrivate && settings.NewTabWallpaperEnabled && !string.IsNullOrWhiteSpace(path) && File.Exists(path);
        if (!show)
        {
            if (_wallpaper.Visibility != Visibility.Collapsed)
                _wallpaper.Visibility = Visibility.Collapsed;
            if (_wallpaperScrim.Visibility != Visibility.Collapsed)
                _wallpaperScrim.Visibility = Visibility.Collapsed;
            if (_wallpaper.Source is not null)
            {
                _wallpaper.Source = null;
                _wallpaperPath = "";
            }
            return;
        }

        if (!string.Equals(_wallpaperPath, path, StringComparison.OrdinalIgnoreCase) || _wallpaper.Source is null)
        {
            try
            {
                _wallpaper.Source = new BitmapImage(new Uri(Path.GetFullPath(path)));
                _wallpaperPath = path;
            }
            catch
            {
                _wallpaper.Visibility = Visibility.Collapsed;
                _wallpaperScrim.Visibility = Visibility.Collapsed;
                return;
            }
        }

        if (_wallpaper.Visibility != Visibility.Visible)
            _wallpaper.Visibility = Visibility.Visible;
        if (_wallpaperScrim.Visibility != Visibility.Visible)
            _wallpaperScrim.Visibility = Visibility.Visible;
        // A theme-aware scrim keeps the text and cards readable on every image.
        if (_wallpaperScrimDark != Palette.IsDark)
        {
            _wallpaperScrimDark = Palette.IsDark;
            _wallpaperScrim.Background = new SolidColorBrush(Palette.IsDark
                ? Color.FromArgb(148, 0, 0, 0)
                : Color.FromArgb(176, 255, 255, 255));
        }
    }

    // ------------------------------------------------------------------
    // Weather
    // ------------------------------------------------------------------

    private string CurrentWeatherKey()
    {
        var settings = _services.Settings.Current;
        if (settings.NewTabWeatherLatitude is not double latitude || settings.NewTabWeatherLongitude is not double longitude)
            return "";
        return latitude.ToString("0.###", CultureInfo.InvariantCulture) + "," + longitude.ToString("0.###", CultureInfo.InvariantCulture);
    }

    private void UpdateWeather(bool isPrivate)
    {
        var settings = _services.Settings.Current;
        if (isPrivate || !settings.NewTabShowWeather)
        {
            if (_weatherBlock.Visibility != Visibility.Collapsed)
                _weatherBlock.Visibility = Visibility.Collapsed;
            return;
        }

        if (_weatherBlock.Visibility != Visibility.Visible)
            _weatherBlock.Visibility = Visibility.Visible;
        var key = CurrentWeatherKey();
        if (key.Length == 0)
        {
            ShowWeatherMessage(string.IsNullOrWhiteSpace(settings.NewTabWeatherCity)
                ? "Choose Customize and enter a city to show the weather."
                : $"Weather for {settings.NewTabWeatherCity} is not available. Choose Customize and check the city name.");
            return;
        }

        var city = string.IsNullOrWhiteSpace(settings.NewTabWeatherCity) ? "Weather" : settings.NewTabWeatherCity;
        if (_weatherLoaded && _weatherCacheKey == key && DateTimeOffset.UtcNow - _weatherCacheAt < TimeSpan.FromMinutes(30))
        {
            RenderWeather(_weatherCacheReport, city);
            return;
        }
        if (_weatherLoadingKey == key)
            return;

        _weatherLoadingKey = key;
        ShowWeatherMessage("Loading weather…");
        var place = new WeatherPlace(city, "", settings.NewTabWeatherLatitude!.Value, settings.NewTabWeatherLongitude!.Value);
        _ = LoadWeatherAsync(place, key, city);
    }

    private async Task LoadWeatherAsync(WeatherPlace place, string key, string city)
    {
        WeatherReport? report = null;
        try
        {
            report = await _services.Weather.GetWeatherAsync(place);
        }
        catch { }

        if (_weatherLoadingKey != key || !string.Equals(CurrentWeatherKey(), key, StringComparison.Ordinal))
        {
            if (_weatherLoadingKey == key)
                _weatherLoadingKey = "";
            return;
        }

        _weatherLoadingKey = "";
        _weatherCacheKey = key;
        _weatherCacheAt = DateTimeOffset.UtcNow;
        _weatherCacheReport = report;
        _weatherLoaded = true;

        if (_isPrivate || !_services.Settings.Current.NewTabShowWeather)
            return;
        if (report is null)
        {
            ShowWeatherMessage("Weather is not available right now.");
            return;
        }
        RenderWeather(report, city);
    }

    private void ShowWeatherMessage(string message)
    {
        _weatherMessage.Text = message;
        _weatherMessageCard.Visibility = Visibility.Visible;
        _weatherContentCard.Visibility = Visibility.Collapsed;
    }

    private void RenderWeather(WeatherReport? report, string city)
    {
        if (report is null)
        {
            ShowWeatherMessage("Weather is not available right now.");
            return;
        }
        var fahrenheit = _services.Settings.Current.NewTabWeatherFahrenheit;
        var unit = fahrenheit ? "°F" : "°C";
        var temp = fahrenheit ? report.TemperatureC * 9.0 / 5.0 + 32.0 : report.TemperatureC;
        var high = fahrenheit ? report.HighC * 9.0 / 5.0 + 32.0 : report.HighC;
        var low = fahrenheit ? report.LowC * 9.0 / 5.0 + 32.0 : report.LowC;
        _weatherGlyph.Glyph = report.Glyph;
        _weatherTemp.Text = string.Format(CultureInfo.InvariantCulture, "{0:0}{1}", temp, unit);
        _weatherDesc.Text = report.Description;
        _weatherMeta.Text = string.Format(
            CultureInfo.InvariantCulture,
            "{0} • H {1:0}{2} L {3:0}{2}",
            city,
            high,
            unit,
            low);
        ToolTipService.SetToolTip(_weatherContentCard, string.Format(
            CultureInfo.InvariantCulture,
            "{0}: {1} • High {2:0}° Low {3:0}° • Wind {4:0} km/h",
            city,
            report.Description,
            report.HighC,
            report.LowC,
            report.WindKmh));
        _weatherMessageCard.Visibility = Visibility.Collapsed;
        _weatherContentCard.Visibility = Visibility.Visible;
    }

    // ------------------------------------------------------------------
    // News
    // ------------------------------------------------------------------

    private void UpdateNews(bool isPrivate)
    {
        var settings = _services.Settings.Current;
        if (isPrivate || !settings.NewTabShowNews)
        {
            if (_newsBlock.Visibility != Visibility.Collapsed)
                _newsBlock.Visibility = Visibility.Collapsed;
            return;
        }

        if (_newsBlock.Visibility != Visibility.Visible)
            _newsBlock.Visibility = Visibility.Visible;
        if (_newsCache.Count > 0 && DateTimeOffset.UtcNow - _newsCacheAt < TimeSpan.FromMinutes(15))
        {
            RenderNews(_newsCache);
            return;
        }
        if (_newsLoading)
            return;

        _newsLoading = true;
        _newsStatus.Text = "Loading news…";
        _newsStatus.Visibility = Visibility.Visible;
        _newsList.Visibility = Visibility.Collapsed;
        _ = LoadNewsAsync();
    }

    private async Task LoadNewsAsync()
    {
        IReadOnlyList<NewsItem> items = Array.Empty<NewsItem>();
        try
        {
            items = await _services.News.GetHeadlinesAsync(NewsCount, _services.Settings.Current.NewTabNewsFeeds);
        }
        catch { }

        _newsLoading = false;
        _newsCache = items;
        _newsCacheAt = DateTimeOffset.UtcNow;

        if (_isPrivate || !_services.Settings.Current.NewTabShowNews)
            return;
        if (items.Count == 0)
        {
            _newsStatus.Text = "News is not available right now.";
            _newsStatus.Visibility = Visibility.Visible;
            _newsList.Visibility = Visibility.Collapsed;
            return;
        }
        RenderNews(items);
    }

    private void RenderNews(IReadOnlyList<NewsItem> items)
    {
        var signature = string.Join("\u001e", items.Select(i =>
            i.Title + "\u001f" + i.Link + "\u001f" + i.ImageUrl + "\u001f" + i.Source + "\u001f" + i.PublishedAt?.UtcDateTime.Ticks));
        if (string.Equals(signature, _newsSignature, StringComparison.Ordinal))
        {
            if (_newsStatus.Visibility != Visibility.Collapsed)
                _newsStatus.Visibility = Visibility.Collapsed;
            if (_newsList.Visibility != Visibility.Visible)
                _newsList.Visibility = Visibility.Visible;
            return;
        }
        _newsSignature = signature;
        _newsList.Children.Clear();
        foreach (var item in items)
        {
            var cardContent = new StackPanel { Spacing = 6, Width = 220 };

            if (!string.IsNullOrWhiteSpace(item.ImageUrl))
            {
                var image = new Image
                {
                    Width = 220,
                    Height = 120,
                    Stretch = Stretch.UniformToFill,
                    HorizontalAlignment = HorizontalAlignment.Stretch
                };
                try { image.Source = new BitmapImage(new Uri(item.ImageUrl)); } catch { }
                var imageBorder = new Border
                {
                    Width = 220,
                    Height = 120,
                    CornerRadius = new CornerRadius(6),
                    Child = image,
                    Clip = new RectangleGeometry { Rect = new Windows.Foundation.Rect(0, 0, 220, 120) }
                };
                cardContent.Children.Add(imageBorder);
            }

            cardContent.Children.Add(Fluent.Text(item.Title, 13, FontWeights.SemiBold, Palette.TextPrimary, wrap: true));
            var meta = string.IsNullOrWhiteSpace(item.Source) ? "" : item.Source;
            if (item.PublishedAt is DateTimeOffset published)
            {
                var age = Fluent.FormatRelativeTime(published);
                meta = meta.Length == 0 ? age : $"{meta} • {age}";
            }
            if (meta.Length > 0)
                cardContent.Children.Add(Fluent.Caption(meta));

            var card = Fluent.Card(cardContent, padding: 8, radius: 8);
            card.Width = 236;
            var link = item.Link;
            card.Tapped += (_, _) => OpenInNewTabRequested?.Invoke(link);
            _newsList.Children.Add(card);
        }
        _newsStatus.Visibility = Visibility.Collapsed;
        _newsList.Visibility = Visibility.Visible;
    }

    // ------------------------------------------------------------------
    // Responsive layout
    // ------------------------------------------------------------------

    private void UpdateResponsive(double width, double height)
    {
        if (double.IsNaN(width) || width <= 0)
            return;

        var margin = width < 560 ? 16 : 24;
        var panelWidth = Math.Clamp(width - 2 * margin, 240, MaxPanelWidth);
        if (Math.Abs(_panel.Width - panelWidth) > 0.5)
            _panel.Width = panelWidth;

        // The panel is centered vertically in the visible viewport and scrolls
        // normally when the window is too short for all of the content.
        _center.MinHeight = Math.Max(0, height);

        var columns = panelWidth >= 640 ? 4 : panelWidth >= 400 ? 2 : 1;
        if (columns != _linkColumns)
        {
            _linkColumns = columns;
            RenderQuickLinks();
        }

        var titleSize = panelWidth < 420 ? 26 : 32;
        if (Math.Abs(_greetingTitle.FontSize - titleSize) > 0.1)
            _greetingTitle.FontSize = titleSize;
    }

    private List<(string Title, string Url)> BuildQuickLinks(bool isPrivate)
    {
        var links = new List<(string Title, string Url)>();
        var limit = Math.Clamp(_quickLimit, 1, BrowserSettings.MaxQuickLinks);

        // Links chosen in the Customize dialog replace the automatic links.
        if (!isPrivate)
        {
            foreach (var link in _services.Settings.Current.NewTabQuickLinks)
            {
                if (links.Count >= limit)
                    break;
                if (link is null || string.IsNullOrWhiteSpace(link.Url))
                    continue;
                if (links.Any(l => UrlHelper.NormalizeForCompare(l.Url) == UrlHelper.NormalizeForCompare(link.Url)))
                    continue;
                var title = string.IsNullOrWhiteSpace(link.Title) ? UrlHelper.GetDisplayHost(link.Url) : link.Title;
                links.Add((title, link.Url));
            }
            if (links.Count > 0)
                return links;
        }

        if (!isPrivate)
        {
            foreach (var bookmark in _services.Bookmarks.Items)
            {
                if (links.Count >= limit)
                    break;
                links.Add((bookmark.Title, bookmark.Url));
            }

            if (links.Count < limit)
            {
                var topSites = _services.History.TopSites(limit, DateTimeOffset.Now.AddDays(-30));
                foreach (var site in topSites)
                {
                    if (links.Count >= limit)
                        break;
                    if (links.Any(l => UrlHelper.NormalizeForCompare(l.Url) == UrlHelper.NormalizeForCompare(site.Url)))
                        continue;
                    var title = string.IsNullOrWhiteSpace(site.Title) ? UrlHelper.GetDisplayHost(site.Url) : site.Title;
                    links.Add((title, site.Url));
                }
            }
        }

        foreach (var suggestion in SuggestedSites)
        {
            if (links.Count >= limit)
                break;
            // Skip a suggestion if the same site is already present.
            if (links.Any(l => UrlHelper.GetSiteKey(l.Url) == UrlHelper.GetSiteKey(suggestion.Url)))
                continue;
            links.Add(suggestion);
        }

        return links;
    }

    private void RenderQuickLinks()
    {
        var show = _services.Settings.Current.NewTabShowQuickLinks;
        var signature = (show ? "1" : "0") + "|" + _linkColumns + "|" + _quickLimit + "|" + (_isPrivate ? "1" : "0") + "|" +
            string.Join("\u001e", _quickLinks.Select(l => l.Title + "\u001f" + l.Url));
        if (string.Equals(signature, _quickSignature, StringComparison.Ordinal))
        {
            if (!show && _quickBlock.Visibility != Visibility.Collapsed)
                _quickBlock.Visibility = Visibility.Collapsed;
            return;
        }
        _quickSignature = signature;
        _quickGrid.Children.Clear();
        _quickGrid.ColumnDefinitions.Clear();
        _quickGrid.RowDefinitions.Clear();

        if (!show)
        {
            _quickBlock.Visibility = Visibility.Collapsed;
            return;
        }

        var columns = Math.Max(1, _linkColumns);
        for (var c = 0; c < columns; c++)
            _quickGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var count = Math.Min(_quickLimit, _quickLinks.Count);
        var rows = (int)Math.Ceiling(count / (double)columns);
        for (var r = 0; r < rows; r++)
            _quickGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        for (var i = 0; i < count; i++)
        {
            var link = _quickLinks[i];
            var tile = CreateLinkTile(link.Title, link.Url);
            Grid.SetRow(tile, i / columns);
            Grid.SetColumn(tile, i % columns);
            _quickGrid.Children.Add(tile);
        }

        _quickBlock.Visibility = count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void RenderRecent(bool isPrivate)
    {
        if (isPrivate || !_services.Settings.Current.NewTabShowRecent)
        {
            if (_recentSignature != "0")
            {
                _recentSignature = "0";
                _recentList.Children.Clear();
            }
            if (_recentBlock.Visibility != Visibility.Collapsed)
                _recentBlock.Visibility = Visibility.Collapsed;
            return;
        }

        var recent = _services.History.Recent(4);
        var signature = "1|" + string.Join("\u001e",
            recent.Select(r => r.Id + "\u001f" + r.Title + "\u001f" + r.Url + "\u001f" + r.VisitedAt.UtcDateTime.Ticks));
        if (string.Equals(signature, _recentSignature, StringComparison.Ordinal))
        {
            var visibility = recent.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
            if (_recentBlock.Visibility != visibility)
                _recentBlock.Visibility = visibility;
            return;
        }
        _recentSignature = signature;
        _recentList.Children.Clear();
        if (recent.Count == 0)
        {
            _recentBlock.Visibility = Visibility.Collapsed;
            return;
        }

        _recentBlock.Visibility = Visibility.Visible;
        for (var i = 0; i < recent.Count; i++)
        {
            var item = recent[i];
            var row = CreateRecentRow(item.Title, item.Url, Fluent.FormatRelativeTime(item.VisitedAt), item.Url);
            _recentList.Children.Add(row);
            if (i < recent.Count - 1)
                _recentList.Children.Add(Fluent.Divider(marginTop: 0, marginBottom: 0));
        }
    }

    // ------------------------------------------------------------------
    // Tiles and rows
    // ------------------------------------------------------------------

    private Button CreateLinkTile(string title, string url)
    {
        var content = new Grid { ColumnSpacing = 10 };
        content.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        content.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var icon = new FaviconView(34);
        icon.SetSite(title, url);
        Grid.SetColumn(icon, 0);
        content.Children.Add(icon);

        var text = new StackPanel { Spacing = 1, VerticalAlignment = VerticalAlignment.Center };
        text.Children.Add(Fluent.Strong(title, 13, ellipsis: true));
        text.Children.Add(Fluent.Text(UrlHelper.GetDisplayHost(url), 11, null, Palette.TextSecondary, ellipsis: true));
        Grid.SetColumn(text, 1);
        content.Children.Add(text);

        var button = new Button
        {
            Content = content,
            Background = Palette.CardBackground,
            BorderBrush = Palette.CardStroke,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(12, 10, 12, 10),
            MinWidth = 0,
            MinHeight = 64,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            VerticalContentAlignment = VerticalAlignment.Center
        };
        ToolTipService.SetToolTip(button, url);
        button.Click += (_, _) => NavigateRequested?.Invoke(url);
        return button;
    }

    private Button CreateRecentRow(string title, string url, string timeText, string navigateUrl, string? trailingNote = null)
    {
        var content = new Grid { ColumnSpacing = 10 };
        content.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        content.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        content.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var icon = new FaviconView(28);
        icon.SetSite(title, url);
        Grid.SetColumn(icon, 0);
        content.Children.Add(icon);

        var text = new StackPanel { Spacing = 1, VerticalAlignment = VerticalAlignment.Center };
        text.Children.Add(Fluent.Text(title, 13, FontWeights.Normal, Palette.TextPrimary, ellipsis: true));
        text.Children.Add(Fluent.Caption(UrlHelper.GetDisplayHost(url), ellipsis: true));
        Grid.SetColumn(text, 1);
        content.Children.Add(text);

        var meta = Fluent.Caption(trailingNote ?? timeText, ellipsis: true);
        meta.VerticalAlignment = VerticalAlignment.Center;
        meta.Margin = new Thickness(8, 0, 4, 0);
        Grid.SetColumn(meta, 2);
        content.Children.Add(meta);

        var button = new Button
        {
            Content = content,
            Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
            BorderThickness = new Thickness(0),
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(8, 7, 8, 7),
            MinWidth = 0,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch
        };
        ToolTipService.SetToolTip(button, url);
        button.Click += (_, _) => NavigateRequested?.Invoke(navigateUrl);
        return button;
    }
}
