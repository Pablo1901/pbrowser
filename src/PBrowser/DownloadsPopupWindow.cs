using System.Diagnostics;
using Microsoft.UI;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using PBrowser.Core.Models;
using PBrowser.Core.Services;
using PBrowser.Ui;
using PBrowser.Views;
using Windows.ApplicationModel.DataTransfer;
using Windows.Foundation;
using Windows.Graphics;
using Windows.Storage;

namespace PBrowser;

/// <summary>
/// A small window that lists recent downloads. It opens below the button that
/// opened it and closes when it loses focus. Each finished file can be opened,
/// shown in its folder, or dragged out to another app or folder.
/// </summary>
public sealed class DownloadsPopupWindow : Window
{
    private const double WidthDip = 400;
    private const double MinHeightDip = 230;
    private const double MaxHeightDip = 470;
    private const double RowHeightDip = 64;
    private const int MaxRecent = 8;

    private readonly AppServices _services;
    private readonly Action _openDownloadsPage;
    private readonly Action<string, NoticeKind> _notify;
    private readonly double _scale;
    private readonly Grid _root = new();
    private readonly StackPanel _listPanel = new() { Spacing = 4 };
    private readonly Dictionary<string, DownloadPopupRow> _rows = new();
    private readonly List<DownloadRecord> _items;
    private RectInt32 _anchor;
    private int _widthPx;
    private int _heightPx;
    private bool _shown;
    private bool _dragging;
    private bool _closeAfterDrag;

