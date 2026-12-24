using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.ApplicationModel.DataTransfer;
using PBrowser.Core.Models;
using PBrowser.Core.Services;
using PBrowser.Dialogs;
using PBrowser.Ui;

namespace PBrowser.Views.Pages;

public sealed class BookmarksPage : UserControl
{
    private readonly HubContext _context;
    private readonly TextBox _searchBox;
    private readonly StackPanel _listPanel = new() { Spacing = 6 };
    private readonly TextBlock _countText = Fluent.Caption("");
    private string? _listSignature;

    public BookmarksPage(HubContext context)
    {
        _context = context;
        _searchBox = Fluent.TextBox("Search bookmarks");
        _searchBox.Width = 300;
        _searchBox.HorizontalAlignment = HorizontalAlignment.Left;
        _searchBox.VerticalAlignment = VerticalAlignment.Center;
        _searchBox.TextChanged += (_, _) => RefreshList();
        Content = Build();
        Refresh();
    }

    private UIElement Build()
    {
        var root = new Grid();
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        var toolbar = new Grid { ColumnSpacing = 8, Margin = new Thickness(32, 0, 32, 12), MaxWidth = 1040, HorizontalAlignment = HorizontalAlignment.Stretch };
        toolbar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        toolbar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        toolbar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        toolbar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        toolbar.Children.Add(_searchBox);

        _countText.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(_countText, 2);
        toolbar.Children.Add(_countText);

        var addButton = Fluent.PrimaryButton("Add bookmark", async (_, _) => await ShowBookmarkDialogAsync(null), glyph: "\uE710");
        addButton.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(addButton, 3);
        toolbar.Children.Add(addButton);

        Grid.SetRow(toolbar, 0);
        root.Children.Add(toolbar);

        var scroll = new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            VerticalScrollMode = ScrollMode.Auto
        };
        _listPanel.Margin = new Thickness(32, 0, 32, 32);
        _listPanel.MaxWidth = 1040;
        _listPanel.HorizontalAlignment = HorizontalAlignment.Stretch;
        scroll.Content = _listPanel;
        Grid.SetRow(scroll, 1);
        root.Children.Add(scroll);
        return root;
    }

    public void Refresh()
    {
        RefreshList();
    }

    private void RefreshList()
    {
        var query = _searchBox.Text;
        var items = _context.Services.Bookmarks.Search(query);
        var total = _context.Services.Bookmarks.Count;
        var countText = total == 0 ? "" : items.Count == total ? $"{total} bookmark{(total == 1 ? "" : "s")}" : $"{items.Count} of {total}";
        if (_countText.Text != countText)
            _countText.Text = countText;
        var signature = query + "\u001f" + total + "\u001f" + string.Join("\u001e",
            items.Select(b => b.Id + "\u001f" + b.Title + "\u001f" + b.Url));
        if (string.Equals(signature, _listSignature, StringComparison.Ordinal))
            return;
        _listSignature = signature;

        _listPanel.Children.Clear();
        if (items.Count == 0)
        {
            if (total == 0)
            {
                var add = Fluent.PrimaryButton("Add bookmark", async (_, _) => await ShowBookmarkDialogAsync(null), glyph: "\uE710");
                _listPanel.Children.Add(Fluent.EmptyState(
                    "\uE734",
                    "No bookmarks yet",
                    "Select the star in the address bar to save a page, or add a bookmark here.",
                    add));
            }
            else
            {
                var clear = Fluent.SecondaryButton("Clear search", (_, _) => _searchBox.Text = "");
                _listPanel.Children.Add(Fluent.EmptyState("\uE721", "No matching bookmarks", "Try a different title or web address.", clear));
            }
            return;
        }

        foreach (var bookmark in items)
            _listPanel.Children.Add(CreateRow(bookmark));
    }

    private Border CreateRow(BookmarkEntry bookmark)
    {
        var row = new Grid { ColumnSpacing = 10 };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var tile = new FaviconView(36);
        tile.SetSite(bookmark.Title, bookmark.Url);
        Grid.SetColumn(tile, 0);
        row.Children.Add(tile);

        var text = new StackPanel { Spacing = 1, VerticalAlignment = VerticalAlignment.Center };
        var displayTitle = string.IsNullOrWhiteSpace(bookmark.Title)
            ? UrlHelper.GetDisplayHost(bookmark.Url)
            : bookmark.Title;
        text.Children.Add(Fluent.Text(displayTitle, 14, Microsoft.UI.Text.FontWeights.SemiBold, Palette.TextPrimary, ellipsis: true));
        text.Children.Add(Fluent.Caption(bookmark.Url, ellipsis: true));

        var open = new Button
        {
            Content = text,
            Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
            BorderThickness = new Thickness(0),
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(0, 4, 8, 4),
            MinWidth = 0,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Left
        };
        ToolTipService.SetToolTip(open, "Open " + bookmark.Url);
        open.Click += (_, _) => _context.NavigateInCurrentTab(bookmark.Url);
        Grid.SetColumn(open, 1);
        row.Children.Add(open);

        var edit = Fluent.IconButton("\uE70F", "Edit bookmark", async (_, _) => await ShowBookmarkDialogAsync(bookmark), 14, 32, 32);
        Grid.SetColumn(edit, 2);
        row.Children.Add(edit);

        var delete = Fluent.IconButton("\uE74D", "Delete bookmark", async (_, _) =>
        {
            try
            {
                await _context.Services.Bookmarks.RemoveAsync(bookmark.Id);
                _context.Notify("Bookmark deleted", NoticeKind.Informational);
                Refresh();
            }
            catch (Exception ex)
            {
                _context.Notify("Could not delete bookmark: " + ex.Message, NoticeKind.Error);
            }
        }, 14, 32, 32);
        Grid.SetColumn(delete, 3);
        row.Children.Add(delete);

        var card = Fluent.Card(row, padding: 10);
        card.CanDrag = true;
        card.AllowDrop = true;
        card.DragStarting += (sender, e) =>
        {
            e.Data.SetText(bookmark.Id);
            e.Data.RequestedOperation = DataPackageOperation.Move;
        };
        card.DragOver += (sender, e) =>
        {
            e.AcceptedOperation = DataPackageOperation.Move | DataPackageOperation.Copy;
            e.Handled = true;
        };
        card.Drop += async (sender, e) =>
        {
            e.Handled = true;
            try
            {
                if (!e.DataView.Contains(StandardDataFormats.Text))
                    return;
                var text = (await e.DataView.GetTextAsync())?.Trim() ?? "";
                if (text.Length == 0 || text == bookmark.Id)
                    return;
                var dragged = _context.Services.Bookmarks.FindById(text);
                if (dragged is null)
                    return;
                var items = _context.Services.Bookmarks.Items.ToList();
                var fromIndex = items.FindIndex(b => b.Id == text);
                var toIndex = items.FindIndex(b => b.Id == bookmark.Id);
                if (fromIndex < 0 || toIndex < 0 || fromIndex == toIndex)
                    return;
                if (fromIndex < toIndex)
                    toIndex--;
                await _context.Services.Bookmarks.MoveAsync(text, toIndex);
                Refresh();
            }
            catch { }
        };

        // WinUI 3 does not start a drag on a container that holds buttons through
        // CanDrag alone, so start it manually once the pointer moves.
        var cardDragAnchor = new Windows.Foundation.Point();
        var cardDragStarted = false;
        PointerEventHandler? cardMoved = null;
        PointerEventHandler? cardReleased = null;
        cardMoved = (_, e) =>
        {
            if (cardDragStarted)
                return;
            var current = e.GetCurrentPoint(card);
            if (Math.Abs(current.Position.X - cardDragAnchor.X) < 4 &&
                Math.Abs(current.Position.Y - cardDragAnchor.Y) < 4)
                return;
            cardDragStarted = true;
            if (cardMoved is not null)
                card.PointerMoved -= cardMoved;
            if (cardReleased is not null)
                card.PointerReleased -= cardReleased;
            _ = card.StartDragAsync(current);
        };
        cardReleased = (_, _) =>
        {
            if (cardMoved is not null)
                card.PointerMoved -= cardMoved;
            if (cardReleased is not null)
                card.PointerReleased -= cardReleased;
        };
        card.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler((_, e) =>
        {
            var point = e.GetCurrentPoint(card);
            if (!point.Properties.IsLeftButtonPressed)
                return;
            cardDragAnchor = point.Position;
            cardDragStarted = false;
            if (cardMoved is not null)
                card.PointerMoved += cardMoved;
            if (cardReleased is not null)
                card.PointerReleased += cardReleased;
        }), true);
        card.PointerCanceled += (_, _) =>
        {
            if (cardMoved is not null)
                card.PointerMoved -= cardMoved;
            if (cardReleased is not null)
                card.PointerReleased -= cardReleased;
        };

        return card;
    }

    private async Task ShowBookmarkDialogAsync(BookmarkEntry? existing)
    {
        var xamlRoot = _context.GetXamlRoot();
        if (xamlRoot is null)
            return;

        var titleBox = Fluent.TextBox("Title", existing?.Title ?? "");
        var urlBox = Fluent.TextBox("example.com", existing?.Url ?? "");
        var error = new TextBlock
        {
            Foreground = Palette.Danger,
            FontSize = 12,
            TextWrapping = TextWrapping.Wrap,
            Visibility = Visibility.Collapsed
        };

        var panel = new StackPanel { Spacing = 12, MinWidth = 380 };
        panel.Children.Add(Fluent.FormField("Title", titleBox));
        panel.Children.Add(Fluent.FormField("URL", urlBox, "Leave the title empty to show only the icon."));
        panel.Children.Add(error);

        string? newTitle = null;
        string? newUrl = null;
        var dialog = new ContentDialog
        {
            XamlRoot = xamlRoot,
            Title = existing is null ? "Add bookmark" : "Edit bookmark",
            Content = panel,
            PrimaryButtonText = existing is null ? "Add bookmark" : "Save changes",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Primary
        };

        dialog.PrimaryButtonClick += (_, args) =>
        {
            if (!UrlHelper.TryNormalizeSiteUrl(urlBox.Text, out var normalized))
            {
                error.Text = "Enter a valid web address, for example example.com.";
                error.Visibility = Visibility.Visible;
                args.Cancel = true;
                return;
            }
            newTitle = titleBox.Text.Trim();
            newUrl = normalized;
        };

        if (await dialog.ShowAsync() != ContentDialogResult.Primary || newUrl is null)
            return;

        try
        {
            if (existing is null)
            {
                await _context.Services.Bookmarks.AddAsync(newTitle ?? "", newUrl);
                _context.Notify("Bookmark added", NoticeKind.Success);
            }
            else
            {
                await _context.Services.Bookmarks.UpdateAsync(existing.Id, newTitle ?? "", newUrl);
                _context.Notify("Bookmark updated", NoticeKind.Success);
            }
            Refresh();
        }
        catch (Exception ex)
        {
            _context.Notify("Could not save bookmark: " + ex.Message, NoticeKind.Error);
        }
    }
}
