using System.Diagnostics;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using PBrowser.Core.Models;
using PBrowser.Ui;

namespace PBrowser.Views.Pages;

public sealed class DownloadsPage : UserControl
{
    private readonly HubContext _context;
    private readonly StackPanel _listPanel = new() { Spacing = 6 };
    private readonly TextBlock _countText = Fluent.Caption("");
    private readonly Dictionary<string, DownloadRow> _rows = new();
    private string? _listSignature;

    public DownloadsPage(HubContext context)
    {
        _context = context;
        Content = Build();
        Refresh();
    }

    private UIElement Build()
    {
        var root = new Grid();
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        var toolbar = new Grid { ColumnSpacing = 8, Margin = new Thickness(32, 0, 32, 12), MaxWidth = 1040, HorizontalAlignment = HorizontalAlignment.Stretch };
        toolbar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        toolbar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        _countText.VerticalAlignment = VerticalAlignment.Center;
        toolbar.Children.Add(_countText);

        var folderButton = Fluent.SecondaryButton("Open downloads folder", (_, _) => OpenDownloadsFolder(), glyph: "\uE8B7");
        folderButton.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(folderButton, 1);
        toolbar.Children.Add(folderButton);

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
        var items = _context.Services.Downloads.Items;
        var countText = items.Count == 0 ? "" : $"{items.Count} download{(items.Count == 1 ? "" : "s")}";
        if (_countText.Text != countText)
            _countText.Text = countText;
        var signature = items.Count + "\u001e" + string.Join("\u001e",
            items.Select(d => d.Id + "\u001f" + d.State + "\u001f" + d.FileName + "\u001f" + d.Url + "\u001f" + d.BytesReceived + "\u001f" + d.TotalBytes));
        if (string.Equals(signature, _listSignature, StringComparison.Ordinal))
            return;
        _listSignature = signature;

        _rows.Clear();
        _listPanel.Children.Clear();
        if (items.Count == 0)
        {
            var folder = Fluent.SecondaryButton("Open downloads folder", (_, _) => OpenDownloadsFolder(), glyph: "\uE8B7");
            _listPanel.Children.Add(Fluent.EmptyState(
                "\uE896",
                "No downloads yet",
                $"Files you download are saved to {_context.DownloadsFolder}. In-progress and finished downloads appear here.",
                folder));
            return;
        }

        foreach (var record in items)
        {
            var row = new DownloadRow(this, record);
            _rows[record.Id] = row;
            _listPanel.Children.Add(row.Root);
        }
    }

    /// <summary>Updates one row in place while a download is running.</summary>
    public void OnDownloadUpdated(DownloadRecord record)
    {
        if (_rows.TryGetValue(record.Id, out var row))
            row.Update(record);
        else
            Refresh();
    }

