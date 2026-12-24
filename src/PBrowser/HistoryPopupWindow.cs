using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using PBrowser.Core.Models;
using PBrowser.Core.Services;
using PBrowser.Ui;
using Windows.Graphics;

namespace PBrowser;

/// <summary>
/// A small window that lists recent history entries. It opens below the pinned
/// toolbar or sidebar button and closes when it loses focus, like the downloads
/// window. Clicking an entry opens it in the active tab.
/// </summary>
public sealed class HistoryPopupWindow : Window
{
    private const double WidthDip = 400;
    private const double MinHeightDip = 230;
    private const double MaxHeightDip = 470;
    private const double RowHeightDip = 54;
    private const int MaxRecent = 10;

    private readonly AppServices _services;
    private readonly Action _openHistoryPage;
    private readonly Action<string> _openUrl;
    private readonly double _scale;
    private readonly Grid _root = new();
    private readonly StackPanel _listPanel = new() { Spacing = 2 };
    private readonly List<HistoryEntry> _items;
    private RectInt32 _anchor;
    private int _widthPx;
    private int _heightPx;
    private bool _shown;

    public HistoryPopupWindow(
        AppServices services,
        RectInt32 anchorScreen,
        double scale,
        ElementTheme theme,
        Action openHistoryPage,
        Action<string> openUrl)
    {
        _services = services;
        _openHistoryPage = openHistoryPage;
        _openUrl = openUrl;
        _anchor = anchorScreen;
        _scale = scale > 0 ? scale : 1.0;
        _items = services.History.Recent(MaxRecent).ToList();

        Title = "History";
        _root.RequestedTheme = theme;
        _root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        _root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var header = new StackPanel { Spacing = 2, Margin = new Thickness(16, 12, 16, 8) };
        header.Children.Add(Fluent.Strong("Recent history", 15, Palette.TextPrimary));
        header.Children.Add(Fluent.Caption("Pages you visited recently.", wrap: true));
        Grid.SetRow(header, 0);
        _root.Children.Add(header);

        _listPanel.Margin = new Thickness(10, 4, 10, 6);
        _listPanel.HorizontalAlignment = HorizontalAlignment.Stretch;
        var scroll = new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            VerticalScrollMode = ScrollMode.Auto,
            HorizontalScrollMode = ScrollMode.Disabled,
            Content = _listPanel
        };
        Grid.SetRow(scroll, 1);
        _root.Children.Add(scroll);

        var footer = new StackPanel { Spacing = 0 };
        footer.Children.Add(Fluent.Divider());
        footer.Children.Add(CreateLinkButton("\uE81C", "History page", () =>
        {
            Close();
            _openHistoryPage();
        }));
        Grid.SetRow(footer, 2);
        _root.Children.Add(footer);

        Content = PopupWindowChrome.CreateFrame(_root);
        PopupWindowChrome.ApplyMaterial(this, _root, services.Settings.Current.UseMica);
        PopupWindowChrome.ConfigureSmallWindow(this);

        _widthPx = (int)Math.Round(WidthDip * _scale);
        _heightPx = (int)Math.Round(MinHeightDip * _scale);
        MoveToAnchor(_widthPx, _heightPx);
        Refresh();

        Activated += (_, args) =>
        {
            if (args.WindowActivationState == WindowActivationState.Deactivated)
            {
                if (_shown)
                    Close();
                return;
            }
            _shown = true;
        };
    }

    private void Refresh()
    {
        _listPanel.Children.Clear();
        if (_items.Count == 0)
        {
            var empty = new StackPanel
            {
                Spacing = 4,
                Margin = new Thickness(12, 20, 12, 20),
                HorizontalAlignment = HorizontalAlignment.Center
            };
            var title = Fluent.Strong("No history yet", 13, Palette.TextPrimary);
            title.HorizontalAlignment = HorizontalAlignment.Center;
            var hint = Fluent.Caption("Pages you visit appear here. InPrivate windows never save browsing history.", wrap: true);
            hint.TextAlignment = TextAlignment.Center;
            empty.Children.Add(title);
            empty.Children.Add(hint);
            _listPanel.Children.Add(empty);
            ResizeToRows(0);
            return;
        }

        foreach (var entry in _items)
            _listPanel.Children.Add(CreateRow(entry));
        ResizeToRows(_items.Count);
    }

    private Button CreateRow(HistoryEntry entry)
    {
        var grid = new Grid { ColumnSpacing = 10 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var icon = new FaviconView(24) { VerticalAlignment = VerticalAlignment.Center };
        icon.SetSite(entry.Title ?? "", entry.Url);
        Grid.SetColumn(icon, 0);
        grid.Children.Add(icon);

        var text = new StackPanel { Spacing = 1, VerticalAlignment = VerticalAlignment.Center };
        var title = string.IsNullOrWhiteSpace(entry.Title) ? UrlHelper.GetDisplayHost(entry.Url) : entry.Title.Trim();
        text.Children.Add(Fluent.Text(title, 13, null, Palette.TextPrimary, ellipsis: true));
        text.Children.Add(Fluent.Caption(entry.Url, ellipsis: true));
        Grid.SetColumn(text, 1);
        grid.Children.Add(text);

        var time = Fluent.Caption(Fluent.FormatRelativeTime(entry.VisitedAt));
        time.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(time, 2);
        grid.Children.Add(time);

        var button = new Button
        {
            Content = grid,
            Background = Palette.NtpBackground,
            BorderThickness = new Thickness(0),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(8, 7, 8, 7),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            VerticalContentAlignment = VerticalAlignment.Center,
            MinHeight = 0
        };
        ToolTipService.SetToolTip(button, "Open " + entry.Url);
        button.Click += (_, _) =>
        {
            Close();
            _openUrl(entry.Url);
        };
        return button;
    }

    private Button CreateLinkButton(string glyph, string text, Action onClick)
    {
        var content = new Grid { ColumnSpacing = 12 };
        content.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(24) });
        content.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var icon = Fluent.Icon(glyph, 16, Palette.TextSecondary);
        icon.HorizontalAlignment = HorizontalAlignment.Center;
        content.Children.Add(icon);
        var label = Fluent.Text(text, 13, null, Palette.TextPrimary, ellipsis: true);
        Grid.SetColumn(label, 1);
        content.Children.Add(label);
        var button = new Button
        {
            Content = content,
            Background = Palette.NtpBackground,
            BorderThickness = new Thickness(0),
            CornerRadius = new CornerRadius(0),
            Padding = new Thickness(14, 9, 14, 9),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            VerticalContentAlignment = VerticalAlignment.Center,
            MinHeight = 0
        };
        button.Click += (_, _) => onClick();
        return button;
    }

    private void ResizeToRows(int count)
    {
        var heightDip = count <= 0
            ? MinHeightDip
            : Math.Clamp(160 + count * RowHeightDip, MinHeightDip, MaxHeightDip);
        var widthPx = (int)Math.Round(WidthDip * _scale);
        var heightPx = (int)Math.Round(heightDip * _scale);
        widthPx = Math.Max(1, widthPx);
        heightPx = Math.Max(1, heightPx);
        if (widthPx == _widthPx && heightPx == _heightPx)
            return;
        _widthPx = widthPx;
        _heightPx = heightPx;
        MoveToAnchor(widthPx, heightPx);
    }

    private void MoveToAnchor(int width, int height) =>
        PopupWindowChrome.MoveToAnchor(this, _anchor, _scale, width, height);
}
