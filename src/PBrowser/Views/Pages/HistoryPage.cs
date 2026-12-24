using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using PBrowser.Core.Models;
using PBrowser.Dialogs;
using PBrowser.Ui;

namespace PBrowser.Views.Pages;

public sealed class HistoryPage : UserControl
{
    private readonly HubContext _context;
    private readonly TextBox _searchBox;
    private readonly StackPanel _listPanel = new() { Spacing = 6 };
    private readonly TextBlock _countText = Fluent.Caption("");
    private readonly Button _clearButton;
    private string? _listSignature;

    public HistoryPage(HubContext context)
    {
        _context = context;
        _searchBox = Fluent.TextBox("Search history");
        _searchBox.Width = 300;
        _searchBox.HorizontalAlignment = HorizontalAlignment.Left;
        _searchBox.VerticalAlignment = VerticalAlignment.Center;
        _searchBox.TextChanged += (_, _) => RefreshList();
        _clearButton = Fluent.SecondaryButton("Clear all", async (_, _) => await ClearAllAsync(), glyph: "\uE74D", danger: true);
        _clearButton.VerticalAlignment = VerticalAlignment.Center;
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

        Grid.SetColumn(_clearButton, 3);
        toolbar.Children.Add(_clearButton);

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
        var query = _searchBox.Text.Trim();
        var items = _context.Services.History.Search(query, 200);
        var total = string.IsNullOrEmpty(query)
            ? _context.Services.History.Count
            : _context.Services.History.Search(query, 100000).Count;

        var countText = total == 0
            ? ""
            : items.Count < total
                ? $"Showing {items.Count} of {total} pages"
                : $"{total} page{(total == 1 ? "" : "s")}";
        if (_countText.Text != countText)
            _countText.Text = countText;
        _clearButton.IsEnabled = _context.Services.History.Count > 0;
        var signature = query + "\u001f" + total + "\u001f" + string.Join("\u001e",
            items.Select(e => e.Id + "\u001f" + e.Title + "\u001f" + e.Url + "\u001f" + e.VisitedAt.UtcDateTime.Ticks));
        if (string.Equals(signature, _listSignature, StringComparison.Ordinal))
            return;
        _listSignature = signature;

        _listPanel.Children.Clear();
        if (items.Count == 0)
        {
            if (_context.Services.History.Count == 0)
            {
                _listPanel.Children.Add(Fluent.EmptyState(
                    "\uE81C",
                    "No history yet",
                    "Pages you visit appear here. InPrivate windows never save browsing history."));
            }
            else
            {
                var clear = Fluent.SecondaryButton("Clear search", (_, _) => _searchBox.Text = "");
                _listPanel.Children.Add(Fluent.EmptyState("\uE721", "No matching history", "Try a different title or web address.", clear));
            }
            return;
        }

        DateTime? currentDate = null;
        var today = DateTime.Today;
        foreach (var entry in items)
        {
            var localDate = entry.VisitedAt.ToLocalTime().Date;
            if (currentDate != localDate)
            {
                currentDate = localDate;
                var label = localDate == today
                    ? "Today"
                    : localDate == today.AddDays(-1)
                        ? "Yesterday"
                        : localDate.ToString("dddd, MMMM d, yyyy");
                var header = Fluent.Strong(label, 12, Palette.TextSecondary);
                header.Margin = new Thickness(4, _listPanel.Children.Count == 0 ? 0 : 12, 0, 2);
                _listPanel.Children.Add(header);
            }
            _listPanel.Children.Add(CreateRow(entry));
        }
    }

    private Border CreateRow(HistoryEntry entry)
    {
        var row = new Grid { ColumnSpacing = 10 };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var tile = Fluent.Tile(entry.Title, entry.Url, 36);
        Grid.SetColumn(tile, 0);
        row.Children.Add(tile);

        var text = new StackPanel { Spacing = 1, VerticalAlignment = VerticalAlignment.Center };
        text.Children.Add(Fluent.Text(entry.Title, 14, Microsoft.UI.Text.FontWeights.SemiBold, Palette.TextPrimary, ellipsis: true));
        text.Children.Add(Fluent.Caption(entry.Url, ellipsis: true));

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
        ToolTipService.SetToolTip(open, "Open " + entry.Url);
        open.Click += (_, _) => _context.NavigateInCurrentTab(entry.Url);
        Grid.SetColumn(open, 1);
        row.Children.Add(open);

        var time = Fluent.Caption(Fluent.FormatTime(entry.VisitedAt));
        time.VerticalAlignment = VerticalAlignment.Center;
        time.Margin = new Thickness(0, 0, 4, 0);
        Grid.SetColumn(time, 2);
        row.Children.Add(time);

        var delete = Fluent.IconButton("\uE74D", "Remove from history", async (_, _) =>
        {
            try
            {
                await _context.Services.History.RemoveUrlAsync(entry.Url);
                _context.Notify("Removed from history", NoticeKind.Informational);
                RefreshList();
            }
            catch (Exception ex)
            {
                _context.Notify("Could not remove history entry: " + ex.Message, NoticeKind.Error);
            }
        }, 14, 32, 32);
        Grid.SetColumn(delete, 3);
        row.Children.Add(delete);

        return Fluent.Card(row, padding: 10);
    }

    private async Task ClearAllAsync()
    {
        var xamlRoot = _context.GetXamlRoot();
        if (xamlRoot is null || _context.Services.History.Count == 0)
            return;

        var confirmed = await VaultDialogs.ConfirmAsync(
            xamlRoot,
            "Clear browsing history?",
            "This removes every page from PBrowser history on this device. Bookmarks are not affected.",
            "Clear history");
        if (!confirmed)
            return;

        try
        {
            await _context.Services.History.ClearAsync();
            _context.Notify("Browsing history cleared", NoticeKind.Success);
            RefreshList();
        }
        catch (Exception ex)
        {
            _context.Notify("Could not clear history: " + ex.Message, NoticeKind.Error);
        }
    }
}
