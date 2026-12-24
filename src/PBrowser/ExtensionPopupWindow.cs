using System.Globalization;
using System.Text.Json;
using Microsoft.UI;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.Web.WebView2.Core;
using PBrowser.Core.Models;
using PBrowser.Core.Services;
using PBrowser.Ui;
using Windows.Graphics;

namespace PBrowser;

/// <summary>
/// A small window that shows an extension popup page through WebView2. The
/// window opens below the button that opened it and closes when it loses focus.
/// </summary>
public sealed class ExtensionPopupWindow : Window
{
    private const double DefaultWidthDip = 360;
    private const double DefaultHeightDip = 420;
    private const double MinWidthDip = 220;
    private const double MaxWidthDip = 560;
    private const double MinHeightDip = 120;
    private const double MaxHeightDip = 600;

    private readonly AppServices _services;
    private readonly string _extensionId;
    private readonly string _url;
    private readonly Action<string> _openInNewTab;
    private readonly double _scale;
    private readonly Grid _root = new();
    private readonly WebView2 _webView = new()
    {
        HorizontalAlignment = HorizontalAlignment.Stretch,
        VerticalAlignment = VerticalAlignment.Stretch
    };
    private readonly TextBlock _status;
    private RectInt32 _anchor;
    private int _widthPx;
    private int _heightPx;
    private bool _shown;

    public ExtensionPopupWindow(
        AppServices services,
        string extensionId,
        string url,
        RectInt32 anchorScreen,
        double scale,
        Action<string> openInNewTab)
    {
        _services = services;
        _extensionId = extensionId;
        _url = url;
        _openInNewTab = openInNewTab;
        _anchor = anchorScreen;
        _scale = scale > 0 ? scale : 1.0;

        Title = "Extension";
        _root.Background = Palette.SolidBackground;
        _webView.DefaultBackgroundColor = Colors.Transparent;

        _status = Fluent.Text("Loading extension…", 13, null, Palette.TextSecondary, wrap: true);
        _status.HorizontalAlignment = HorizontalAlignment.Center;
        _status.VerticalAlignment = VerticalAlignment.Center;
        _status.TextAlignment = TextAlignment.Center;
        _status.Margin = new Thickness(18);
        _status.Visibility = Visibility.Collapsed;

        _root.Children.Add(_webView);
        _root.Children.Add(_status);

        Content = new Border
        {
            Background = Palette.SolidBackground,
            BorderBrush = Palette.CardStroke,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(0),
            Child = _root
        };

        try { AppWindow.IsShownInSwitchers = false; } catch { }
        try
        {
            if (AppWindow.Presenter is OverlappedPresenter presenter)
            {
                presenter.IsResizable = false;
                presenter.IsMaximizable = false;
                presenter.IsMinimizable = false;
                presenter.SetBorderAndTitleBar(true, false);
            }
        }
        catch
        {
            // Keep the default presenter when it cannot be changed.
        }

        _widthPx = (int)Math.Round(DefaultWidthDip * _scale);
        _heightPx = (int)Math.Round(DefaultHeightDip * _scale);
        MoveToAnchor(_widthPx, _heightPx);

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
        Closed += (_, _) =>
        {
            try { _webView.Close(); } catch { }
        };
    }

    public async Task InitializeAsync()
    {
        try
        {
            var environment = await _services.GetEnvironmentAsync();
            var profile = _services.Settings.Current.ActiveProfile;
            if (profile.Id.Equals(BrowserSettings.DefaultProfileId, StringComparison.OrdinalIgnoreCase))
            {
                await _webView.EnsureCoreWebView2Async(environment);
            }
            else
            {
                var options = environment.CreateCoreWebView2ControllerOptions();
                options.ProfileName = "pb-" + profile.Id;
                await _webView.EnsureCoreWebView2Async(environment, options);
            }

            var core = _webView.CoreWebView2;
            if (core is null)
                return;
            var settings = core.Settings;
            settings.AreDefaultScriptDialogsEnabled = true;
            settings.AreDefaultContextMenusEnabled = true;
            settings.AreDevToolsEnabled = true;
            settings.IsStatusBarEnabled = false;
            settings.AreBrowserAcceleratorKeysEnabled = true;
            settings.IsZoomControlEnabled = true;
            core.NewWindowRequested += OnNewWindowRequested;
            core.NavigationStarting += OnNavigationStarting;
            core.NavigationCompleted += OnNavigationCompleted;
            try
            {
                core.Profile.PreferredColorScheme = _services.Settings.Current.ForceDarkMode
                    ? CoreWebView2PreferredColorScheme.Dark
                    : CoreWebView2PreferredColorScheme.Auto;
            }
            catch
            {
                // Keep the default color scheme.
            }
            core.Navigate(_url);
        }
        catch (Exception ex)
        {
            ShowStatus("Could not open the extension popup: " + ex.Message);
        }
    }

