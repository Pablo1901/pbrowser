using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.ApplicationModel.DataTransfer;
using Windows.Foundation;
using Windows.Storage;
using Windows.UI;
using Microsoft.UI.Xaml.Controls.Primitives;
using PBrowser.Core.Models;
using PBrowser.Core.Services;
using PBrowser.Ui;
using PBrowser.Views;
using PBrowser.Views.Pages;
using Windows.System;
using HubSection = PBrowser.Views.HubSection;

namespace PBrowser;

public sealed partial class MainWindow
{
    // ------------------------------------------------------------------
    // Tab lifecycle
    // ------------------------------------------------------------------

    private void CreateInitialTab(string? initialUrl)
    {
        RefreshBookmarksBar();
        ApplyPageFrame();
        var settings = _services.Settings.Current;

        // An address passed on the command line always wins.
        if (!_isPrivateWindow && !string.IsNullOrWhiteSpace(initialUrl) && UrlHelper.IsHttpUrl(initialUrl))
        {
            var explicitTab = CreateTabInternal(false);
            ActivateTab(explicitTab, focusAddress: false);
            _ = NavigateInTabAsync(explicitTab, UrlHelper.CanonicalizeHttpUrl(initialUrl!));
            return;
        }

        if (!_isPrivateWindow && settings.StartupBehavior == BrowserSettings.StartupContinue)
        {
            var urls = _services.Sessions.Load();
            if (urls.Count > 0)
            {
                var first = CreateTabInternal(false);
                ActivateTab(first, focusAddress: false);
                _ = NavigateInTabAsync(first, urls[0]);
                // Background tabs wait for their first activation before a
                // WebView is created, so a large session stays light.
                for (var i = 1; i < urls.Count; i++)
                    CreateDeferredTab(urls[i]);
                return;
            }
        }

        if (!_isPrivateWindow && settings.StartupBehavior == BrowserSettings.StartupOpenPage && UrlHelper.IsHttpUrl(settings.StartupUrl))
        {
            var pageTab = CreateTabInternal(false);
            ActivateTab(pageTab, focusAddress: false);
            _ = NavigateInTabAsync(pageTab, settings.StartupUrl);
            return;
        }

        var tab = CreateTabInternal(_isPrivateWindow);
        ActivateTab(tab, focusAddress: true);
    }

    private void NewTab()
    {
        CloseHub();
        var tab = CreateTabInternal(_isPrivateWindow);
        ActivateTab(tab, focusAddress: true);
    }

    private BrowserTab CreateTabInternal(bool isPrivate)
    {
        var tab = new BrowserTab
        {
            IsPrivate = isPrivate,
            Kind = BrowserTabKind.NewTab,
            Title = "New tab",
            Url = ""
        };
        BuildTabVisual(tab);
        _tabs.Add(tab);
        UpdateTabVisual(tab);
        UpdateTabStripAppearance();
        UpdateTitleBarPassthrough();
        ScheduleSessionSave();
        return tab;
    }

    /// <summary>Adds a web tab that loads when it is opened for the first time.</summary>
    private BrowserTab CreateDeferredTab(string url)
    {
        var tab = CreateTabInternal(false);
        tab.Kind = BrowserTabKind.Web;
        tab.Url = url;
        var host = UrlHelper.GetDisplayHost(url);
        tab.Title = host.Length > 0 ? host : "Loading…";
        tab.IsDeferredLoad = true;
        UpdateTabVisual(tab);
        UpdateTabStripAppearance();
        return tab;
    }

    private void ResumeDeferredTab(BrowserTab tab)
    {
        if (!tab.IsDeferredLoad)
            return;
        tab.IsDeferredLoad = false;
        if (tab.Kind == BrowserTabKind.Web && !string.IsNullOrWhiteSpace(tab.Url) && tab.WebView is null)
            _ = NavigateInTabAsync(tab, tab.Url);
    }

    /// <summary>Opens a web address in a new tab, in front or in the background.</summary>
    private BrowserTab OpenNewTab(string? url, bool background)
    {
        CloseHub();
        var tab = CreateTabInternal(_isPrivateWindow);
        if (!string.IsNullOrWhiteSpace(url))
        {
            if (background && _activeTab is not null)
            {
                tab.Kind = BrowserTabKind.Web;
                tab.Url = url;
                var host = UrlHelper.GetDisplayHost(url);
                tab.Title = host.Length > 0 ? host : "Loading…";
                tab.IsDeferredLoad = true;
                UpdateTabVisual(tab);
                UpdateTabStripAppearance();
                UpdateTitleBarPassthrough();
                return tab;
            }
            ActivateTab(tab, focusAddress: false);
            _ = NavigateInTabAsync(tab, url);
            return tab;
        }
        ActivateTab(tab, focusAddress: true);
        return tab;
    }

    /// <summary>Fills a newly created window with the single tab moved out of another window.</summary>
    internal void OpenTransferredTab(BrowserTabKind kind, string? url, SettingsSection section)
    {
        RefreshBookmarksBar();
        if (kind == BrowserTabKind.Settings)
        {
            OpenSettingsTab(section);
            return;
        }

        var tab = CreateTabInternal(_isPrivateWindow);
        ActivateTab(tab, focusAddress: kind == BrowserTabKind.NewTab);
        if (kind == BrowserTabKind.Web && !string.IsNullOrWhiteSpace(url))
            _ = NavigateInTabAsync(tab, url);
    }

