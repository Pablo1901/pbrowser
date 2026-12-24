using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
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
    private readonly CheckBox _selectAllBox;
    private readonly Button _deleteSelectedButton;
    private readonly HashSet<string> _selectedIds = new(StringComparer.Ordinal);
    private readonly Dictionary<string, CheckBox> _rowCheckBoxes = new(StringComparer.Ordinal);
    private readonly List<Border> _rowCards = new();
    private readonly List<BookmarkEntry> _displayed = new();
    private readonly Canvas _dropCanvas = new() { IsHitTestVisible = false };
    private readonly Border _dropIndicator;
    private string? _listSignature;
    private bool _updatingSelection;
    private int _dropIndex = -1;
    private double _dropLineY = double.NaN;

    public BookmarksPage(HubContext context)
    {
        _context = context;
        _searchBox = Fluent.TextBox("Search bookmarks");
        _searchBox.Width = 240;
        _searchBox.HorizontalAlignment = HorizontalAlignment.Left;
        _searchBox.VerticalAlignment = VerticalAlignment.Center;
        _searchBox.TextChanged += (_, _) =>
        {
            _selectedIds.Clear();
            RefreshList();
        };
        _selectAllBox = new CheckBox
        {
            Content = "Select all",
            MinWidth = 0,
            VerticalAlignment = VerticalAlignment.Center,
            IsEnabled = false
        };
        _selectAllBox.Click += (_, _) => ToggleSelectAll();
        _deleteSelectedButton = Fluent.SecondaryButton("Delete selected", async (_, _) => await DeleteSelectedAsync(), glyph: "\uE74D", danger: true);
        _deleteSelectedButton.VerticalAlignment = VerticalAlignment.Center;
        _deleteSelectedButton.IsEnabled = false;
        _dropIndicator = new Border
        {
            Height = 3,
            Background = Palette.Accent,
            CornerRadius = new CornerRadius(2),
            Visibility = Visibility.Collapsed
        };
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
        toolbar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        toolbar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        toolbar.Children.Add(_searchBox);

        _countText.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(_countText, 2);
        toolbar.Children.Add(_countText);

        Grid.SetColumn(_selectAllBox, 3);
        toolbar.Children.Add(_selectAllBox);

        Grid.SetColumn(_deleteSelectedButton, 4);
        toolbar.Children.Add(_deleteSelectedButton);

        var addButton = Fluent.PrimaryButton("Add bookmark", async (_, _) => await ShowBookmarkDialogAsync(null), glyph: "\uE710");
        addButton.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(addButton, 5);
        toolbar.Children.Add(addButton);

        Grid.SetRow(toolbar, 0);
        root.Children.Add(toolbar);

        var scroll = new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            VerticalScrollMode = ScrollMode.Auto
        };
        var listHost = new Grid
        {
            Margin = new Thickness(32, 0, 32, 32),
            MaxWidth = 1040,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent)
        };
        listHost.AllowDrop = true;
        _listPanel.HorizontalAlignment = HorizontalAlignment.Stretch;
        listHost.Children.Add(_listPanel);
        _dropCanvas.Children.Add(_dropIndicator);
        listHost.Children.Add(_dropCanvas);
        listHost.DragOver += (_, e) =>
        {
            e.AcceptedOperation = DataPackageOperation.Move;
            e.DragUIOverride.IsGlyphVisible = false;
            e.DragUIOverride.Caption = "Move";
            e.Handled = true;
            UpdateDropIndicator(e);
        };
        listHost.DragLeave += (_, _) => HideDropIndicator();
        listHost.Drop += async (_, e) =>
        {
            var index = _dropIndex;
            HideDropIndicator();
            await HandleDropAsync(e, index);
        };
        scroll.Content = listHost;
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
        var items = _context.Services.Bookmarks.Search(query).ToList();
        var total = _context.Services.Bookmarks.Count;
        var countText = total == 0 ? "" : items.Count == total ? $"{total} bookmark{(total == 1 ? "" : "s")}" : $"{items.Count} of {total}";
        if (_countText.Text != countText)
            _countText.Text = countText;

        var displayedIds = new HashSet<string>(items.Select(b => b.Id), StringComparer.Ordinal);
        _selectedIds.RemoveWhere(id => !displayedIds.Contains(id));
        _displayed.Clear();
        _displayed.AddRange(items);

        var signature = query + "\u001f" + total + "\u001f" + string.Join("\u001e",
            items.Select(b => b.Id + "\u001f" + b.Title + "\u001f" + b.Url));
        if (string.Equals(signature, _listSignature, StringComparison.Ordinal))
        {
            UpdateSelectionUi();
            return;
        }
        _listSignature = signature;

        HideDropIndicator();
        _listPanel.Children.Clear();
        _rowCards.Clear();
        _rowCheckBoxes.Clear();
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
            UpdateSelectionUi();
            return;
        }

        foreach (var bookmark in items)
        {
            var row = CreateRow(bookmark);
            _rowCards.Add(row);
            _listPanel.Children.Add(row);
        }
        UpdateSelectionUi();
    }

    private void ToggleSelectAll()
    {
        if (_updatingSelection)
            return;
        var allSelected = _displayed.Count > 0 && _displayed.All(b => _selectedIds.Contains(b.Id));
        if (allSelected)
            _selectedIds.Clear();
        else
            foreach (var bookmark in _displayed)
                _selectedIds.Add(bookmark.Id);
        UpdateSelectionUi();
    }

    private void SetBookmarkSelected(string id, bool selected)
    {
        if (_updatingSelection)
            return;
        if (selected)
            _selectedIds.Add(id);
        else
            _selectedIds.Remove(id);
        UpdateSelectionUi();
    }

    private void UpdateSelectionUi()
    {
        _updatingSelection = true;
        try
        {
            var total = _displayed.Count;
            var selectedCount = _displayed.Count(b => _selectedIds.Contains(b.Id));
            _selectAllBox.IsEnabled = total > 0;
            if (total == 0 || selectedCount == 0)
                _selectAllBox.IsChecked = false;
            else if (selectedCount >= total)
                _selectAllBox.IsChecked = true;
            else
                _selectAllBox.IsChecked = null;

            foreach (var pair in _rowCheckBoxes)
            {
                var desired = _selectedIds.Contains(pair.Key);
                if ((pair.Value.IsChecked ?? false) != desired)
                    pair.Value.IsChecked = desired;
            }
        }
        finally
        {
            _updatingSelection = false;
        }
        _deleteSelectedButton.IsEnabled = _selectedIds.Count > 0;
    }

    private async Task DeleteSelectedAsync()
    {
        if (_selectedIds.Count == 0)
            return;
        var ids = _selectedIds.ToList();
        try
        {
            var removed = await _context.Services.Bookmarks.RemoveManyAsync(ids);
            _selectedIds.Clear();
            if (removed > 0)
            {
                _context.Notify($"{removed} bookmark{(removed == 1 ? "" : "s")} deleted", NoticeKind.Informational);
            }
            Refresh();
        }
        catch (Exception ex)
        {
            _context.Notify("Could not delete bookmarks: " + ex.Message, NoticeKind.Error);
        }
    }

    private Border CreateRow(BookmarkEntry bookmark)
    {
        var row = new Grid { ColumnSpacing = 8 };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var select = new CheckBox
        {
            IsChecked = _selectedIds.Contains(bookmark.Id),
            MinWidth = 0,
            Padding = new Thickness(0),
            VerticalAlignment = VerticalAlignment.Center
        };
        ToolTipService.SetToolTip(select, "Select bookmark");
        select.Checked += (_, _) => SetBookmarkSelected(bookmark.Id, true);
        select.Unchecked += (_, _) => SetBookmarkSelected(bookmark.Id, false);
        _rowCheckBoxes[bookmark.Id] = select;
        Grid.SetColumn(select, 0);
        row.Children.Add(select);

        var tile = new FaviconView(36);
        tile.SetSite(bookmark.Title, bookmark.Url);
        Grid.SetColumn(tile, 1);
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
        Grid.SetColumn(open, 2);
        row.Children.Add(open);

        var edit = Fluent.IconButton("\uE70F", "Edit bookmark", async (_, _) => await ShowBookmarkDialogAsync(bookmark), 14, 32, 32);
        Grid.SetColumn(edit, 3);
        row.Children.Add(edit);

        var delete = Fluent.IconButton("\uE74D", "Delete bookmark", async (_, _) =>
        {
            try
            {
                await _context.Services.Bookmarks.RemoveAsync(bookmark.Id);
                _selectedIds.Remove(bookmark.Id);
                _context.Notify("Bookmark deleted", NoticeKind.Informational);
                Refresh();
            }
            catch (Exception ex)
            {
                _context.Notify("Could not delete bookmark: " + ex.Message, NoticeKind.Error);
            }
        }, 14, 32, 32);
        Grid.SetColumn(delete, 4);
        row.Children.Add(delete);

        var card = Fluent.Card(row, padding: 10);
        card.CanDrag = true;
        card.AllowDrop = true;
        card.DragStarting += (_, e) =>
        {
            e.Data.SetText(bookmark.Id);
            e.Data.RequestedOperation = DataPackageOperation.Move;
        };
        card.DropCompleted += (_, _) => HideDropIndicator();
        card.DragOver += (_, e) =>
        {
            e.AcceptedOperation = DataPackageOperation.Move;
            e.DragUIOverride.IsGlyphVisible = false;
            e.DragUIOverride.Caption = "Move";
            e.Handled = true;
            UpdateDropIndicator(e);
        };
        card.Drop += async (_, e) =>
        {
            var index = _dropIndex;
            HideDropIndicator();
            await HandleDropAsync(e, index);
        };

        // WinUI 3 does not start a drag on a container that holds buttons through
        // CanDrag alone, so start it manually once the pointer moves. The
        // checkbox and the edit/delete buttons keep their own clicks.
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
            var source = e.OriginalSource as DependencyObject;
            if (FindAncestor<CheckBox>(source, card) is not null)
                return;
            var button = FindAncestor<ButtonBase>(source, card);
            if (button is not null && !ReferenceEquals(button, open))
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

    private static T? FindAncestor<T>(DependencyObject? current, DependencyObject stop) where T : DependencyObject
    {
        while (current is not null && !ReferenceEquals(current, stop))
        {
            if (current is T match)
                return match;
            try
            {
                current = VisualTreeHelper.GetParent(current);
            }
            catch
            {
                return null;
            }
        }
        return null;
    }

    private void UpdateDropIndicator(DragEventArgs e)
    {
        if (_rowCards.Count == 0)
        {
            HideDropIndicator();
            return;
        }
        var pos = e.GetPosition(_dropCanvas);
        var index = _rowCards.Count;
        var lineY = 0.0;
        var found = false;
        for (var i = 0; i < _rowCards.Count; i++)
        {
            var card = _rowCards[i];
            if (card.Visibility != Visibility.Visible)
                continue;
            var bounds = card.TransformToVisual(_dropCanvas).TransformBounds(
                new Windows.Foundation.Rect(0, 0, card.ActualWidth, card.ActualHeight));
            if (pos.Y < bounds.Y + bounds.Height / 2.0)
            {
                index = i;
                lineY = bounds.Y;
                found = true;
                break;
            }
            lineY = bounds.Y + bounds.Height;
        }
        if (!found && index == 0)
            lineY = 0;
        _dropIndex = index;
        _dropIndicator.Width = Math.Max(0, _dropCanvas.ActualWidth);
        Canvas.SetLeft(_dropIndicator, 0);
        if (double.IsNaN(_dropLineY) || Math.Abs(_dropLineY - lineY) > 0.1)
        {
            _dropLineY = lineY;
            Canvas.SetTop(_dropIndicator, Math.Max(0, lineY - _dropIndicator.Height / 2.0));
        }
        if (_dropIndicator.Visibility != Visibility.Visible)
            _dropIndicator.Visibility = Visibility.Visible;
    }

    private void HideDropIndicator()
    {
        _dropIndex = -1;
        _dropLineY = double.NaN;
        if (_dropIndicator.Visibility != Visibility.Collapsed)
            _dropIndicator.Visibility = Visibility.Collapsed;
    }

    private async Task HandleDropAsync(DragEventArgs e, int dropIndex)
    {
        e.Handled = true;
        try
        {
            if (!e.DataView.Contains(StandardDataFormats.Text))
                return;
            var text = (await e.DataView.GetTextAsync())?.Trim() ?? "";
            if (text.Length == 0)
                return;
            var all = _context.Services.Bookmarks.Items.ToList();
            var fromIndex = all.FindIndex(b => b.Id == text);
            if (fromIndex < 0)
                return;

            int toIndex;
            if (dropIndex < 0 || dropIndex >= _displayed.Count)
            {
                if (_displayed.Count > 0)
                {
                    var lastIndex = all.FindIndex(b => b.Id == _displayed[^1].Id);
                    toIndex = lastIndex >= 0 ? lastIndex + 1 : all.Count;
                }
                else
                {
                    toIndex = all.Count;
                }
            }
            else
            {
                var targetIndex = all.FindIndex(b => b.Id == _displayed[dropIndex].Id);
                toIndex = targetIndex >= 0 ? targetIndex : all.Count;
            }
            if (fromIndex < toIndex)
                toIndex--;
            toIndex = Math.Clamp(toIndex, 0, Math.Max(0, all.Count - 1));
            if (toIndex == fromIndex)
                return;
            await _context.Services.Bookmarks.MoveAsync(text, toIndex);
            Refresh();
        }
        catch
        {
            // Ignore malformed drops.
        }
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