    public DownloadsPopupWindow(
        AppServices services,
        RectInt32 anchorScreen,
        double scale,
        ElementTheme theme,
        Action openDownloadsPage,
        Action<string, NoticeKind> notify)
    {
        _services = services;
        _openDownloadsPage = openDownloadsPage;
        _notify = notify;
        _anchor = anchorScreen;
        _scale = scale > 0 ? scale : 1.0;
        _items = services.Downloads.Items.Take(MaxRecent).Select(d => d.Clone()).ToList();

        Title = "Downloads";
        _root.RequestedTheme = theme;
        _root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        _root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var header = new StackPanel { Spacing = 2, Margin = new Thickness(16, 12, 16, 8) };
        header.Children.Add(Fluent.Strong("Recent downloads", 15, Palette.TextPrimary));
        header.Children.Add(Fluent.Caption("Drag a file out to copy it to another app or folder.", wrap: true));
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
        footer.Children.Add(CreateLinkButton("\uE896", "Downloads page", () =>
        {
            Close();
            _openDownloadsPage();
        }));
        footer.Children.Add(CreateLinkButton("\uE8B7", "Open downloads folder", OpenDownloadsFolder));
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
                if (!_shown)
                    return;
                // Keep the window alive while a file is dragged out. Closing the
                // drag source can cancel the drop.
                if (_dragging)
                {
                    _closeAfterDrag = true;
                    return;
                }
                Close();
                return;
            }
            _shown = true;
        };
    }

    /// <summary>Plays a short fade and slide so the window catches the eye.</summary>
    public void PlayEntranceAnimation()
    {
        if (!_root.IsLoaded)
        {
            void OnLoaded(object sender, RoutedEventArgs e)
            {
                _root.Loaded -= OnLoaded;
                StartEntranceAnimation();
            }
            _root.Loaded += OnLoaded;
            return;
        }
        StartEntranceAnimation();
    }

    private void StartEntranceAnimation()
    {
        if (_root.RenderTransform is not TranslateTransform transform)
        {
            transform = new TranslateTransform();
            _root.RenderTransform = transform;
        }
        try
        {
            _root.Opacity = 0;
            transform.Y = -10;
            var duration = new Duration(TimeSpan.FromMilliseconds(190));
            var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
            var storyboard = new Storyboard();
            var fade = new DoubleAnimation { From = 0, To = 1, Duration = duration, EasingFunction = ease };
            Storyboard.SetTarget(fade, _root);
            Storyboard.SetTargetProperty(fade, "Opacity");
            var slide = new DoubleAnimation { From = -10, To = 0, Duration = duration, EasingFunction = ease };
            Storyboard.SetTarget(slide, transform);
            Storyboard.SetTargetProperty(slide, "Y");
            storyboard.Children.Add(fade);
            storyboard.Children.Add(slide);
            storyboard.Begin();
        }
        catch
        {
            _root.Opacity = 1;
            transform.Y = 0;
        }
    }

    /// <summary>Updates a recent item in place while a download is running.</summary>
    public void UpdateDownload(DownloadRecord record)
    {
        var index = _items.FindIndex(d => d.Id == record.Id);
        if (index < 0)
        {
            _items.Insert(0, record.Clone());
            if (_items.Count > MaxRecent)
                _items.RemoveRange(MaxRecent, _items.Count - MaxRecent);
            Refresh();
            return;
        }
        _items[index] = record.Clone();
        if (_rows.TryGetValue(record.Id, out var row))
            row.Update(record);
        else
            Refresh();
    }

    private void Refresh()
    {
        _rows.Clear();
        _listPanel.Children.Clear();
        if (_items.Count == 0)
        {
            var empty = new StackPanel
            {
                Spacing = 4,
                Margin = new Thickness(12, 20, 12, 20),
                HorizontalAlignment = HorizontalAlignment.Center
            };
            var title = Fluent.Strong("No downloads yet", 13, Palette.TextPrimary);
            title.HorizontalAlignment = HorizontalAlignment.Center;
            var hint = Fluent.Caption($"Files you download are saved to {_services.EffectiveDownloadsFolder}.", wrap: true);
            hint.TextAlignment = TextAlignment.Center;
            empty.Children.Add(title);
            empty.Children.Add(hint);
            _listPanel.Children.Add(empty);
            ResizeToRows(0);
            return;
        }

        foreach (var record in _items)
        {
            var row = new DownloadPopupRow(this, record);
            _rows[record.Id] = row;
            _listPanel.Children.Add(row.Root);
        }
        ResizeToRows(_items.Count);
    }

    private void ResizeToRows(int count)
    {
        var heightDip = count <= 0
            ? MinHeightDip
            : Math.Clamp(150 + count * RowHeightDip, MinHeightDip, MaxHeightDip);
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

    private void OpenDownloadsFolder()
    {
        try
        {
            var folder = _services.EffectiveDownloadsFolder;
            Directory.CreateDirectory(folder);
            Process.Start(new ProcessStartInfo("explorer.exe", $"\"{folder}\"") { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            _notify("Could not open the downloads folder: " + ex.Message, NoticeKind.Error);
        }
    }

    private void Notify(string message, NoticeKind kind) => _notify(message, kind);

    private void EndDrag()
    {
        _dragging = false;
        if (_closeAfterDrag)
        {
            _closeAfterDrag = false;
            Close();
        }
    }

    private async Task StartFileDragAsync(FrameworkElement handle, Microsoft.UI.Input.PointerPoint point)
    {
        _dragging = true;
        try
        {
            await handle.StartDragAsync(point);
        }
        catch
        {
            // Ignore drag failures.
        }
        finally
        {
            EndDrag();
        }
    }

    private void MoveToAnchor(int width, int height) =>
        PopupWindowChrome.MoveToAnchor(this, _anchor, _scale, width, height);

    private sealed class DownloadPopupRow
    {
        private readonly DownloadsPopupWindow _popup;
        private readonly TextBlock _statusText;
        private readonly StackPanel _actions;
        private DownloadRecord _record;
        private DownloadState _shownState;
        private bool _shownFileExists;

        public DownloadPopupRow(DownloadsPopupWindow popup, DownloadRecord record)
        {
            _popup = popup;
            _record = record;
            _shownState = record.State;
            _shownFileExists = record.State == DownloadState.Completed && File.Exists(record.FullPath);

            var grid = new Grid { ColumnSpacing = 8 };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var tile = new Border
            {
                Width = 30,
                Height = 30,
                CornerRadius = new CornerRadius(7),
                Background = Palette.AccentSubtle,
                VerticalAlignment = VerticalAlignment.Center,
                Child = Fluent.Icon("\uE896", 14, Palette.AccentText)
            };
            Grid.SetColumn(tile, 0);
            grid.Children.Add(tile);

            var info = new StackPanel { Spacing = 1, VerticalAlignment = VerticalAlignment.Center };
            info.Children.Add(Fluent.Text(record.FileName, 13, null, Palette.TextPrimary, ellipsis: true));
            _statusText = Fluent.Caption("", ellipsis: true);
            info.Children.Add(_statusText);
            Grid.SetColumn(info, 1);
            grid.Children.Add(info);

            _actions = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 2,
                VerticalAlignment = VerticalAlignment.Center
            };
            Grid.SetColumn(_actions, 2);
            grid.Children.Add(_actions);

            Root = Fluent.Card(grid, padding: 8, radius: 7);
            UpdateVisuals();
            RebuildActions();
        }

        public Border Root { get; }

        public void Update(DownloadRecord record)
        {
            _record = record;
            var stateChanged = _shownState != record.State;
            // Check the disk only when the download state changes.
            var exists = record.State == DownloadState.Completed &&
                (stateChanged ? File.Exists(record.FullPath) : _shownFileExists);
            var existsChanged = exists != _shownFileExists;
            _shownState = record.State;
            _shownFileExists = exists;
            UpdateVisuals();
            if (stateChanged || existsChanged)
                RebuildActions();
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
                DownloadState.Paused => "Paused",
                DownloadState.Completed => _shownFileExists
                    ? $"Completed • {Fluent.FormatBytes(record.TotalBytes > 0 ? record.TotalBytes : record.BytesReceived)} • {Fluent.FormatRelativeTime(record.CompletedAt ?? record.StartedAt)}"
                    : "File moved or deleted",
                DownloadState.Interrupted => $"Interrupted • {received}",
                _ => "Cancelled"
            };
        }

        private void RebuildActions()
        {
            _actions.Children.Clear();
            if (_record.State != DownloadState.Completed || !_shownFileExists)
                return;

            var open = Fluent.SecondaryButton("Open", (_, _) => OpenFile(), glyph: "\uE8A7");
            open.Padding = new Thickness(8, 4, 8, 4);
            open.MinHeight = 28;
            open.Height = 28;
            _actions.Children.Add(open);

            var folder = Fluent.IconButton("\uE8B7", "Show in folder", (_, _) => ShowInFolder(), 14, 28, 28);
            _actions.Children.Add(folder);

            _actions.Children.Add(CreateDragHandle());
        }

        private FrameworkElement CreateDragHandle()
        {
            var handle = new Border
            {
                Width = 26,
                Height = 28,
                CornerRadius = new CornerRadius(6),
                Background = Palette.SubtleFill,
                VerticalAlignment = VerticalAlignment.Center,
                CanDrag = true,
                Child = Fluent.Icon("\uE76F", 13, Palette.TextSecondary)
            };
            ToolTipService.SetToolTip(handle, "Drag file out");

            handle.DragStarting += async (_, e) =>
            {
                var deferral = e.GetDeferral();
                try
                {
                    var path = _record.FullPath;
                    if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
                    {
                        e.Cancel = true;
                        return;
                    }
                    var file = await StorageFile.GetFileFromPathAsync(path);
                    e.Data.SetStorageItems(new IStorageItem[] { file });
                    e.Data.RequestedOperation = DataPackageOperation.Copy;
                    e.AllowedOperations = DataPackageOperation.Copy;
                }
                catch
                {
                    e.Cancel = true;
                }
                finally
                {
                    deferral.Complete();
                }
            };
            handle.DropCompleted += (_, _) => _popup.EndDrag();

            // WinUI 3 does not start a drag on this container through CanDrag
            // alone, so start it manually once the pointer moves.
            var dragAnchor = new Point();
            var dragStarted = false;
            PointerEventHandler? moved = null;
            PointerEventHandler? released = null;
            moved = (_, e) =>
            {
                if (dragStarted)
                    return;
                var current = e.GetCurrentPoint(handle);
                if (Math.Abs(current.Position.X - dragAnchor.X) < 4 &&
                    Math.Abs(current.Position.Y - dragAnchor.Y) < 4)
                    return;
                dragStarted = true;
                if (moved is not null)
                    handle.PointerMoved -= moved;
                if (released is not null)
                    handle.PointerReleased -= released;
                _ = _popup.StartFileDragAsync(handle, current);
            };
            released = (_, _) =>
            {
                if (moved is not null)
                    handle.PointerMoved -= moved;
                if (released is not null)
                    handle.PointerReleased -= released;
            };
            handle.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler((_, e) =>
            {
                var point = e.GetCurrentPoint(handle);
                if (!point.Properties.IsLeftButtonPressed)
                    return;
                dragAnchor = point.Position;
                dragStarted = false;
                if (moved is not null)
                    handle.PointerMoved += moved;
                if (released is not null)
                    handle.PointerReleased += released;
            }), true);
            handle.PointerCanceled += (_, _) =>
            {
                if (moved is not null)
                    handle.PointerMoved -= moved;
                if (released is not null)
                    handle.PointerReleased -= released;
            };
            return handle;
        }

        private void OpenFile()
        {
            try
            {
                if (!File.Exists(_record.FullPath))
                {
                    _popup.Notify("The file was moved or deleted.", NoticeKind.Warning);
                    return;
                }
                Process.Start(new ProcessStartInfo(_record.FullPath) { UseShellExecute = true });
            }
            catch (Exception ex)
            {
                _popup.Notify("Could not open the file: " + ex.Message, NoticeKind.Error);
            }
        }

        private void ShowInFolder()
        {
            try
            {
                var path = _record.FullPath;
                if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
                {
                    _popup.Notify("The file was moved or deleted.", NoticeKind.Warning);
                    return;
                }
                Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{path}\"") { UseShellExecute = true });
            }
            catch (Exception ex)
            {
                _popup.Notify("Could not open the folder: " + ex.Message, NoticeKind.Error);
            }
        }
    }
}