    private void BuildTabVisual(BrowserTab tab)
    {
        // Edge-style tab: a floating rounded chip when active, flat text when not.
        var root = new Border
        {
            Width = 200,
            Height = 32,
            CornerRadius = new CornerRadius(8),
            BorderThickness = new Thickness(1),
            BorderBrush = _transparentBrush,
            Background = _transparentBrush,
            Margin = new Thickness(0, 6, 2, 2),
            VerticalAlignment = VerticalAlignment.Center,
            Tag = tab
        };

        var grid = new Grid();
        // Columns: icon, mute (left), title (fills), close.
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        // Icon host: default glyph, or the site favicon when the page provides one.
        var iconHost = new Grid
        {
            Width = 16,
            Height = 16,
            Margin = new Thickness(9, 0, 2, 0),
            VerticalAlignment = VerticalAlignment.Center
        };
        var icon = Fluent.Icon("\uE7C3", 13, Palette.TextSecondary);
        var favicon = new Image
        {
            Width = 16,
            Height = 16,
            Stretch = Stretch.Uniform,
            Visibility = Visibility.Collapsed
        };
        iconHost.Children.Add(icon);
        iconHost.Children.Add(favicon);
        Grid.SetColumn(iconHost, 0);
        grid.Children.Add(iconHost);

        // Mute sits on the left side of the tab, between the site icon and title.
        var mute = Fluent.IconButton("\uE767", "Mute tab", (_, _) =>
        {
            if (tab.WebView?.CoreWebView2 is { } cwv)
                cwv.IsMuted = !cwv.IsMuted;
            UpdateTabStripAppearance();
        }, 14, 24, 24, 4, null, Palette.TextSecondary);
        mute.Margin = new Thickness(0, 0, 2, 0);
        mute.Visibility = Visibility.Collapsed;
        mute.Tapped += (_, e) => e.Handled = true;
        Grid.SetColumn(mute, 1);
        grid.Children.Add(mute);

        // The title reaches the close button's empty padding, so more text fits.
        // Long titles clip at the column edge and fade out instead of using an ellipsis.
        var title = Fluent.Text("New tab", 12, null, Palette.TextSecondary);
        title.Foreground = Palette.TextSecondary;
        title.TextTrimming = TextTrimming.Clip;
        title.VerticalAlignment = VerticalAlignment.Center;
        // Extra left space when no mute button shows; bottom space lifts the
        // text line so the glyphs look centered with the site icon.
        title.Margin = new Thickness(4, 0, 0, 2);
        // Only fade the end when the title is clipped; fitted titles stay solid.
        title.IsTextTrimmedChanged += (_, _) =>
        {
            var highlighted = ReferenceEquals(tab, _activeTab) || tab.IsHovered;
            ApplyTabTitleBrush(title, highlighted ? Palette.TextPrimary : Palette.TextSecondary);
        };
        Grid.SetColumn(title, 2);
        grid.Children.Add(title);

        var close = Fluent.IconButton("\uE711", "Close tab", (_, _) => CloseTab(tab), 12, 24, 24, 6, null, Palette.TextSecondary);
        close.Margin = new Thickness(0, 0, 4, 0);
        close.Tapped += (_, e) => e.Handled = true;
        Grid.SetColumn(close, 3);
        grid.Children.Add(close);

        root.Child = grid;
        root.Tapped += (_, e) =>
        {
            // A drag that starts on a tab moves the window; it must not also
            // activate the tab when the button is released. The flag applies to
            // this one gesture only and is cleared by the next press or tap.
            if (_isClosing || _suppressNextTabTap)
            {
                _suppressNextTabTap = false;
                e.Handled = true;
                return;
            }
            ActivateTab(tab);
            e.Handled = true;
        };
        // The title-bar passthrough rects follow the tab's layout. A tab that
        // is still waiting for its first layout has no rect yet; refresh when
        // it is loaded and when its bounds change.
        root.Loaded += (_, _) => UpdateTitleBarPassthrough();
        root.SizeChanged += (_, _) => UpdateTitleBarPassthrough();
        root.PointerEntered += (_, _) =>
        {
            tab.IsHovered = true;
            UpdateTabStripAppearance();
        };
        root.PointerExited += (_, _) =>
        {
            tab.IsHovered = false;
            UpdateTabStripAppearance();
        };
        // Files dragged from File Explorer or another app can be dropped on a
        // tab to open them in that tab. The tab highlights while a file is over it.
        root.AllowDrop = true;
        root.DragOver += (_, e) => OnTabFileDragOver(tab, e);
        root.DragLeave += (_, _) => ClearTabFileDragOver(tab);
        root.Drop += async (_, e) => await OnTabFileDropAsync(tab, e);
        // handledEventsToo keeps the wheel-click shortcut working when the
        // click lands on a child that already handled the pointer press.
        root.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler((_, e) =>
        {
            var properties = e.GetCurrentPoint(root).Properties;
            if (properties.IsMiddleButtonPressed)
            {
                CloseTab(tab);
                e.Handled = true;
            }
            else if (properties.IsRightButtonPressed)
            {
                ShowTabContextMenu(tab);
                e.Handled = true;
            }
        }), handledEventsToo: true);
        // Tab drag: reorder in the strip, or pull the tab out to a new window.
        // See MainWindow.TitleBar.cs.
        root.AddHandler(
            UIElement.PointerPressedEvent,
            new PointerEventHandler((_, e) => TabDrag_PointerPressed(tab, root, e)),
            handledEventsToo: true);
        root.AddHandler(
            UIElement.PointerReleasedEvent,
            new PointerEventHandler((_, e) => TabDrag_PointerReleased(tab, e)),
            handledEventsToo: true);

        tab.Root = root;
        tab.IconHost = iconHost;
        tab.TabIcon = icon;
        tab.FaviconImage = favicon;
        tab.TitleText = title;
        tab.CloseButton = close;
        tab.MuteButton = mute;