    private void OpenDownloadsFolder()
    {
        try
        {
            var folder = _context.DownloadsFolder;
            Directory.CreateDirectory(folder);
            Process.Start(new ProcessStartInfo("explorer.exe", $"\"{folder}\"") { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            _context.Notify("Could not open the downloads folder: " + ex.Message, NoticeKind.Error);
        }
    }

    private sealed class DownloadRow
    {
        private readonly DownloadsPage _page;
        private readonly TextBlock _statusText;
        private readonly ProgressBar _progress;
        private readonly StackPanel _actions;
        private DownloadRecord _record;
        private DownloadState _shownState;
        private bool _shownFileExists;

        public DownloadRow(DownloadsPage page, DownloadRecord record)
        {
            _page = page;
            _record = record;
            _shownState = record.State;
            _shownFileExists = File.Exists(record.FullPath);

            var grid = new Grid { ColumnSpacing = 10 };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var tile = new Border
            {
                Width = 36,
                Height = 36,
                CornerRadius = new CornerRadius(8),
                Background = Palette.AccentSubtle,
                VerticalAlignment = VerticalAlignment.Top,
                Child = Fluent.Icon("\uE896", 16, Palette.AccentText)
            };
            Grid.SetColumn(tile, 0);
            grid.Children.Add(tile);

            var info = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
            info.Children.Add(Fluent.Text(record.FileName, 14, FontWeights.SemiBold, Palette.TextPrimary, ellipsis: true));
            info.Children.Add(Fluent.Caption(record.Url, ellipsis: true));
            _statusText = Fluent.Caption("");
            info.Children.Add(_statusText);

            _progress = new ProgressBar
            {
                Height = 4,
                Minimum = 0,
                Maximum = 100,
                Width = 300,
                HorizontalAlignment = HorizontalAlignment.Left,
                Foreground = Palette.Accent,
                Margin = new Thickness(0, 4, 0, 2),
                Visibility = Visibility.Collapsed
            };
            info.Children.Add(_progress);
            Grid.SetColumn(info, 1);
            grid.Children.Add(info);

            _actions = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 4,
                VerticalAlignment = VerticalAlignment.Center
            };
            Grid.SetColumn(_actions, 2);
            grid.Children.Add(_actions);

            Root = Fluent.Card(grid, padding: 10);
            UpdateVisuals();
            RebuildActions();
        }

        public Border Root { get; }

        public void Update(DownloadRecord record)
        {
            _record = record;
            var stateChanged = _shownState != record.State;
            // Progress updates arrive many times per second; check the disk only
            // when the state changes.
            var fileExists = stateChanged ? File.Exists(record.FullPath) : _shownFileExists;
            UpdateVisuals();
            if (stateChanged || _shownFileExists != fileExists)
            {
                _shownState = record.State;
                _shownFileExists = fileExists;
                RebuildActions();
            }
        }

        private void UpdateVisuals()
        {
            var record = _record;
            var received = Fluent.FormatBytes(record.BytesReceived);
            var total = record.TotalBytes > 0 ? Fluent.FormatBytes(record.TotalBytes) : "";
            _statusText.Text = record.State switch
            {
                DownloadState.InProgress => record.TotalBytes > 0
                    ? $"Downloading… {received} of {total} ({record.Progress * 100:0}%)"
                    : $"Downloading… {received}",
                DownloadState.Paused => record.TotalBytes > 0
                    ? $"Paused • {received} of {total}"
                    : $"Paused • {received}",
                DownloadState.Completed => $"Completed • {Fluent.FormatBytes(record.TotalBytes > 0 ? record.TotalBytes : record.BytesReceived)} • {Fluent.FormatRelativeTime(record.CompletedAt ?? record.StartedAt)}",
                DownloadState.Interrupted => $"Interrupted • {received}{(total.Length > 0 ? " of " + total : "")}",
                _ => "Cancelled"
            };

            if (record.State is DownloadState.InProgress or DownloadState.Paused)
            {
                _progress.Visibility = Visibility.Visible;
                _progress.IsIndeterminate = record.State == DownloadState.InProgress && record.TotalBytes <= 0;
                _progress.Value = record.Progress * 100;
            }
            else
            {
                _progress.Visibility = Visibility.Collapsed;
            }
        }

        private void RebuildActions()
        {
            _actions.Children.Clear();
            var record = _record;
            // Pause, resume, and cancel need a running WebView2 download operation.
            // Records from an earlier session have none, so they only offer remove.
            var active = _page._context.HasActiveDownload(record.Id);

            if (active && record.State == DownloadState.InProgress)
            {
                _actions.Children.Add(Fluent.IconButton("\uE769", "Pause download", async (_, _) => await ActAsync(DownloadAction.Pause), 14, 32, 32));
                _actions.Children.Add(Fluent.IconButton("\uE711", "Cancel download", async (_, _) => await ActAsync(DownloadAction.Cancel), 14, 32, 32));
            }
            else if (active && record.State is DownloadState.Paused or DownloadState.Interrupted)
            {
                _actions.Children.Add(Fluent.IconButton("\uE768", "Resume download", async (_, _) => await ActAsync(DownloadAction.Resume), 14, 32, 32));
                _actions.Children.Add(Fluent.IconButton("\uE711", "Cancel download", async (_, _) => await ActAsync(DownloadAction.Cancel), 14, 32, 32));
            }
            else
            {
                if (record.State == DownloadState.Completed && File.Exists(record.FullPath))
                {
                    var open = Fluent.SecondaryButton("Open", (_, _) => OpenFile(), glyph: "\uE8A7");
                    open.Padding = new Thickness(10, 6, 10, 6);
                    open.MinHeight = 30;
                    _actions.Children.Add(open);
                }
                _actions.Children.Add(Fluent.IconButton("\uE74D", "Remove from list", async (_, _) =>
                {
                    try
                    {
                        await _page._context.RemoveDownloadAsync(record.Id);
                        _page.Refresh();
                    }
                    catch (Exception ex)
                    {
                        _page._context.Notify("Could not remove download: " + ex.Message, NoticeKind.Error);
                    }
                }, 14, 32, 32));
            }
        }

        private async Task ActAsync(DownloadAction action)
        {
            try
            {
                await _page._context.DownloadActionAsync(_record.Id, action);
            }
            catch (Exception ex)
            {
                _page._context.Notify("Download action failed: " + ex.Message, NoticeKind.Error);
            }
        }

        private void OpenFile()
        {
            try
            {
                if (!File.Exists(_record.FullPath))
                {
                    _page._context.Notify("The file was moved or deleted.", NoticeKind.Warning);
                    return;
                }
                Process.Start(new ProcessStartInfo(_record.FullPath) { UseShellExecute = true });
            }
            catch (Exception ex)
            {
                _page._context.Notify("Could not open the file: " + ex.Message, NoticeKind.Error);
            }
        }
    }
}
