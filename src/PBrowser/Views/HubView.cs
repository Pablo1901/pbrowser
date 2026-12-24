using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using PBrowser.Ui;
using PBrowser.Views.Pages;

namespace PBrowser.Views;

/// <summary>
/// Hosts the built-in browser pages (bookmarks, history, downloads,
/// extensions) behind a shared Mica-friendly header.
/// </summary>
public sealed class HubView : UserControl
{
    private static readonly Dictionary<HubSection, (string Title, string Subtitle, string Glyph)> Headers = new()
    {
        [HubSection.Bookmarks] = ("Bookmarks", "Sites you saved for later.", "\uE734"),
        [HubSection.History] = ("History", "Pages you visited on this device.", "\uE81C"),
        [HubSection.Downloads] = ("Downloads", "Files downloaded through PBrowser.", "\uE896"),
        [HubSection.Extensions] = ("Extensions", "Install extensions from the Chrome Web Store, Microsoft Edge Add-ons, or a local folder.", "\uEA86")
    };

    private readonly HubContext _context;
    private readonly FontIcon _headerIcon;
    private readonly TextBlock _headerTitle;
    private readonly TextBlock _headerSubtitle;
    private readonly Grid _pageHost = new();
    private readonly Dictionary<HubSection, UserControl> _pages = new();

    public HubView(HubContext context)
    {
        _context = context;

        var root = new Grid();
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        // Header
        var header = new Grid
        {
            ColumnSpacing = 12,
            Margin = new Thickness(32, 18, 32, 14),
            MaxWidth = 1040,
            HorizontalAlignment = HorizontalAlignment.Stretch
        };
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var iconTile = new Border
        {
            Width = 42,
            Height = 42,
            CornerRadius = new CornerRadius(10),
            Background = Palette.AccentSubtle,
            VerticalAlignment = VerticalAlignment.Center
        };
        _headerIcon = Fluent.Icon("\uE734", 19, Palette.AccentText);
        iconTile.Child = _headerIcon;
        header.Children.Add(iconTile);

        var titles = new StackPanel { Spacing = 1, VerticalAlignment = VerticalAlignment.Center };
        _headerTitle = Fluent.Strong("Bookmarks", 22);
        _headerSubtitle = Fluent.Text("", 13, null, Palette.TextSecondary, wrap: false, ellipsis: true);
        titles.Children.Add(_headerTitle);
        titles.Children.Add(_headerSubtitle);
        Grid.SetColumn(titles, 1);
        header.Children.Add(titles);

        var close = Fluent.SecondaryButton("Back to browsing", (_, _) => CloseRequested?.Invoke(), glyph: "\uE72B");
        close.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(close, 2);
        header.Children.Add(close);

        Grid.SetRow(header, 0);
        root.Children.Add(header);

        Grid.SetRow(_pageHost, 1);
        root.Children.Add(_pageHost);
        Content = root;
        IsTabStop = false;
    }

    public event Action? CloseRequested;

    public HubSection CurrentSection { get; private set; }

    public void ShowSection(HubSection section)
    {
        CurrentSection = section;
        var created = EnsurePage(section);

        if (!Headers.TryGetValue(section, out var header))
            return;
        if (_headerIcon.Glyph != header.Glyph)
            _headerIcon.Glyph = header.Glyph;
        if (_headerTitle.Text != header.Title)
            _headerTitle.Text = header.Title;
        if (_headerSubtitle.Text != header.Subtitle)
            _headerSubtitle.Text = header.Subtitle;
        // New pages build their content in the constructor. Refreshing them
        // again in the same frame makes the list flicker.
        if (!created)
            RefreshCurrent();
    }

    public void RefreshCurrent()
    {
        if (_pages.TryGetValue(CurrentSection, out var page))
            RefreshPage(page);
    }

    private static void RefreshPage(UserControl page)
    {
        switch (page)
        {
            case BookmarksPage bookmarks: bookmarks.Refresh(); break;
            case HistoryPage history: history.Refresh(); break;
            case DownloadsPage downloads: downloads.Refresh(); break;
            case ExtensionsPage extensions: extensions.Refresh(); break;
        }
    }

    public void UpdateDownload(Core.Models.DownloadRecord record)
    {
        if (_pages.TryGetValue(HubSection.Downloads, out var page) && page is DownloadsPage downloads)
            downloads.OnDownloadUpdated(record);
    }

    private bool EnsurePage(HubSection section)
    {
        var created = false;
        if (!_pages.TryGetValue(section, out var page))
        {
            created = true;
            switch (section)
            {
                case HubSection.Bookmarks:
                    page = new BookmarksPage(_context);
                    break;
                case HubSection.History:
                    page = new HistoryPage(_context);
                    break;
                case HubSection.Downloads:
                    page = new DownloadsPage(_context);
                    break;
                case HubSection.Extensions:
                default:
                    page = new ExtensionsPage(_context);
                    break;
            }
            _pages[section] = page;
            _pageHost.Children.Add(page);
        }

        foreach (var child in _pageHost.Children)
        {
            if (child is UserControl control)
            {
                var visibility = ReferenceEquals(control, page) ? Visibility.Visible : Visibility.Collapsed;
                if (control.Visibility != visibility)
                    control.Visibility = visibility;
            }
        }
        return created;
    }
}