        // The new-tab "+" button is always the last child of the strip.
        var insertIndex = Math.Max(0, _tabPanel.Children.Count - 1);
        _tabPanel.Children.Insert(insertIndex, root);
    }

    // ------------------------------------------------------------------
    // File drops on tabs
    // ------------------------------------------------------------------

    private static bool HasDroppedFiles(DragEventArgs e) =>
        e.DataView.Contains(StandardDataFormats.StorageItems);

    private void OnTabFileDragOver(BrowserTab tab, DragEventArgs e)
    {
        if (!HasDroppedFiles(e))
            return;
        e.AcceptedOperation = DataPackageOperation.Copy;
        e.DragUIOverride.Caption = "Open in this tab";
        e.DragUIOverride.IsCaptionVisible = true;
        e.Handled = true;
        if (!tab.IsFileDragOver)
        {
            tab.IsFileDragOver = true;
            UpdateTabStripAppearance();
        }
    }

    private void ClearTabFileDragOver(BrowserTab tab)
    {
        if (!tab.IsFileDragOver)
            return;
        tab.IsFileDragOver = false;
        UpdateTabStripAppearance();
    }

    private async Task OnTabFileDropAsync(BrowserTab tab, DragEventArgs e)
    {
        if (!HasDroppedFiles(e))
            return;
        e.Handled = true;
        ClearTabFileDragOver(tab);
        var paths = await GetDroppedFilePathsAsync(e.DataView);
        if (paths.Count == 0 || !_tabs.Contains(tab))
            return;

        CloseHub();
        ActivateTab(tab, focusAddress: false);
        _ = NavigateInTabAsync(tab, ToFileUri(paths[0]));
        for (var i = 1; i < paths.Count; i++)
            OpenNewTab(ToFileUri(paths[i]), background: true);
    }

    private async Task OpenDroppedFilesInNewTabsAsync(DragEventArgs e)
    {
        if (!HasDroppedFiles(e))
            return;
        e.Handled = true;
        var paths = await GetDroppedFilePathsAsync(e.DataView);
        for (var i = 0; i < paths.Count; i++)
            OpenNewTab(ToFileUri(paths[i]), background: i < paths.Count - 1);
    }

    private static async Task<List<string>> GetDroppedFilePathsAsync(DataPackageView view)
    {
        var paths = new List<string>();
        try
        {
            var items = await view.GetStorageItemsAsync();
            foreach (var item in items)
            {
                if (item is StorageFile file && !string.IsNullOrWhiteSpace(file.Path))
                    paths.Add(file.Path);
            }
        }
        catch
        {
            // Ignore drops that cannot be read as files.
        }
        return paths;
    }

    private static string ToFileUri(string path)
    {
        try
        {
            return new Uri(Path.GetFullPath(path)).AbsoluteUri;
        }
        catch
        {
            return path;
        }
    }

    private static LinearGradientBrush CreateTabTitleBrush(SolidColorBrush source)
    {
        var color = source.Color;
        var brush = new LinearGradientBrush
        {
            StartPoint = new Point(0, 0.5),
            EndPoint = new Point(1, 0.5),
            MappingMode = BrushMappingMode.RelativeToBoundingBox
        };
        brush.GradientStops.Add(new GradientStop { Color = color, Offset = 0 });
        brush.GradientStops.Add(new GradientStop { Color = color, Offset = 0.78 });
        brush.GradientStops.Add(new GradientStop { Color = Color.FromArgb(0, color.R, color.G, color.B), Offset = 1 });
        return brush;
    }

    private static void ApplyTabTitleBrush(TextBlock title, SolidColorBrush source)
    {
        if (!title.IsTextTrimmed)
        {
            if (!ReferenceEquals(title.Foreground, source))
                title.Foreground = source;
            return;
        }
        if (title.Foreground is LinearGradientBrush brush && brush.GradientStops.Count == 3)
        {
            var color = source.Color;
            brush.GradientStops[0].Color = color;
            brush.GradientStops[1].Color = color;
            brush.GradientStops[2].Color = Color.FromArgb(0, color.R, color.G, color.B);
            return;
        }
        title.Foreground = CreateTabTitleBrush(source);
    }

    private void UpdateTabVisual(BrowserTab tab)
    {
        var hasFavicon = tab.Kind == BrowserTabKind.Web && tab.FaviconImage?.Source is not null;
        if (tab.TabIcon is not null)
        {
            tab.TabIcon.Glyph = tab.Kind switch
            {
                BrowserTabKind.NewTab => tab.IsPrivate ? "\uE727" : "\uE7C3",
                BrowserTabKind.Settings => "\uE713",
                _ => "\uE774"
            };
            tab.TabIcon.Visibility = hasFavicon ? Visibility.Collapsed : Visibility.Visible;
        }
        if (tab.FaviconImage is not null)
            tab.FaviconImage.Visibility = hasFavicon ? Visibility.Visible : Visibility.Collapsed;
        if (tab.TitleText is not null)
            tab.TitleText.Text = string.IsNullOrWhiteSpace(tab.Title) ? "New tab" : tab.Title;
        if (tab.Root is not null)
            ToolTipService.SetToolTip(tab.Root, tab.TitleText?.Text ?? "New tab");
    }

    private static void ClearFavicon(BrowserTab tab)
    {
        tab.FaviconVersion++;
        tab.FaviconResolutionStarted = false;
        tab.FaviconUri = null;
        if (tab.FaviconImage is not null)
        {
            tab.FaviconImage.Source = null;
            tab.FaviconImage.Visibility = Visibility.Collapsed;
        }
        if (tab.TabIcon is not null)
            tab.TabIcon.Visibility = Visibility.Visible;
    }

    /// <summary>
    /// Returns the width for each unpinned tab so all tabs fit in the strip.
    /// Tabs shrink as more tabs open instead of making the strip scroll.
    /// </summary>
    private double CalculateTabWidth(int pinnedCount, int unpinnedCount)
    {
        const double MaxTabWidth = 200;
        const double PinnedTabWidth = 40;
        const double StripPadding = 16; // 8 left + 8 right panel margin
        const double NewTabSlotWidth = 26; // 24 button + 2 left margin
        const double TabMargin = 2; // right margin on each tab
        if (unpinnedCount <= 0)
            return MaxTabWidth;
        var available = _tabScroll?.ActualWidth ?? 0;
        if (available <= 0)
            return MaxTabWidth;
        var usable = available - StripPadding - NewTabSlotWidth
            - TabMargin * (pinnedCount + unpinnedCount)
            - PinnedTabWidth * pinnedCount - 8;
        var width = Math.Floor(usable / unpinnedCount);
        return Math.Clamp(width, 1, MaxTabWidth);
    }

    private void UpdateTabStripAppearance()
    {
        var pinnedCount = _tabs.Count(t => t.IsPinned);
        var unpinnedCount = _tabs.Count - pinnedCount;
        var unpinnedWidth = CalculateTabWidth(pinnedCount, unpinnedCount);
        foreach (var tab in _tabs)
        {
            if (tab.Root is null)
                continue;

            var active = ReferenceEquals(tab, _activeTab);
            var highlighted = active || tab.IsHovered || tab.IsFileDragOver;
            tab.Root.Background = active ? Palette.TabActive : tab.IsHovered || tab.IsFileDragOver ? Palette.TabHover : _transparentBrush;
            tab.Root.BorderBrush = tab.IsFileDragOver ? Palette.AccentText : active ? Palette.TabStroke : _transparentBrush;

            if (tab.TabIcon is not null)
                tab.TabIcon.Foreground = highlighted ? Palette.TextPrimary : Palette.TextSecondary;
            if (tab.TitleText is not null)
            {
                ApplyTabTitleBrush(tab.TitleText, highlighted ? Palette.TextPrimary : Palette.TextSecondary);
                tab.TitleText.FontWeight = active ? FontWeights.SemiBold : FontWeights.Normal;
            }

            var tabWidth = tab.IsPinned ? 40 : unpinnedWidth;
            var compact = !tab.IsPinned && tabWidth < 72;
            var compactClose = compact && tabWidth >= 64;
            if (Math.Abs(tab.Root.Width - tabWidth) > 0.5)
                tab.Root.Width = tabWidth;

            if (tab.IconHost is not null)
            {
                // Small icon-only tabs center the icon; wider compact tabs keep
                // it at the left so the close button has its own space.
                var iconMargin = compact
                    ? compactClose
                        ? new Thickness(9, 0, 0, 0)
                        : new Thickness(Math.Max(0, Math.Round((tabWidth - 16) / 2)), 0, 0, 0)
                    : new Thickness(9, 0, 2, 0);
                if (!tab.IconHost.Margin.Equals(iconMargin))
                    tab.IconHost.Margin = iconMargin;
                // Very small tabs stay empty so icons never draw over neighbors.
                var iconVisibility = compact && tabWidth < 16 ? Visibility.Collapsed : Visibility.Visible;
                if (tab.IconHost.Visibility != iconVisibility)
                    tab.IconHost.Visibility = iconVisibility;
            }

            if (tab.TitleText is not null)
            {
                var titleVisibility = tab.IsPinned || compact ? Visibility.Collapsed : Visibility.Visible;
                if (tab.TitleText.Visibility != titleVisibility)
                    tab.TitleText.Visibility = titleVisibility;
            }

            if (tab.CloseButton is not null)
            {
                var closeMargin = new Thickness(0, 0, 4, 0);
                if (!tab.CloseButton.Margin.Equals(closeMargin))
                    tab.CloseButton.Margin = closeMargin;
                if (compact)
                {
                    // Very small tabs stay icon-only so a center click always
                    // activates the tab instead of closing it.
                    var showClose = compactClose;
                    var closeVisibility = showClose ? Visibility.Visible : Visibility.Collapsed;
                    if (tab.CloseButton.Visibility != closeVisibility)
                        tab.CloseButton.Visibility = closeVisibility;
                    tab.CloseButton.Opacity = showClose ? 1 : 0;
                    tab.CloseButton.IsHitTestVisible = showClose;
                }
                else
                {
                    // Keep the close button visible on every unpinned tab.
                    var closeVisibility = tab.IsPinned ? Visibility.Collapsed : Visibility.Visible;
                    if (tab.CloseButton.Visibility != closeVisibility)
                        tab.CloseButton.Visibility = closeVisibility;
                    tab.CloseButton.Opacity = closeVisibility == Visibility.Visible ? 1 : 0;
                    tab.CloseButton.IsHitTestVisible = closeVisibility == Visibility.Visible;
                }
            }

            if (tab.MuteButton is not null)
            {
                var playing = tab.Media?.IsPlaying == true && !tab.IsPinned && !compact;
                var muteVisibility = playing ? Visibility.Visible : Visibility.Collapsed;
                if (tab.MuteButton.Visibility != muteVisibility)
                    tab.MuteButton.Visibility = muteVisibility;
                if (playing && tab.MuteButton.Content is FontIcon muteIcon)
                {
                    var glyph = tab.WebView?.CoreWebView2?.IsMuted == true ? "\uE74F" : "\uE767";
                    if (muteIcon.Glyph != glyph)
                        muteIcon.Glyph = glyph;
                }
                tab.MuteButton.Opacity = playing ? (highlighted ? 1 : 0.85) : 0;
                tab.MuteButton.IsHitTestVisible = playing;
                if (tab.TitleText is not null)
                {
                    // The mute button brings its own right gap. Without it, keep
                    // space between the favicon and the title.
                    var titleMargin = new Thickness(playing ? 0 : 4, 0, 0, 2);
                    if (!tab.TitleText.Margin.Equals(titleMargin))
                        tab.TitleText.Margin = titleMargin;
                }
            }
        }
    }

    private void ActivateTab(BrowserTab tab, bool focusAddress = false)
    {
        if (!_tabs.Contains(tab))
            return;

        if (_openHub is not null)
        {
            _openHub = null;
            _hubView.Visibility = Visibility.Collapsed;
        }

        if (!ReferenceEquals(_activeTab, tab))
        {
            HideFindBar();
            if (_devToolsHwnd != IntPtr.Zero)
                CloseDockedDevTools();
        }
        UpdateChromeVisibility();

        _activeTab = tab;
        _videoHoverActive = false;
        _webFullScreen = tab.WebView?.CoreWebView2?.ContainsFullScreenElement ?? false;
        ApplyFullScreenState();
        UpdateTabStripAppearance();
        try { tab.Root?.StartBringIntoView(); } catch { }
        ResumeDeferredTab(tab);

        ShowActiveTabSurface();
        UpdateAddressBarFromTab(force: true);
        UpdateNavigationButtons();
        UpdateStatusBar();
        UpdateWindowTitle();
        UpdateRailState();
        UpdateMediaUi();

        if (focusAddress)
            FocusAddressBar(selectAll: true);
        else
            HideSuggestions();
    }

    private void UpdateWindowTitle()
    {
        var tab = _activeTab;
        var name = tab?.Title;
        var appName = tab?.IsPrivate == true || _isPrivateWindow ? "PBrowser InPrivate" : "PBrowser";
        Title = string.IsNullOrWhiteSpace(name) || name is "New tab" or "Loading…"
            ? appName
            : $"{name} - {appName}";
    }

    private void HideWebViews(BrowserTab? keep)
    {
        foreach (var tab in _tabs)
        {
            if (ReferenceEquals(tab, keep))
                continue;
            var webView = tab.WebView;
            if (webView is not null && webView.Visibility != Visibility.Collapsed)
                webView.Visibility = Visibility.Collapsed;
        }
    }

    private void ShowActiveTabSurface()
    {
        if (_openHub is not null)
        {
            ClearVideoHover();
            HideWebViews(null);
            if (_newTabView.Visibility != Visibility.Collapsed)
                _newTabView.Visibility = Visibility.Collapsed;
            HideSettingsView();
            if (_hubView.Visibility != Visibility.Visible)
                _hubView.Visibility = Visibility.Visible;
            ApplyMemorySaver();
            return;
        }

        if (_hubView.Visibility != Visibility.Collapsed)
            _hubView.Visibility = Visibility.Collapsed;
        var active = _activeTab;
        if (active is null)
        {
            ClearVideoHover();
            HideWebViews(null);
            if (_newTabView.Visibility != Visibility.Collapsed)
                _newTabView.Visibility = Visibility.Collapsed;
            HideSettingsView();
            ApplyMemorySaver();
            return;
        }

        if (active.Kind == BrowserTabKind.NewTab)
        {
            ClearVideoHover();
            HideWebViews(null);
            HideSettingsView();
            _newTabView.Refresh(active.IsPrivate);
            if (_newTabView.Visibility != Visibility.Visible)
                _newTabView.Visibility = Visibility.Visible;
        }
        else if (active.Kind == BrowserTabKind.Settings)
        {
            ClearVideoHover();
            HideWebViews(null);
            if (_newTabView.Visibility != Visibility.Collapsed)
                _newTabView.Visibility = Visibility.Collapsed;
            var settingsView = EnsureSettingsView();
            settingsView.ShowSection(active.SettingsSection);
            if (settingsView.Visibility != Visibility.Visible)
                settingsView.Visibility = Visibility.Visible;
        }
        else
        {
            if (_newTabView.Visibility != Visibility.Collapsed)
                _newTabView.Visibility = Visibility.Collapsed;
            HideSettingsView();
            // A visible WebView resumes automatically when Memory Saver suspended it.
            active.IsSuspended = false;
            var webView = active.WebView;
            HideWebViews(webView is null ? null : active);
            if (webView is not null && webView.Visibility != Visibility.Visible)
                webView.Visibility = Visibility.Visible;
        }
        ApplyMemorySaver();
    }

    private void UpdateNavigationButtons()
    {
        var tab = _activeTab;
        var core = tab is { Kind: BrowserTabKind.Web } ? tab.WebView?.CoreWebView2 : null;

        _backButton.IsEnabled = _openHub is not null || (core?.CanGoBack ?? false);
        _forwardButton.IsEnabled = _openHub is null && (core?.CanGoForward ?? false);
        if (_backButton.Content is FontIcon backIcon)
            backIcon.Foreground = _backButton.IsEnabled ? Palette.TextPrimary : Palette.TextSecondary;
        if (_forwardButton.Content is FontIcon forwardIcon)
            forwardIcon.Foreground = _forwardButton.IsEnabled ? Palette.TextPrimary : Palette.TextSecondary;
        _reloadButton.IsEnabled = _openHub is null && tab is { Kind: BrowserTabKind.Web } && core is not null;
        if (_homeButton is not null)
            _homeButton.IsEnabled = _openHub is not null || tab is { Kind: BrowserTabKind.Web } or { Kind: BrowserTabKind.Settings };

        var loading = _openHub is null && tab is { IsLoading: true };
        _reloadGlyph.Glyph = loading ? "\uE711" : "\uE72C";
        ToolTipService.SetToolTip(_reloadButton, loading ? "Stop loading" : "Reload (Ctrl+R)");
        _loadingBar.Visibility = loading ? Visibility.Visible : Visibility.Collapsed;
    }

    private void UpdateStatusBar()
    {
        if (_statusBar is null)
            return;

        if (_isFullScreen || _openHub is not null)
        {
            _statusBar.Visibility = Visibility.Collapsed;
            return;
        }

        var tab = _activeTab;
        if (tab is { Kind: BrowserTabKind.Web, IsLoading: true })
        {
            _statusText.Text = "Loading " + UrlHelper.GetDisplayHost(tab.Url) + "…";
            _zoomText.Text = $"{Math.Round(tab.ZoomFactor * 100)}%";
            _statusBar.Visibility = Visibility.Visible;
            return;
        }

        if (tab is { Kind: BrowserTabKind.Web } && Math.Abs(tab.ZoomFactor - 1.0) > 0.001)
        {
            _statusText.Text = "Zoom";
            _zoomText.Text = $"{Math.Round(tab.ZoomFactor * 100)}%";
            _statusBar.Visibility = Visibility.Visible;
            return;
        }

        _statusBar.Visibility = Visibility.Collapsed;
    }

    // ------------------------------------------------------------------
    // Closing tabs
    // ------------------------------------------------------------------

    private void CloseActiveTab()
    {
        if (_activeTab is not null)
            CloseTab(_activeTab);
    }

    private void CloseTab(BrowserTab tab)
    {
        var index = _tabs.IndexOf(tab);
        if (index < 0)
            return;

        var wasActive = ReferenceEquals(tab, _activeTab);
        if (!tab.IsPrivate && tab.Kind == BrowserTabKind.Web && UrlHelper.IsHttpUrl(tab.Url))
        {
            _closedTabs.Push(new ClosedTab(tab.Url, tab.Title));
            if (_closedTabs.Count > 20)
            {
                var keep = _closedTabs.Take(20).Reverse().ToList();
                _closedTabs.Clear();
                foreach (var item in keep)
                    _closedTabs.Push(item);
            }
        }

        _tabs.Remove(tab);
        // A WebView with a running download stays hidden until the download
        // completes or is cancelled, so closing the tab does not stop it.
        if (HasActiveDownloadsForTab(tab.Id))
            DetachWebViewForDownload(tab);
        else
            DetachWebView(tab);
        if (tab.Root is not null)
            _tabPanel.Children.Remove(tab.Root);
        UpdateTitleBarPassthrough();
        UpdateMediaUi();
        ScheduleSessionSave();

        if (_tabs.Count == 0)
        {
            // Closing the last tab closes its window, like a torn-off tab that
            // leaves the source window empty.
            if (!_isClosing)
                Close();
            return;
        }

        if (wasActive)
        {
            var next = _tabs[Math.Min(index, _tabs.Count - 1)];
            ActivateTab(next, focusAddress: next.Kind == BrowserTabKind.NewTab);
        }
        else
        {
            UpdateTabStripAppearance();
        }
    }

    private void CloseOtherTabs(BrowserTab keep)
    {
        if (!_tabs.Contains(keep))
            return;

        var previousActive = _activeTab;
        foreach (var tab in _tabs.Where(t => !ReferenceEquals(t, keep)).ToList())
        {
            if (ReferenceEquals(tab, previousActive))
                _activeTab = keep;
            CloseTab(tab);
        }
        ActivateTab(keep);
    }

    private void TogglePinTab(BrowserTab tab)
    {
        if (!_tabs.Contains(tab))
            return;
        tab.IsPinned = !tab.IsPinned;
        var pinned = _tabs.Where(t => t.IsPinned).ToList();
        var unpinned = _tabs.Where(t => !t.IsPinned).ToList();
        _tabs.Clear();
        foreach (var t in pinned) _tabs.Add(t);
        foreach (var t in unpinned) _tabs.Add(t);
        if (_tabPanel is not null)
        {
            _tabPanel.Children.Clear();
            foreach (var t in _tabs)
                if (t.Root is not null)
                    _tabPanel.Children.Add(t.Root);
            if (_newTabButton is not null)
                _tabPanel.Children.Add(_newTabButton);
        }
        UpdateTabStripAppearance();
        UpdateTitleBarPassthrough();
    }

    private void DuplicateTab(BrowserTab tab)
    {
        if (tab.Kind == BrowserTabKind.Settings)
        {
            OpenSettingsTab(tab.SettingsSection);
            return;
        }
        if (tab.Kind == BrowserTabKind.NewTab || !UrlHelper.IsHttpUrl(tab.Url))
        {
            NewTab();
            return;
        }
        CloseHub();
        var copy = CreateTabInternal(tab.IsPrivate);
        ActivateTab(copy, focusAddress: false);
        _ = NavigateInTabAsync(copy, tab.Url);
    }

    private void ReopenClosedTab()
    {
        if (_closedTabs.Count == 0)
        {
            ShowNotice("There are no recently closed tabs to reopen.", NoticeKind.Informational);
            return;
        }

        var closed = _closedTabs.Pop();
        CloseHub();
        var tab = CreateTabInternal(_isPrivateWindow);
        ActivateTab(tab, focusAddress: false);
        _ = NavigateInTabAsync(tab, closed.Url);
    }

    /// <summary>
    /// Adds a tab moved from another window at a place in this window's tab
    /// strip and makes it the active tab of this window.
    /// </summary>
    internal void AcceptDroppedTab(BrowserTabKind kind, string? url, SettingsSection section, int index)
    {
        try { Activate(); } catch { }
        CloseHub();

        if (kind == BrowserTabKind.Settings)
        {
            OpenSettingsTab(section);
            var settingsTab = _tabs.FirstOrDefault(t => t.Kind == BrowserTabKind.Settings);
            if (settingsTab is not null)
                MoveTabToIndex(settingsTab, Math.Clamp(index, 0, _tabs.Count - 1));
            UpdateTitleBarPassthrough();
            return;
        }

        var tab = CreateTabInternal(_isPrivateWindow);
        MoveTabToIndex(tab, Math.Clamp(index, 0, _tabs.Count - 1));
        ActivateTab(tab, focusAddress: kind == BrowserTabKind.NewTab);
        if (kind == BrowserTabKind.Web && !string.IsNullOrWhiteSpace(url))
            _ = NavigateInTabAsync(tab, url);
        UpdateTitleBarPassthrough();
    }

    private void ShowTabContextMenu(BrowserTab tab)
    {
        if (tab.Root is null)
            return;

        var flyout = new MenuFlyout();
        AddFlyoutItem(flyout, "New tab", "\uE710", () => NewTab(), shortcut: "Ctrl+T");
        AddFlyoutItem(flyout, "Reload", "\uE72C", () => ReloadTab(tab), enabled: tab.Kind == BrowserTabKind.Web, shortcut: "Ctrl+R");
        AddFlyoutItem(flyout, "Duplicate", "\uE8C8", () => DuplicateTab(tab), enabled: tab.Kind == BrowserTabKind.Web);
        AddFlyoutItem(flyout, tab.IsPinned ? "Unpin tab" : "Pin tab", "\uE718", () => TogglePinTab(tab));
        AddFlyoutItem(flyout, "Close tab", "\uE711", () => CloseTab(tab), shortcut: "Ctrl+W");
        AddFlyoutItem(flyout, "Close other tabs", "\uE711", () => CloseOtherTabs(tab), enabled: _tabs.Count > 1);
        flyout.Items.Add(new MenuFlyoutSeparator());
        if (_closedTabs.Count > 0)
        {
            var reopenItem = new MenuFlyoutItem { Text = "Reopen closed tab", Icon = Fluent.Icon("\uE7A7", 14, Palette.TextPrimary) };
            reopenItem.Click += (_, _) => ReopenClosedTab();
            flyout.Items.Add(reopenItem);
            var recentMenu = new MenuFlyoutSubItem { Text = "Recently closed" };
            foreach (var closed in _closedTabs.Take(10))
            {
                var item = new MenuFlyoutItem { Text = string.IsNullOrWhiteSpace(closed.Title) ? closed.Url : closed.Title };
                var url = closed.Url;
                item.Click += (_, _) => OpenNewTab(url, background: false);
                recentMenu.Items.Add(item);
            }
            flyout.Items.Add(recentMenu);
        }
        AddFlyoutItem(flyout, "Reopen closed tab", "\uE7A7", ReopenClosedTab, enabled: _closedTabs.Count > 0, shortcut: "Ctrl+Shift+T");
        flyout.ShowAt(tab.Root);
    }

    private static MenuFlyoutItem AddFlyoutItem(MenuFlyout flyout, string text, string glyph, Action action, bool enabled = true, string? shortcut = null)
    {
        var item = new MenuFlyoutItem
        {
            Text = text,
            IsEnabled = enabled,
            Icon = Fluent.Icon(glyph, 14, Palette.TextPrimary),
            KeyboardAcceleratorTextOverride = shortcut ?? ""
        };
        item.Click += (_, _) => action();
        flyout.Items.Add(item);
        return item;
    }

    private void DetachWebView(BrowserTab tab, bool deferClose = true)
    {
        if (ReferenceEquals(tab, _devToolsTab))
            CloseDockedDevTools();
        var webView = tab.WebView;
        tab.WebView = null;
        if (webView is null)
            return;
        try
        {
            _webViewHost.Children.Remove(webView);
        }
        catch { }
        if (!deferClose)
        {
            try { webView.Close(); } catch { }
            return;
        }
        // Closing WebView2 releases browser processes and can block the UI
        // thread. Remove it from view now and close it after the tab UI updates.
        try
        {
            if (!DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
                {
                    try { webView.Close(); } catch { }
                }))
            {
                try { webView.Close(); } catch { }
            }
        }
        catch
        {
            try { webView.Close(); } catch { }
        }
    }

    private void ReloadTab(BrowserTab tab)
    {
        if (tab.Kind == BrowserTabKind.Web && tab.WebView?.CoreWebView2 is { } core && _tabs.Contains(tab))
            core.Reload();
    }

    // ------------------------------------------------------------------
    // New tab page / home / hub
    // ------------------------------------------------------------------

    private void GoHome()
    {
        // Close the hub without first showing the old page: the page is
        // replaced by the new-tab surface below, so showing it would add an
        // extra WebView attach/detach step.
        _openHub = null;
        if (_hubView.Visibility != Visibility.Collapsed)
            _hubView.Visibility = Visibility.Collapsed;
        var tab = _activeTab;
        if (tab is null)
            return;

        if (tab.Kind is BrowserTabKind.Web or BrowserTabKind.Settings)
        {
            if (_devToolsHwnd != IntPtr.Zero)
                CloseDockedDevTools();
            // Detach the WebView so media and other background activity stop
            // when leaving the page for the new-tab page.
            if (tab.Kind == BrowserTabKind.Web)
            {
                if (HasActiveDownloadsForTab(tab.Id))
                    DetachWebViewForDownload(tab);
                else
                    DetachWebView(tab);
                tab.Media = null;
            }
            tab.Kind = BrowserTabKind.NewTab;
            tab.Url = "";
            tab.Title = "New tab";
            tab.IsLoading = false;
            UpdateTabVisual(tab);
            UpdateTabStripAppearance();
        }

        ShowActiveTabSurface();
        UpdateChromeVisibility();
        UpdateAddressBarFromTab(force: true);
        UpdateNavigationButtons();
        UpdateStatusBar();
        UpdateWindowTitle();
        UpdateMediaUi();
        UpdateRailState();
    }

    private void OpenHub(HubSection section)
    {
        if (_devToolsHwnd != IntPtr.Zero)
            CloseDockedDevTools();
        _openHub = section;
        HideFindBar();
        _hubView.ShowSection(section);
        ShowActiveTabSurface();
        UpdateChromeVisibility();
        UpdateRailState();
        UpdateNavigationButtons();
        UpdateStatusBar();
        UpdateAddressBarFromTab(force: true);
    }

    private void CloseHub()
    {
        if (_openHub is null)
            return;

        _openHub = null;
        _hubView.Visibility = Visibility.Collapsed;
        RefreshBookmarksBar();
        ShowActiveTabSurface();
        UpdateChromeVisibility();
        UpdateRailState();
        UpdateNavigationButtons();
        UpdateStatusBar();
        UpdateAddressBarFromTab(force: true);
    }

    private void UpdateRailState()
    {
        var hubOpen = _openHub is not null;
        var newTabActive = !hubOpen && _activeTab is { Kind: BrowserTabKind.NewTab };
        var settingsActive = !hubOpen && _activeTab is { Kind: BrowserTabKind.Settings };
        if (_railNewTabButton is not null)
            SetRailButtonState(_railNewTabButton, newTabActive);
        if (_railSettingsButton is not null)
            SetRailButtonState(_railSettingsButton, settingsActive);

        foreach (var pair in _railButtons)
            SetRailButtonState(pair.Value.Button, hubOpen && _openHub == pair.Key);
    }

    private void SetRailButtonState(Button button, bool active)
    {
        var icon = button.Content as FontIcon;
        button.Background = active ? Palette.AccentSubtle : _transparentBrush;
        if (icon is not null)
            icon.Foreground = active ? Palette.AccentText : Palette.TextSecondary;
    }

    private void RefreshNewTabIfVisible()
    {
        if (_openHub is null && _activeTab is { Kind: BrowserTabKind.NewTab } tab && _newTabView.Visibility == Visibility.Visible)
            _newTabView.Refresh(tab.IsPrivate);
    }

    // ------------------------------------------------------------------
    // Bookmarks bar
    // ------------------------------------------------------------------

    private void RefreshBookmarksBar()
    {
        var settings = _services.Settings.Current;
        var show = settings.ShowBookmarksBar && !_isFullScreen;
        var visibility = show ? Visibility.Visible : Visibility.Collapsed;
        if (_bookmarksBar.Visibility != visibility)
            _bookmarksBar.Visibility = visibility;
        var frameOn = settings.ShowPageFrame && !_isFullScreen;
        // When the rounded frame is on, it is the only line around the page, so
        // hide the bookmarks bar border and the full-width chrome divider.
        var border = (!frameOn && show) ? new Thickness(0, 0, 0, 1) : new Thickness(0);
        if (!_bookmarksBar.BorderThickness.Equals(border))
            _bookmarksBar.BorderThickness = border;
        var dividerVisibility = (!frameOn && !show) ? Visibility.Visible : Visibility.Collapsed;
        if (_chromeDivider.Visibility != dividerVisibility)
            _chromeDivider.Visibility = dividerVisibility;
        if (_bookmarksBarMenuItem is not null && _bookmarksBarMenuItem.IsChecked != settings.ShowBookmarksBar)
            _bookmarksBarMenuItem.IsChecked = settings.ShowBookmarksBar;

        if (!show)
            return;

        var bookmarks = _services.Bookmarks.Items;
        var signature = bookmarks.Count + "|" + string.Join("\u001f", bookmarks.Select(b => b.Id + "~" + b.Title + "~" + b.Url));
        if (string.Equals(signature, _bookmarksContentSignature, StringComparison.Ordinal))
        {
            UpdateBookmarkOverflow();
            return;
        }
        _bookmarksContentSignature = signature;
        _bookmarksItems.Children.Clear();
        _bookmarkButtons.Clear();
        if (bookmarks.Count == 0)
        {
            _bookmarksItems.Children.Add(new TextBlock
            {
                Text = "Bookmarks you add appear here.",
                FontSize = 12,
                Foreground = Palette.TextTertiary,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(6, 0, 0, 0)
            });
            UpdateBookmarkOverflow();
            return;
        }

        foreach (var bookmark in bookmarks)
        {
            var content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, VerticalAlignment = VerticalAlignment.Center };
            var favicon = new FaviconView(18);
            favicon.SetSite(bookmark.Title ?? "", bookmark.Url);
            content.Children.Add(favicon);

            var title = (bookmark.Title ?? "").Trim();
            if (title.Length > 0)
            {
                if (title.Length > 18)
                    title = title[..18] + "...";
                var titleBlock = Fluent.Text(title, 12, null, Palette.TextPrimary, ellipsis: true);
                titleBlock.MaxWidth = 120;
                content.Children.Add(titleBlock);
            }

            var button = new Button
            {
                Content = content,
                Background = _transparentBrush,
                BorderThickness = new Thickness(0),
                Padding = new Thickness(6, 4, 6, 4),
                CornerRadius = new CornerRadius(5),
                Height = 28,
                MinWidth = 0,
                VerticalAlignment = VerticalAlignment.Center,
                CanDrag = true,
                AllowDrop = true
            };
            ToolTipService.SetToolTip(button, bookmark.Title + "\n" + bookmark.Url + "\nCtrl+click or middle-click to open in a background tab");
            button.Click += (_, _) => NavigateInActiveTab(bookmark.Url);
            button.PointerPressed += (_, e) =>
            {
                var point = e.GetCurrentPoint(button);
                var ctrl = (e.KeyModifiers & VirtualKeyModifiers.Control) != 0;
                if (point.Properties.IsMiddleButtonPressed || (point.Properties.IsLeftButtonPressed && ctrl))
                {
                    e.Handled = true;
                    OpenNewTab(bookmark.Url, background: true);
                }
            };

            // Drag a bookmark to reorder it or drop it elsewhere to remove it.
            button.DragStarting += (sender, e) =>
            {
                _draggedBookmarkId = bookmark.Id;
                e.Data.SetText(bookmark.Id);
                e.Data.RequestedOperation = DataPackageOperation.Move;
            };
            button.DropCompleted += async (sender, e) =>
            {
                HideBookmarkDropIndicator();
                if (e.DropResult == DataPackageOperation.None && _draggedBookmarkId == bookmark.Id)
                {
                    await _services.Bookmarks.RemoveAsync(bookmark.Id);
                    RefreshBookmarksBar();
                }
                if (_draggedBookmarkId == bookmark.Id)
                    _draggedBookmarkId = null;
            };
            button.DragOver += (_, e) =>
            {
                e.AcceptedOperation = DataPackageOperation.Move | DataPackageOperation.Copy;
                e.DragUIOverride.IsGlyphVisible = false;
                e.DragUIOverride.Caption = "Move";
                e.Handled = true;
                UpdateBookmarkDropIndicator(e);
            };
            button.Drop += async (_, e) =>
            {
                e.Handled = true;
                var index = _bookmarkDropIndex >= 0 ? _bookmarkDropIndex : (int?)null;
                HideBookmarkDropIndicator();
                await HandleBookmarkDropAsync(e, bookmark.Id, index);
            };

            // WinUI 3 cannot start a drag on a Button through CanDrag alone, so
            // start it manually once the pointer moves past a small threshold.
            EnableBookmarkButtonDrag(button);

            // Right-click menu: edit or remove the bookmark.
            var menu = new MenuFlyout();
            var editItem = new MenuFlyoutItem { Text = "Edit" };
            editItem.Click += async (_, _) => await EditBookmarkAsync(bookmark);
            var removeItem = new MenuFlyoutItem { Text = "Remove" };
            removeItem.Click += async (_, _) =>
            {
                await _services.Bookmarks.RemoveAsync(bookmark.Id);
                RefreshBookmarksBar();
            };
            menu.Items.Add(editItem);
            menu.Items.Add(removeItem);
            button.ContextFlyout = menu;

            _bookmarkButtons.Add(button);
            _bookmarksItems.Children.Add(button);
        }

        UpdateBookmarkOverflow();
        DispatcherQueue?.TryEnqueue(UpdateBookmarkOverflow);
    }

    /// <summary>
    /// Starts dragging a bookmark button after a small pointer move. Button marks
    /// PointerPressed and PointerReleased as handled, so the handlers use
    /// AddHandler with handledEventsToo. The press state is tracked so a hover
    /// move after a click never starts a new drag.
    /// </summary>
    private static void EnableBookmarkButtonDrag(Button button)
    {
        var anchor = new Windows.Foundation.Point();
        var armed = false;
        var started = false;

        button.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler((_, e) =>
        {
            var point = e.GetCurrentPoint(button);
            if (!point.Properties.IsLeftButtonPressed)
                return;
            if ((e.KeyModifiers & VirtualKeyModifiers.Control) != 0)
                return;
            anchor = point.Position;
            armed = true;
            started = false;
        }), true);

        button.AddHandler(UIElement.PointerMovedEvent, new PointerEventHandler((_, e) =>
        {
            if (!armed || started)
                return;
            var current = e.GetCurrentPoint(button);
            if (!e.Pointer.IsInContact && !current.Properties.IsLeftButtonPressed)
            {
                armed = false;
                return;
            }
            if (Math.Abs(current.Position.X - anchor.X) < 4 &&
                Math.Abs(current.Position.Y - anchor.Y) < 4)
                return;
            started = true;
            armed = false;
            _ = button.StartDragAsync(current);
        }), true);

        PointerEventHandler release = (_, _) => armed = false;
        button.AddHandler(UIElement.PointerReleasedEvent, release, true);
        button.AddHandler(UIElement.PointerCanceledEvent, release, true);
        button.AddHandler(UIElement.PointerCaptureLostEvent, release, true);
    }

    private async Task HandleBookmarkDropAsync(DragEventArgs e, string? targetId, int? dropIndex = null)
    {
        e.Handled = true;
        try
        {
            if (e.DataView.Contains(StandardDataFormats.Text))
            {
                var text = (await e.DataView.GetTextAsync())?.Trim() ?? "";
                if (text.Length > 0)
                {
                    var dragged = _services.Bookmarks.FindById(text);
                    if (dragged is not null)
                    {
                        var items = _services.Bookmarks.Items.ToList();
                        var fromIndex = items.FindIndex(b => b.Id == text);
                        if (fromIndex >= 0)
                        {
                            int toIndex;
                            if (dropIndex.HasValue)
                            {
                                toIndex = Math.Clamp(dropIndex.Value, 0, items.Count);
                            }
                            else if (targetId is null)
                                toIndex = items.Count;
                            else
                            {
                                toIndex = items.FindIndex(b => b.Id == targetId);
                                if (toIndex < 0)
                                    toIndex = items.Count;
                            }
                            if (fromIndex < toIndex)
                                toIndex--;
                            if (toIndex != fromIndex)
                                await _services.Bookmarks.MoveAsync(text, toIndex);
                        }
                        RefreshBookmarksBar();
                        return;
                    }

                    if (UrlHelper.TryNormalizeSiteUrl(text, out var normalizedText))
                    {
                        await _services.Bookmarks.AddAsync(UrlHelper.GetDisplayHost(normalizedText), normalizedText);
                        RefreshBookmarksBar();
                        return;
                    }
                }
            }

            if (e.DataView.Contains(StandardDataFormats.Uri))
            {
                var uri = await e.DataView.GetUriAsync();
                var url = uri?.AbsoluteUri;
                if (!string.IsNullOrWhiteSpace(url) && UrlHelper.TryNormalizeSiteUrl(url, out var normalized))
                {
                    var title = string.IsNullOrWhiteSpace(uri?.Host) ? "" : uri!.Host;
                    await _services.Bookmarks.AddAsync(title, normalized);
                    RefreshBookmarksBar();
                }
            }
        }
        catch
        {
            // Ignore malformed drag payloads.
        }
    }

    private async Task EditBookmarkAsync(BookmarkEntry bookmark)
    {
        var xamlRoot = _root.XamlRoot;
        if (xamlRoot is null)
            return;
        var nameBox = Fluent.TextBox("Name", bookmark.Title);
        var urlBox = Fluent.TextBox("URL", bookmark.Url);
        var content = new StackPanel { Spacing = 10, Width = 360 };
        content.Children.Add(Fluent.FormField("Name", nameBox));
        content.Children.Add(Fluent.FormField("URL", urlBox));

        var dialog = new ContentDialog
        {
            XamlRoot = xamlRoot,
            RequestedTheme = _root.RequestedTheme,
            Title = "Edit bookmark",
            Content = content,
            PrimaryButtonText = "Save",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Primary
        };
        var result = await dialog.ShowAsync();
        if (result != ContentDialogResult.Primary)
            return;
        try
        {
            await _services.Bookmarks.UpdateAsync(bookmark.Id, nameBox.Text, urlBox.Text);
            RefreshBookmarksBar();
        }
        catch (Exception ex)
        {
            ShowNotice("Could not edit bookmark: " + ex.Message, NoticeKind.Error);
        }
    }

    private void ShowBookmarkOverflowFlyout()
    {
        var panel = new StackPanel { Spacing = 2, Width = 300 };
        var scroll = new ScrollViewer
        {
            MaxHeight = 420,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Content = panel
        };
        var flyout = new Flyout { Content = scroll, Placement = FlyoutPlacementMode.Bottom };

        // Only the bookmarks that do not fit in the bar are shown here.
        var allBookmarks = _services.Bookmarks.Items.ToList();
        var overflowBookmarks = new List<BookmarkEntry>();
        if (_bookmarkButtons.Count == allBookmarks.Count)
        {
            for (int i = 0; i < allBookmarks.Count; i++)
            {
                if (_bookmarkButtons[i].Visibility == Visibility.Collapsed)
                    overflowBookmarks.Add(allBookmarks[i]);
            }
        }
        if (overflowBookmarks.Count == 0)
            overflowBookmarks = allBookmarks; // fallback: show all

        foreach (var bookmark in overflowBookmarks)
        {
            var displayTitle = string.IsNullOrWhiteSpace(bookmark.Title)
                ? UrlHelper.GetDisplayHost(bookmark.Url)
                : bookmark.Title;

            var content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, VerticalAlignment = VerticalAlignment.Center };
            var favicon = new FaviconView(16);
            favicon.SetSite(bookmark.Title ?? "", bookmark.Url);
            content.Children.Add(favicon);
            var titleBlock = Fluent.Text(displayTitle, 12, null, Palette.TextPrimary, ellipsis: true);
            titleBlock.MaxWidth = 230;
            content.Children.Add(titleBlock);

            var button = new Button
            {
                Content = content,
                Background = _transparentBrush,
                BorderThickness = new Thickness(0),
                Padding = new Thickness(6, 4, 6, 4),
                CornerRadius = new CornerRadius(5),
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Left,
                CanDrag = true,
                AllowDrop = true
            };
            ToolTipService.SetToolTip(button, displayTitle + "\n" + bookmark.Url);
            button.Click += (_, _) => { flyout.Hide(); NavigateInActiveTab(bookmark.Url); };
            button.PointerPressed += (_, e) =>
            {
                var point = e.GetCurrentPoint(button);
                var ctrl = (e.KeyModifiers & VirtualKeyModifiers.Control) != 0;
                if (point.Properties.IsMiddleButtonPressed || (point.Properties.IsLeftButtonPressed && ctrl))
                {
                    e.Handled = true;
                    flyout.Hide();
                    OpenNewTab(bookmark.Url, background: true);
                }
            };

            button.DragStarting += (sender, e) =>
            {
                _draggedBookmarkId = bookmark.Id;
                e.Data.SetText(bookmark.Id);
                e.Data.RequestedOperation = DataPackageOperation.Move;
            };
            button.DropCompleted += async (sender, e) =>
            {
                HideBookmarkDropIndicator();
                if (e.DropResult == DataPackageOperation.None && _draggedBookmarkId == bookmark.Id)
                {
                    await _services.Bookmarks.RemoveAsync(bookmark.Id);
                    RefreshBookmarksBar();
                }
                if (_draggedBookmarkId == bookmark.Id)
                    _draggedBookmarkId = null;
            };
            button.DragOver += (sender, e) =>
            {
                e.AcceptedOperation = DataPackageOperation.Move | DataPackageOperation.Copy;
                e.Handled = true;
            };
            button.Drop += async (sender, e) =>
            {
                e.Handled = true;
                await HandleBookmarkDropAsync(e, bookmark.Id);
                RefreshBookmarksBar();
                flyout.Hide();
            };

            // WinUI 3 cannot start a drag on a Button through CanDrag alone.
            EnableBookmarkButtonDrag(button);

            var menu = new MenuFlyout();
            var editItem = new MenuFlyoutItem { Text = "Edit" };
            editItem.Click += async (_, _) => { flyout.Hide(); await EditBookmarkAsync(bookmark); };
            var removeItem = new MenuFlyoutItem { Text = "Remove" };
            removeItem.Click += async (_, _) =>
            {
                await _services.Bookmarks.RemoveAsync(bookmark.Id);
                RefreshBookmarksBar();
                flyout.Hide();
            };
            menu.Items.Add(editItem);
            menu.Items.Add(removeItem);
            button.ContextFlyout = menu;

            panel.Children.Add(button);
        }

        flyout.ShowAt(_bookmarksOverflowButton);
    }

    private void UpdateBookmarkDropIndicator(DragEventArgs e)
    {
        if (_bookmarkDropCanvas is null || _bookmarkDropIndicator is null)
            return;

        var visible = new List<Button>();
        foreach (var button in _bookmarkButtons)
        {
            if (button.Visibility != Visibility.Visible)
                break;
            visible.Add(button);
        }

        var x = e.GetPosition(_bookmarkDropCanvas).X;
        var index = visible.Count;
        var lineX = 8.0;
        var found = false;
        for (var i = 0; i < visible.Count; i++)
        {
            var bounds = visible[i].TransformToVisual(_bookmarkDropCanvas).TransformBounds(
                new Windows.Foundation.Rect(0, 0, visible[i].ActualWidth, visible[i].ActualHeight));
            if (x < bounds.X + bounds.Width / 2.0)
            {
                index = i;
                lineX = bounds.X;
                found = true;
                break;
            }
            lineX = bounds.X + bounds.Width;
        }
        if (!found && visible.Count == 0)
            lineX = 8;
        _bookmarkDropIndex = index;

        var y = Math.Max(0, (_bookmarkDropCanvas.ActualHeight - _bookmarkDropIndicator.Height) / 2.0);
        if (double.IsNaN(_bookmarkDropLineX) || Math.Abs(_bookmarkDropLineX - lineX) > 0.1)
        {
            _bookmarkDropLineX = lineX;
            Canvas.SetLeft(_bookmarkDropIndicator, lineX - _bookmarkDropIndicator.Width / 2.0);
        }
        if (double.IsNaN(_bookmarkDropLineY) || Math.Abs(_bookmarkDropLineY - y) > 0.1)
        {
            _bookmarkDropLineY = y;
            Canvas.SetTop(_bookmarkDropIndicator, y);
        }
        if (_bookmarkDropIndicator.Visibility != Visibility.Visible)
            _bookmarkDropIndicator.Visibility = Visibility.Visible;
    }

    private void HideBookmarkDropIndicator()
    {
        _bookmarkDropIndex = -1;
        _bookmarkDropLineX = double.NaN;
        _bookmarkDropLineY = double.NaN;
        if (_bookmarkDropIndicator is not null && _bookmarkDropIndicator.Visibility != Visibility.Collapsed)
            _bookmarkDropIndicator.Visibility = Visibility.Collapsed;
    }

    private void UpdateBookmarkOverflow()
    {
        if (_bookmarksScroll is null || _bookmarksOverflowButton is null || _bookmarksItems is null)
            return;

        // Make sure every button starts visible so we can measure the full set.
        foreach (var button in _bookmarkButtons)
            button.Visibility = Visibility.Visible;

        var scrollWidth = _bookmarksScroll.ActualWidth;
        int firstOverflow = _bookmarkButtons.Count;
        if (scrollWidth > 0 && _bookmarkButtons.Count > 0)
        {
            double used = 0;
            for (int i = 0; i < _bookmarkButtons.Count; i++)
            {
                var width = _bookmarkButtons[i].ActualWidth;
                var add = width + (i > 0 ? 2 : 0);
                if (i > 0 && used + add > scrollWidth + 2)
                {
                    firstOverflow = i;
                    break;
                }
                used += add;
            }
        }

        for (int i = 0; i < _bookmarkButtons.Count; i++)
            _bookmarkButtons[i].Visibility = (i < firstOverflow) ? Visibility.Visible : Visibility.Collapsed;

        var overflow = firstOverflow < _bookmarkButtons.Count;
        // If everything fits, keep the button hidden.
        _bookmarksOverflowButton.Visibility = overflow ? Visibility.Visible : Visibility.Collapsed;
    }
}