    private void OnNewWindowRequested(CoreWebView2 sender, CoreWebView2NewWindowRequestedEventArgs args)
    {
        var uri = args.Uri ?? "";
        args.Handled = true;
        if (uri.Length == 0)
            return;
        _openInNewTab(uri);
        Close();
    }

    private bool IsOwnExtensionUrl(string uri)
    {
        var prefix = "chrome-extension://" + _extensionId.ToLowerInvariant();
        return uri.Equals(prefix, StringComparison.OrdinalIgnoreCase) ||
            uri.StartsWith(prefix + "/", StringComparison.OrdinalIgnoreCase);
    }

    private void OnNavigationStarting(CoreWebView2 sender, CoreWebView2NavigationStartingEventArgs args)
    {
        var uri = args.Uri ?? "";
        if (uri.Length == 0 || uri.StartsWith("about:", StringComparison.OrdinalIgnoreCase) || IsOwnExtensionUrl(uri))
            return;
        if (uri.StartsWith("chrome-extension://", StringComparison.OrdinalIgnoreCase) ||
            UrlHelper.IsHttpUrl(uri) ||
            uri.StartsWith("file:", StringComparison.OrdinalIgnoreCase))
        {
            args.Cancel = true;
            _openInNewTab(uri);
            Close();
        }
    }

    private async void OnNavigationCompleted(CoreWebView2 sender, CoreWebView2NavigationCompletedEventArgs args)
    {
        if (!args.IsSuccess)
        {
            ShowStatus("This extension page could not load.");
            return;
        }
        try { _webView.Focus(FocusState.Programmatic); } catch { }
        await ResizeToContentAsync(sender);
    }

    private async Task ResizeToContentAsync(CoreWebView2 core)
    {
        try
        {
            const string script =
                "(function(){var d=document.documentElement,b=document.body;" +
                "var r=b&&b.getBoundingClientRect?b.getBoundingClientRect():null;" +
                "var w=Math.ceil(Math.max(b?b.scrollWidth:0,r?r.width:0,d?d.scrollWidth:0));" +
                "var h=Math.ceil(Math.max(b?b.scrollHeight:0,r?r.height:0));" +
                "return w+','+h;})()";
            var result = await core.ExecuteScriptAsync(script);
            var text = JsonSerializer.Deserialize<string>(result) ?? "";
            var parts = text.Split(',');
            if (parts.Length != 2 ||
                !double.TryParse(parts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out var width) ||
                !double.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var height))
                return;

            var widthDip = Math.Clamp(width, MinWidthDip, MaxWidthDip);
            var heightDip = Math.Clamp(height, MinHeightDip, MaxHeightDip);
            var widthPx = (int)Math.Round(widthDip * _scale);
            var heightPx = (int)Math.Round(heightDip * _scale);
            widthPx = Math.Max(widthPx, 1);
            heightPx = Math.Max(heightPx, 1);
            if (Math.Abs(widthPx - _widthPx) < 4 && Math.Abs(heightPx - _heightPx) < 4)
                return;
            _widthPx = widthPx;
            _heightPx = heightPx;
            MoveToAnchor(widthPx, heightPx);
        }
        catch
        {
            // Keep the default popup size when the page size cannot be read.
        }
    }

    private void ShowStatus(string message)
    {
        _status.Text = message;
        _status.Visibility = Visibility.Visible;
        _webView.Visibility = Visibility.Collapsed;
    }

    private void MoveToAnchor(int width, int height)
    {
        try
        {
            var center = new PointInt32(
                _anchor.X + Math.Max(1, _anchor.Width) / 2,
                _anchor.Y + Math.Max(1, _anchor.Height) / 2);
            var display = DisplayArea.GetFromPoint(center, DisplayAreaFallback.Primary);
            var work = display.WorkArea;
            var gap = (int)Math.Round(6 * _scale);
            var margin = (int)Math.Round(8 * _scale);

            var x = _anchor.X + _anchor.Width / 2 - width / 2;
            var y = _anchor.Y + _anchor.Height + gap;
            x = Math.Clamp(x, work.X + margin, Math.Max(work.X + margin, work.X + work.Width - width - margin));
            if (y + height > work.Y + work.Height - margin)
                y = Math.Max(work.Y + margin, _anchor.Y - height - gap);
            y = Math.Clamp(y, work.Y + margin, Math.Max(work.Y + margin, work.Y + work.Height - height - margin));
            AppWindow.MoveAndResize(new RectInt32(x, y, Math.Max(1, width), Math.Max(1, height)));
        }
        catch
        {
            // Keep the default window placement.
        }
    }
}
