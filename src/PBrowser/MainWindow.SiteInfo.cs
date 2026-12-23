using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.Web.WebView2.Core;
using PBrowser.Core.Services;
using PBrowser.Ui;
using PBrowser.Views;

namespace PBrowser;

// Site information panel from the lock icon in the address bar: connection
// security, cookies, and per-site permissions.
public sealed partial class MainWindow
{
    private static readonly (CoreWebView2PermissionKind Kind, string Label, string Description)[] SitePermissionKinds =
    {
        (CoreWebView2PermissionKind.Camera, "Camera", "Use the camera"),
        (CoreWebView2PermissionKind.Microphone, "Microphone", "Use the microphone"),
        (CoreWebView2PermissionKind.Geolocation, "Location", "Know your location"),
        (CoreWebView2PermissionKind.Notifications, "Notifications", "Show notifications"),
        (CoreWebView2PermissionKind.ClipboardRead, "Clipboard", "Read the clipboard"),
        (CoreWebView2PermissionKind.OtherSensors, "Motion sensors", "Use motion sensors"),
        (CoreWebView2PermissionKind.MultipleAutomaticDownloads, "Automatic downloads", "Download several files")
    };

    private async Task ShowSiteInfoAsync()
    {
        try
        {
            var tab = _activeTab;
            var url = _openHub is not null ? "" : tab?.Url ?? "";
            var panel = new StackPanel { Spacing = 14, Width = 380 };

            if (tab is not { Kind: BrowserTabKind.Web } || string.IsNullOrWhiteSpace(url) || !UrlHelper.IsHttpUrl(url))
            {
                panel.Children.Add(Fluent.Strong("PBrowser page", 14, Palette.TextPrimary));
                panel.Children.Add(Fluent.Caption("This is a built-in or local page. It has no site cookies or permissions.", wrap: true));
                ShowSiteInfoFlyout(panel);
                return;
            }

            // Connection header.
            var secure = url.StartsWith("https://", StringComparison.OrdinalIgnoreCase);
            var host = UrlHelper.GetHost(url);
            var header = new Grid { ColumnSpacing = 10 };
            header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            var lockIcon = Fluent.Icon(secure ? "\uE72E" : "\uE785", 22, secure ? Palette.Success : Palette.Warning);
            lockIcon.VerticalAlignment = VerticalAlignment.Top;
            lockIcon.Margin = new Thickness(0, 2, 0, 0);
            header.Children.Add(lockIcon);
            var headerText = new StackPanel { Spacing = 2 };
            headerText.Children.Add(Fluent.Strong(secure ? "Connection is secure" : "Connection is not secure", 14, Palette.TextPrimary));
            headerText.Children.Add(Fluent.Caption(
                secure
                    ? "Your information is sent to this site privately with HTTPS."
                    : "This site uses HTTP. Information you send can be read or changed by others.",
                wrap: true));
            Grid.SetColumn(headerText, 1);
            header.Children.Add(headerText);
            panel.Children.Add(header);
            panel.Children.Add(Fluent.Caption("Site: " + host, wrap: true));

            // Cookies and site data.
            panel.Children.Add(Fluent.Divider());
            panel.Children.Add(Fluent.Strong("Cookies and site data", 13, Palette.TextPrimary));
            var cookieText = Fluent.Caption("Checking cookies…", wrap: true);
            panel.Children.Add(cookieText);

            var origin = UrlHelper.GetOrigin(url);
            var cookieUri = origin.EndsWith('/') ? origin : origin + "/";
            var core = tab.WebView?.CoreWebView2;
            var clearCookies = Fluent.SecondaryButton("Clear cookies for this site", (_, _) => { }, glyph: "\uE74D");
            clearCookies.IsEnabled = false;

            async Task RefreshCookiesAsync()
            {
                if (core is null)
                {
                    cookieText.Text = "Cookies are not available for this page.";
                    clearCookies.IsEnabled = false;
                    return;
                }
                try
                {
                    var cookies = await core.CookieManager.GetCookiesAsync(cookieUri);
                    var count = cookies?.Count ?? 0;
                    cookieText.Text = count == 0
                        ? "No cookies are stored for this site."
                        : $"{count} cookie{(count == 1 ? "" : "s")} stored for this site.";
                    clearCookies.IsEnabled = count > 0;
                }
                catch
                {
                    cookieText.Text = "The cookie list is not available right now.";
                    clearCookies.IsEnabled = false;
                }
            }

            clearCookies.Click += async (_, _) =>
            {
                if (core is null)
                    return;
                try
                {
                    var cookies = await core.CookieManager.GetCookiesAsync(cookieUri);
                    foreach (var cookie in cookies ?? Array.Empty<CoreWebView2Cookie>())
                    {
                        try { core.CookieManager.DeleteCookie(cookie); } catch { }
                    }
                    ShowNotice($"Cleared cookies for {host}", NoticeKind.Informational);
                }
                catch (Exception ex)
                {
                    ShowNotice("Could not clear cookies: " + ex.Message, NoticeKind.Error);
                }
                await RefreshCookiesAsync();
            };
            panel.Children.Add(clearCookies);

            // Permissions.
            panel.Children.Add(Fluent.Divider());
            panel.Children.Add(Fluent.Strong("Permissions", 13, Palette.TextPrimary));
            panel.Children.Add(Fluent.Caption(
                "Turn a permission on to allow it for this site, or off to block it. Changes apply the next time the site asks.",
                wrap: true));

            Flyout? flyout = null;
            var permissionPanel = new StackPanel { Spacing = 4 };
            foreach (var item in SitePermissionKinds)
            {
                var row = new Grid { ColumnSpacing = 10, Padding = new Thickness(0, 3, 0, 3) };
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                var text = new StackPanel { Spacing = 0, VerticalAlignment = VerticalAlignment.Center };
                text.Children.Add(Fluent.Text(item.Label, 12, Microsoft.UI.Text.FontWeights.SemiBold, Palette.TextPrimary));
                text.Children.Add(Fluent.Caption(item.Description));
                row.Children.Add(text);

                var toggle = new ToggleSwitch
                {
                    IsOn = _services.SitePermissions.Get(origin, item.Kind.ToString()) == true,
                    OnContent = "",
                    OffContent = "",
                    MinWidth = 0,
                    VerticalAlignment = VerticalAlignment.Center
                };
                ToolTipService.SetToolTip(toggle, $"{item.Label}: on allows this site, off blocks it");
                var kind = item.Kind;
                toggle.Toggled += (_, _) =>
                {
                    _services.SitePermissions.Set(origin, kind.ToString(), toggle.IsOn);
                    ShowNotice($"{GetPermissionLabel(kind)} {(toggle.IsOn ? "allowed" : "blocked")} for {host}", NoticeKind.Informational);
                };
                Grid.SetColumn(toggle, 1);
                row.Children.Add(toggle);
                permissionPanel.Children.Add(row);
            }
            panel.Children.Add(permissionPanel);

            var reset = Fluent.SecondaryButton("Reset permissions for this site", (_, _) =>
            {
                _services.SitePermissions.Reset(origin);
                try { flyout?.Hide(); } catch { }
                _ = ShowSiteInfoAsync();
            }, glyph: "\uE777");
            reset.HorizontalAlignment = HorizontalAlignment.Left;
            panel.Children.Add(reset);

            flyout = ShowSiteInfoFlyout(panel);
            await RefreshCookiesAsync();
        }
        catch (Exception ex)
        {
            CrashReporter.Report("Show site information", ex);
        }
    }

    private static string GetPermissionLabel(CoreWebView2PermissionKind kind)
    {
        foreach (var item in SitePermissionKinds)
        {
            if (item.Kind == kind)
                return item.Label;
        }
        return "Permission";
    }

    private Flyout ShowSiteInfoFlyout(FrameworkElement content)
    {
        var scroll = new ScrollViewer
        {
            Content = content,
            MaxHeight = 460,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
        };
        var flyout = new Flyout
        {
            Content = scroll,
            Placement = FlyoutPlacementMode.BottomEdgeAlignedLeft,
            ShouldConstrainToRootBounds = true
        };
        try
        {
            flyout.ShowAt(_securityButton);
        }
        catch
        {
            try { flyout.ShowAt(_addressBarHost); } catch { }
        }
        return flyout;
    }
}
