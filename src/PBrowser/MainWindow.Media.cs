using System.Globalization;
using System.Text.Json;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using PBrowser.Core.Services;
using PBrowser.Ui;
using Windows.Storage.Streams;

namespace PBrowser;

// Toolbar media control and the Windows media overlay (System Media Transport
// Controls). The injected media script in each page reports what is playing;
// the toolbar holds a single media icon that expands into a flyout with the
// cover art, title, artist, and controls. The Windows overlay gets the same
// title, artist, state, and buttons.
public sealed partial class MainWindow
{
    private const int MaxArtworkBytes = 3_000_000;
    private static readonly HttpClient ArtworkHttp = new() { Timeout = TimeSpan.FromSeconds(8) };

    private Button _mediaButton = null!;
    private FontIcon _mediaGlyph = null!;
    private Flyout _mediaFlyout = null!;
    private Border _mediaCoverHost = null!;
    private Image _mediaCover = null!;
    private FontIcon _mediaCoverFallback = null!;
    private TextBlock _mediaFlyoutTitle = null!;
    private TextBlock _mediaFlyoutArtist = null!;
    private TextBlock _mediaFlyoutAlbum = null!;
    private TextBlock _mediaFlyoutTime = null!;
    private FontIcon _mediaPlayGlyph = null!;
    private Button _mediaPrevButton = null!;
    private Button _mediaPlayButton = null!;
    private Button _mediaNextButton = null!;
    private HyperlinkButton _mediaShowTabButton = null!;
    private BrowserTab? _mediaTab;
    private SystemMediaBridge? _mediaBridge;
    private string _coverKey = "";
    private string _mediaUiSignature = "";
    private int _coverVersion;

    private Button BuildMediaControl()
    {
        _mediaGlyph = Fluent.Icon("\uE8D6", 16, Palette.TextPrimary);
        _mediaButton = Fluent.ToolbarButton((UIElement)_mediaGlyph, "Media controls", (_, _) => { }, 36, 34);
        _mediaButton.Visibility = Visibility.Collapsed;

        // Cover art with a music-note placeholder until an image is loaded.
        _mediaCoverFallback = Fluent.Icon("\uE8D6", 30, Palette.TextSecondary);
        _mediaCover = new Image
        {
            Stretch = Stretch.UniformToFill,
            Visibility = Visibility.Collapsed
        };
        var coverGrid = new Grid();
        coverGrid.Children.Add(_mediaCoverFallback);
        coverGrid.Children.Add(_mediaCover);
        _mediaCoverHost = new Border
        {
            Width = 84,
            Height = 84,
            CornerRadius = new CornerRadius(10),
            Background = Palette.CardBackgroundStrong,
            BorderBrush = Palette.CardStroke,
            BorderThickness = new Thickness(1),
            VerticalAlignment = VerticalAlignment.Top,
            Child = coverGrid
        };

        _mediaFlyoutTitle = Fluent.Text("", 14, FontWeights.SemiBold, Palette.TextPrimary, ellipsis: true);
        _mediaFlyoutArtist = Fluent.Text("", 12, null, Palette.TextSecondary, ellipsis: true);
        _mediaFlyoutAlbum = Fluent.Text("", 12, null, Palette.TextSecondary, ellipsis: true);
        _mediaFlyoutTime = Fluent.Text("", 11, null, Palette.TextTertiary);
        var details = new StackPanel
        {
            Spacing = 1,
            VerticalAlignment = VerticalAlignment.Center,
            MaxWidth = 180
        };
        details.Children.Add(_mediaFlyoutTitle);
        details.Children.Add(_mediaFlyoutArtist);
        details.Children.Add(_mediaFlyoutAlbum);
        details.Children.Add(_mediaFlyoutTime);

        var top = new Grid { ColumnSpacing = 12 };
        top.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        top.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        top.Children.Add(_mediaCoverHost);
        Grid.SetColumn(details, 1);
        top.Children.Add(details);

        _mediaPrevButton = Fluent.IconButton("\uE892", "Previous", (_, _) => _ = SendMediaCommandAsync("previous"), 13, 32, 32, 6, null, Palette.TextPrimary);
        _mediaPlayButton = Fluent.IconButton("\uE768", "Play", (_, _) => _ = SendMediaCommandAsync("toggle"), 14, 36, 36, 8, Palette.AccentSubtle, Palette.AccentText);
        _mediaPlayGlyph = (FontIcon)_mediaPlayButton.Content;
        _mediaNextButton = Fluent.IconButton("\uE893", "Next", (_, _) => _ = SendMediaCommandAsync("next"), 13, 32, 32, 6, null, Palette.TextPrimary);

        var controls = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 4,
            VerticalAlignment = VerticalAlignment.Center
        };
        controls.Children.Add(_mediaPrevButton);
        controls.Children.Add(_mediaPlayButton);
        controls.Children.Add(_mediaNextButton);

