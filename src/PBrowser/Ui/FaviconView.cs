using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using PBrowser.Core.Services;

namespace PBrowser.Ui;

/// <summary>
/// Shows the real website icon for a site (from the local icon cache or the
/// icon service) and falls back to a colored letter tile while the icon loads
/// or when no icon is available.
/// </summary>
public sealed class FaviconView : UserControl
{
    private readonly Grid _host = new();
    private readonly Image _image;
    private Border? _fallback;
    private string _siteUrl = "";
    private int _request;

    public FaviconView(double size = 28)
    {
        _image = new Image
        {
            Width = size,
            Height = size,
            Stretch = Stretch.Uniform,
            Visibility = Visibility.Collapsed
        };
        _image.ImageFailed += (_, _) =>
        {
            _image.Visibility = Visibility.Collapsed;
            if (_fallback is not null)
                _fallback.Visibility = Visibility.Visible;
        };
        _host.Children.Add(_image);
        Width = size;
        Height = size;
        HorizontalAlignment = HorizontalAlignment.Center;
        VerticalAlignment = VerticalAlignment.Center;
        IsTabStop = false;
        Content = _host;
    }

    /// <summary>Shows the icon for the site of <paramref name="url"/>.</summary>
    public void SetSite(string title, string url)
    {
        var size = Width > 0 ? Width : 28;
        _siteUrl = url ?? "";
        var request = ++_request;
        _image.Visibility = Visibility.Collapsed;
        ShowFallback(title, _siteUrl, size);

        if (!UrlHelper.IsHttpUrl(_siteUrl))
            return;

        var store = App.Current.Services.Favicons;
        var cached = store.FindCachedFile(_siteUrl);
        if (cached is not null)
        {
            if (!TryShowFile(cached, size))
                ShowFallback(title, _siteUrl, size);
            return;
        }
        _ = LoadAsync(store, _siteUrl, request, size);
    }

    private void ShowFallback(string title, string url, double size)
    {
        var tile = Fluent.Tile(title, url, size);
        if (_fallback is not null && _host.Children.Contains(_fallback))
            _host.Children.Remove(_fallback);
        _fallback = tile;
        _host.Children.Insert(0, tile);
        _image.Visibility = Visibility.Collapsed;
    }

    private bool TryShowFile(string path, double size)
    {
        try
        {
            var bitmap = new BitmapImage { DecodePixelWidth = Math.Max(16, (int)Math.Round(size * 2)) };
            bitmap.UriSource = new Uri(Path.GetFullPath(path));
            _image.Source = bitmap;
            _image.Visibility = Visibility.Visible;
            if (_fallback is not null)
                _fallback.Visibility = Visibility.Collapsed;
            return true;
        }
        catch
        {
            return false;
        }
    }

    private async Task LoadAsync(FaviconStore store, string url, int request, double size)
    {
        string? path = null;
        try
        {
            path = await store.GetOrFetchAsync(url);
        }
        catch { }

        if (path is null || request != _request || !string.Equals(_siteUrl, url, StringComparison.Ordinal))
            return;

        if (!TryShowFile(path, size) && _fallback is not null)
            _fallback.Visibility = Visibility.Visible;
    }
}