        _mediaShowTabButton = new HyperlinkButton
        {
            Content = "Show tab",
            FontSize = 12,
            Padding = new Thickness(6, 2, 0, 2),
            Foreground = Palette.AccentText,
            VerticalAlignment = VerticalAlignment.Center
        };
        _mediaShowTabButton.Click += (_, _) =>
        {
            var tab = _mediaTab ?? PickMediaTab();
            if (tab is not null && _tabs.Contains(tab))
            {
                try { _mediaFlyout.Hide(); } catch { }
                CloseHub();
                ActivateTab(tab);
            }
        };

        var bottom = new Grid { ColumnSpacing = 8, Margin = new Thickness(0, 2, 0, 0) };
        bottom.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        bottom.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        bottom.Children.Add(controls);
        Grid.SetColumn(_mediaShowTabButton, 1);
        bottom.Children.Add(_mediaShowTabButton);

        var panel = new StackPanel { Spacing = 10, Width = 300 };
        panel.Children.Add(top);
        panel.Children.Add(bottom);

        _mediaFlyout = new Flyout
        {
            Content = panel,
            Placement = FlyoutPlacementMode.BottomEdgeAlignedRight,
            ShouldConstrainToRootBounds = true
        };
        _mediaFlyout.Opening += (_, _) => UpdateMediaFlyout();
        _mediaButton.Flyout = _mediaFlyout;
        return _mediaButton;
    }

    /// <summary>
    /// Shows the media icon when a tab has media, and hides it when nothing is
    /// playing. The flyout stays closed until the user clicks the icon.
    /// </summary>
    private void UpdateMediaUi()
    {
        try
        {
            if (_mediaButton is null)
                return;
            var tab = PickMediaTab();
            if (tab is null || tab.Media is null)
            {
                _mediaTab = null;
                if (_mediaUiSignature.Length > 0 || _mediaButton.Visibility == Visibility.Visible)
                {
                    _mediaUiSignature = "";
                    _mediaButton.Visibility = Visibility.Collapsed;
                    _coverKey = "";
                    _coverVersion++;
                    SetCover(null);
                    try
                    {
                        if (_mediaFlyout is { IsOpen: true })
                            _mediaFlyout.Hide();
                    }
                    catch { }
                    UpdateWindowsMedia(null);
                }
                return;
            }

            var info = tab.Media;
            var signature = string.Join("|",
                tab.Id.ToString("N"), info.Title, info.Artist, info.Album, info.ArtworkUrl,
                info.IsPlaying ? "1" : "0", ((int)info.DurationSeconds).ToString(CultureInfo.InvariantCulture),
                info.CanNext ? "1" : "0", info.CanPrevious ? "1" : "0");
            var changed = !ReferenceEquals(tab, _mediaTab) || !string.Equals(signature, _mediaUiSignature, StringComparison.Ordinal);
            _mediaTab = tab;

            _mediaGlyph.Foreground = info.IsPlaying ? Palette.AccentText : Palette.TextPrimary;
            ToolTipService.SetToolTip(_mediaButton, string.IsNullOrWhiteSpace(info.Title) ? "Media controls" : "Now playing: " + info.Title);
            _mediaButton.Visibility = Visibility.Visible;
            if (changed)
            {
                _mediaUiSignature = signature;
                UpdateMediaFlyout();
                UpdateCover(info, tab);
                UpdateWindowsMedia(info);
            }
            else
            {
                // Position changes every second; only the time text and the
                // Windows timeline need an update, not the whole media UI.
                if (_mediaFlyout is { IsOpen: true })
                {
                    _mediaFlyoutTime.Text = info.DurationSeconds > 0
                        ? FormatMediaTime(info.PositionSeconds) + " / " + FormatMediaTime(info.DurationSeconds)
                        : "";
                }
                _mediaBridge?.UpdatePosition(info);
            }
        }
        catch
        {
            // The media control is an add-on; never let it break the toolbar.
        }
    }

    private void UpdateMediaFlyout()
    {
        try
        {
            var tab = _mediaTab ?? PickMediaTab();
            var info = tab?.Media;
            if (info is null)
                return;

            _mediaFlyoutTitle.Text = info.Title;
            _mediaFlyoutArtist.Text = !string.IsNullOrWhiteSpace(info.Artist)
                ? info.Artist
                : !string.IsNullOrWhiteSpace(info.Album) ? info.Album : "Now playing";
            _mediaFlyoutAlbum.Text = !string.IsNullOrWhiteSpace(info.Artist) && !string.IsNullOrWhiteSpace(info.Album)
                ? info.Album
                : "";
            _mediaFlyoutAlbum.Visibility = _mediaFlyoutAlbum.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
            _mediaFlyoutTime.Text = info.DurationSeconds > 0
                ? FormatMediaTime(info.PositionSeconds) + " / " + FormatMediaTime(info.DurationSeconds)
                : "";
            _mediaFlyoutTime.Visibility = _mediaFlyoutTime.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;

            _mediaPlayGlyph.Glyph = info.IsPlaying ? "\uE769" : "\uE768";
            ToolTipService.SetToolTip(_mediaPlayButton, info.IsPlaying ? "Pause" : "Play");
            _mediaPrevButton.IsEnabled = info.CanPrevious;
            _mediaPrevButton.Opacity = info.CanPrevious ? 1 : 0.35;
            _mediaNextButton.IsEnabled = info.CanNext;
            _mediaNextButton.Opacity = info.CanNext ? 1 : 0.35;
            _mediaShowTabButton.Visibility = tab is not null && _tabs.Contains(tab) ? Visibility.Visible : Visibility.Collapsed;
        }
        catch
        {
            // Keep the last values when the media state changes mid-update.
        }
    }

    private static string FormatMediaTime(double seconds)
    {
        if (double.IsNaN(seconds) || double.IsInfinity(seconds) || seconds < 0)
            seconds = 0;
        var total = (int)Math.Floor(seconds);
        return total >= 3600
            ? string.Format(CultureInfo.InvariantCulture, "{0}:{1:00}:{2:00}", total / 3600, (total % 3600) / 60, total % 60)
            : string.Format(CultureInfo.InvariantCulture, "{0}:{1:00}", total / 60, total % 60);
    }

    // ------------------------------------------------------------------
    // Cover art
    // ------------------------------------------------------------------

    private void UpdateCover(MediaSessionInfo info, BrowserTab tab)
    {
        var url = info.ArtworkUrl ?? "";
        var key = tab.Id.ToString("N") + "|" + url;
        if (string.Equals(key, _coverKey, StringComparison.Ordinal))
            return;
        _coverKey = key;
        var version = ++_coverVersion;
        if (url.Length == 0)
        {
            SetCover(null);
            return;
        }
        _ = LoadCoverAsync(url, tab, version);
    }

    private void SetCover(BitmapImage? image)
    {
        if (image is null)
        {
            _mediaCover.Source = null;
            _mediaCover.Visibility = Visibility.Collapsed;
            _mediaCoverFallback.Visibility = Visibility.Visible;
            return;
        }
        _mediaCover.Source = image;
        _mediaCover.Visibility = Visibility.Visible;
        _mediaCoverFallback.Visibility = Visibility.Collapsed;
    }

    private async Task LoadCoverAsync(string url, BrowserTab tab, int version)
    {
        try
        {
            byte[]? bytes = null;
            if (url.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
            {
                bytes = DecodeDataUrl(url);
            }
            else if (url.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || url.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            {
                bytes = await DownloadArtworkAsync(url);
            }
            // blob: artwork (and downloads blocked by the server) is fetched from
            // the page itself, where the blob URL and site cookies are valid.
            if (bytes is null || !IsImageData(bytes))
            {
                var fromPage = await FetchArtworkFromPageAsync(url, tab);
                bytes = DecodeDataUrl(fromPage) ?? bytes;
            }
            if (bytes is null || !IsImageData(bytes))
                return;
            var image = await CreateBitmapAsync(bytes);
            if (image is null || version != _coverVersion)
                return;
            SetCover(image);
        }
        catch
        {
            // Keep the music-note placeholder when the image cannot be loaded.
        }
    }

    private static async Task<byte[]?> DownloadArtworkAsync(string url)
    {
        try
        {
            using var response = await ArtworkHttp.GetAsync(url, HttpCompletionOption.ResponseHeadersRead);
            if (!response.IsSuccessStatusCode)
                return null;
            if (response.Content.Headers.ContentLength is long length && length > MaxArtworkBytes)
                return null;
            await using var stream = await response.Content.ReadAsStreamAsync();
            using var buffer = new MemoryStream();
            var chunk = new byte[8192];
            int read;
            while ((read = await stream.ReadAsync(chunk)) > 0)
            {
                if (buffer.Length + read > MaxArtworkBytes)
                    return null;
                buffer.Write(chunk, 0, read);
            }
            return buffer.ToArray();
        }
        catch
        {
            return null;
        }
    }

    private static async Task<string?> FetchArtworkFromPageAsync(string url, BrowserTab tab)
    {
        try
        {
            var core = tab.WebView?.CoreWebView2;
            if (core is null)
                return null;
            var raw = await core.ExecuteScriptAsync(BrowserScripts.BuildArtworkScript(url));
            if (string.IsNullOrWhiteSpace(raw))
                return null;
            var text = JsonSerializer.Deserialize<string>(raw);
            return string.IsNullOrWhiteSpace(text) ? null : text;
        }
        catch
        {
            return null;
        }
    }

    private static byte[]? DecodeDataUrl(string? dataUrl)
    {
        if (string.IsNullOrWhiteSpace(dataUrl) || !dataUrl.StartsWith("data:image/", StringComparison.OrdinalIgnoreCase))
            return null;
        if (dataUrl.Length > 4_500_000)
            return null;
        var comma = dataUrl.IndexOf(',');
        if (comma <= 0)
            return null;
        var meta = dataUrl[..comma];
        if (!meta.Contains(";base64", StringComparison.OrdinalIgnoreCase))
            return null;
        try
        {
            return Convert.FromBase64String(dataUrl[(comma + 1)..]);
        }
        catch (FormatException)
        {
            return null;
        }
    }

    private static bool IsImageData(byte[]? bytes)
    {
        if (bytes is null || bytes.Length < 4)
            return false;
        if (bytes[0] == 0x89 && bytes[1] == 0x50 && bytes[2] == 0x4E && bytes[3] == 0x47)
            return true; // PNG
        if (bytes[0] == 0xFF && bytes[1] == 0xD8 && bytes[2] == 0xFF)
            return true; // JPEG
        if (bytes[0] == (byte)'G' && bytes[1] == (byte)'I' && bytes[2] == (byte)'F')
            return true; // GIF
        if (bytes[0] == (byte)'B' && bytes[1] == (byte)'M')
            return true; // BMP
        if (bytes.Length >= 12 &&
            bytes[0] == (byte)'R' && bytes[1] == (byte)'I' && bytes[2] == (byte)'F' && bytes[3] == (byte)'F' &&
            bytes[8] == (byte)'W' && bytes[9] == (byte)'E' && bytes[10] == (byte)'B' && bytes[11] == (byte)'P')
        {
            return true; // WebP
        }
        return false;
    }

    private static async Task<BitmapImage?> CreateBitmapAsync(byte[] bytes)
    {
        using var stream = new InMemoryRandomAccessStream();
        using (var writer = new DataWriter(stream.GetOutputStreamAt(0)))
        {
            writer.WriteBytes(bytes);
            await writer.StoreAsync();
            await writer.FlushAsync();
            writer.DetachStream();
        }
        stream.Seek(0);
        var image = new BitmapImage();
        await image.SetSourceAsync(stream);
        return image;
    }

    // ------------------------------------------------------------------
    // Tab selection and commands
    // ------------------------------------------------------------------

    /// <summary>
    /// Picks the tab whose media is shown: a playing tab first, then the active
    /// tab, then a recently paused tab.
    /// </summary>
    private BrowserTab? PickMediaTab()
    {
        BrowserTab? playing = null;
        BrowserTab? paused = null;
        foreach (var tab in _tabs)
        {
            if (tab.Kind != BrowserTabKind.Web || tab.Media is null)
                continue;
            if (tab.Media.IsPlaying)
            {
                if (playing is null || tab.MediaUpdatedAt > playing.MediaUpdatedAt)
                    playing = tab;
            }
            else if (paused is null || tab.MediaUpdatedAt > paused.MediaUpdatedAt)
            {
                paused = tab;
            }
        }
        if (playing is not null)
            return playing;
        if (_activeTab is { Kind: BrowserTabKind.Web, Media: not null } active)
            return active;
        if (paused is not null && Environment.TickCount64 - paused.MediaUpdatedAt < 10 * 60 * 1000)
            return paused;
        return null;
    }

    private async Task SendMediaCommandAsync(string command)
    {
        try
        {
            var tab = _mediaTab ?? PickMediaTab();
            var core = tab is { Kind: BrowserTabKind.Web } ? tab.WebView?.CoreWebView2 : null;
            if (core is null)
                return;
            await core.ExecuteScriptAsync(BrowserScripts.BuildMediaCommandScript(command));
        }
        catch
        {
            // A page without media support ignores the command.
        }
    }

    private void EnsureMediaBridge()
    {
        if (_mediaBridge is not null)
            return;
        try
        {
            _mediaBridge = new SystemMediaBridge();
            _mediaBridge.CommandRequested += command =>
            {
                try
                {
                    _root.DispatcherQueue.TryEnqueue(() => _ = SendMediaCommandAsync(command));
                }
                catch { }
            };
        }
        catch
        {
            _mediaBridge = null;
        }
    }

    private void UpdateWindowsMedia(MediaSessionInfo? info)
    {
        if (info is null)
        {
            try { _mediaBridge?.Clear(); } catch { }
            return;
        }
        EnsureMediaBridge();
        try { _mediaBridge?.Update(info); } catch { }
    }
}
