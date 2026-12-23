using System.Numerics;
using Microsoft.UI;
using Microsoft.UI.Composition;
using Microsoft.UI.Composition.SystemBackdrops;
using Microsoft.UI.Input;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.Web.WebView2.Core;
using PBrowser.Core.Models;
using PBrowser.Core.Services;
using PBrowser.Ui;
using PBrowser.Views;
using PBrowser.Views.Pages;
using Windows.ApplicationModel.DataTransfer;
using Windows.Graphics;
using HubSection = PBrowser.Views.HubSection;

namespace PBrowser;

public sealed partial class MainWindow : Window
{
    private const double MinZoom = 0.25;
    private const double MaxZoom = 5.0;

    // Empty strip kept at the right end of the tab strip, before the caption
    // buttons, so tabs and the "+" button never touch the caption buttons.
    private const double TitleBarGripWidth = 48;

    private static readonly double[] ZoomSteps =
    {
        0.25, 0.33, 0.5, 0.67, 0.75, 0.8, 0.9, 1.0, 1.1, 1.25, 1.5, 1.75, 2.0, 2.5, 3.0, 4.0, 5.0
    };

    private readonly AppServices _services;
    private readonly bool _isPrivateWindow;
    private readonly PointInt32? _initialPosition;
    private readonly SolidColorBrush _transparentBrush = new(Colors.Transparent);

    // Layout
    private readonly Grid _root = new();
    private readonly Grid _topChrome = new();
    private readonly StackPanel _stripHost = new();
    private Grid _tabRow = null!;
    private Grid _toolbar = null!;
    private Grid _dragRegion = null!;
    private ColumnDefinition _captionColumn = null!;
    private ScrollViewer _tabScroll = null!;
    private StackPanel _tabPanel = null!;
    private Button _newTabButton = null!;
    private Border _bookmarksBar = null!;
    private ScrollViewer _bookmarksScroll = null!;
    private StackPanel _bookmarksItems = null!;
    private Border _bookmarkDropIndicator = null!;
    private int _bookmarkDropIndex;
    private Button _bookmarksOverflowButton = null!;
    private readonly List<Button> _bookmarkButtons = new();
    private string? _draggedBookmarkId;

    // Toolbar / omnibox
    private Border _addressBarHost = null!;
    private Button _securityButton = null!;
    private FontIcon _securityIcon = null!;
    private TextBox _addressBar = null!;
    private Button _bookmarkButton = null!;
    private FontIcon _bookmarkGlyph = null!;
    private Button _backButton = null!;
    private Button _forwardButton = null!;
    private Button _reloadButton = null!;
    private FontIcon _reloadGlyph = null!;
    private StackPanel _toolbarItemsPanel = null!;
    private Button? _homeButton;
    private Button? _passwordButton;
    private FontIcon? _passwordGlyph;
    private Grid _profileAvatarHost = null!;
    private Button _profileButton = null!;
    private Button _menuButton = null!;
    private ProgressBar _loadingBar = null!;
    private Border _privateBadge = null!;

    private Popup _suggestionsPopup = null!;
    private Border _suggestionsBorder = null!;
    private ListView _suggestionsList = null!;
    private readonly List<SuggestionItem> _suggestions = new();
    private int _suggestionIndex = -1;

    // Main content
    private Grid _mainRow = null!;
    private Grid _rail = null!;
    private Button? _railNewTabButton;
    private Button? _railSettingsButton;
    private readonly Dictionary<HubSection, (Button Button, FontIcon Icon)> _railButtons = new();
    private Grid _contentHost = null!;
    private Border _pageFrame = null!;
    private Border _chromeDivider = null!;
    private CompositionRoundedRectangleGeometry? _pageFrameClipGeometry;
    private Grid _webViewHost = null!;
    private NewTabView _newTabView = null!;
    private HubView _hubView = null!;
    // Created the first time a Settings tab is shown, so a window that never
    // opens Settings does not build its controls.
    private SettingsPage? _settingsView;
    private HubContext _hubContext = null!;

    // Status bar
    private Border _statusBar = null!;
    private TextBlock _statusText = null!;
    private TextBlock _zoomText = null!;

    // Strip: notices, save-password prompt, find bar
    private InfoBar _noticeBar = null!;
    private DispatcherTimer _noticeTimer = null!;
    private Border _savePrompt = null!;
    private TextBlock _saveTitle = null!;
    private TextBlock _saveSubtitle = null!;
    private TextBlock _savePrimaryLabel = null!;
    private DispatcherTimer _savePromptTimer = null!;
    private Border _findBar = null!;
    private TextBox _findBox = null!;
    private TextBlock _findStatus = null!;
    private DispatcherTimer _autoLockTimer = null!;
    private DispatcherTimer _sessionTimer = null!;

    // Menu
    private MenuFlyout _mainMenu = null!;
    private ToggleMenuFlyoutItem _bookmarksBarMenuItem = null!;

    // Browser state
    private readonly List<BrowserTab> _tabs = new();
    private BrowserTab? _activeTab;
    private readonly Stack<ClosedTab> _closedTabs = new();
    private HubSection? _openHub;
    private string _appliedProfileId = "";
    private bool _updatingAddressBar;
    private bool _addressBarUserEditing;
    private string _addressBarUrl = "";
    private bool _addressBarShowingTitle;
    private bool _isFullScreen;
    private bool _userFullScreen;
    private bool _webFullScreen;
    private bool _isClosing;
    private string _activeBackdrop = "Solid";
    private string _appliedChromeSignature = "";
    private InputNonClientPointerSource? _titleBarInput;
    private RectInt32[] _titleBarPassthroughRects = Array.Empty<RectInt32>();

    private readonly Dictionary<Guid, Task<CoreWebView2>> _webViewInitTasks = new();
    private readonly Dictionary<string, ActiveDownload> _downloadOperations = new();
    private WebView2? _extensionHostWebView;
    private Task<CoreWebView2Profile>? _extensionProfileTask;
    private string _runtimeVersion = "Not detected";
    private bool _runtimeAvailable = true;

    public MainWindow(AppServices services, bool isPrivateWindow, string? initialUrl = null, bool startWithNewTab = true, PointInt32? initialPosition = null)
    {
        _services = services;
        _isPrivateWindow = isPrivateWindow;
        _initialPosition = initialPosition;
        _appliedProfileId = services.Settings.Current.ActiveProfileId;

        Title = _isPrivateWindow ? "PBrowser InPrivate" : "PBrowser";
        _root.Background = Palette.NtpBackground;
        _root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        _root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        BuildTopChrome();
        BuildStrip();
        BuildMainArea();
        _appliedChromeSignature = ComputeChromeSignature(services.Settings.Current);
        BuildStatusBar();
        BuildTimers();
        BuildMainMenu();
        _services.NewBrowserVersionAvailable += OnNewBrowserVersionAvailable;

        Content = _root;
        ExtendsContentIntoTitleBar = true;
        ConfigureWindow();
        ApplyThemeSetting();
        ApplyBackdrop();
        InitializeOmnibox();
        InitializeKeyboardAccelerators();

        _root.ActualThemeChanged += (_, _) =>
        {
            UpdatePaletteFromRoot();
            UpdateTitleBarColors();
        };
        _root.SizeChanged += (_, _) =>
        {
            UpdateCaptionReserve();
            PositionSuggestions();
            UpdateTitleBarPassthrough();
        };
        _root.Loaded += Root_Loaded;
        Closed += MainWindow_Closed;

        if (startWithNewTab)
            CreateInitialTab(initialUrl);
    }

    // ------------------------------------------------------------------
    // Window setup
    // ------------------------------------------------------------------

    private void ConfigureWindow()
    {
        try
        {
            var appWindow = AppWindow;
            appWindow.Title = Title;
            var iconPath = ResolveAppIconPath();
            if (iconPath is not null)
                appWindow.SetIcon(iconPath);

            // A torn-off tab opens on the display under the pointer, with its tab
            // under the pointer; other windows open in the center of their display.
            var area = _initialPosition is { } requested
                ? DisplayArea.GetFromPoint(requested, DisplayAreaFallback.Primary)
                : DisplayArea.GetFromWindowId(appWindow.Id, DisplayAreaFallback.Primary);
            var work = area.WorkArea;
            // The restored ("window mode") size is 90% of the work area, so a
            // restored window is large on every display scale and resolution.
            var width = Math.Min(work.Width, Math.Max(1200, (int)Math.Round(work.Width * 0.90)));
            var height = Math.Min(work.Height, Math.Max(800, (int)Math.Round(work.Height * 0.90)));
            var x = work.X + Math.Max(0, (work.Width - width) / 2);
            var y = work.Y + Math.Max(0, (work.Height - height) / 2);

            // Normal windows open maximized. A torn-off tab window opens at the
            // pointer in restored mode.
            var openMaximized = _initialPosition is null;

            var settings = _services.Settings.Current;
            if (_initialPosition is { } position)
            {
                // Keep part of the title bar on the display when the tab is
                // dropped near a screen edge.
                x = Math.Max(work.X - width + 160, Math.Min(position.X, work.X + work.Width - 160));
                y = Math.Max(work.Y, Math.Min(position.Y, work.Y + Math.Max(0, work.Height - 120)));
            }
            else if (!_isPrivateWindow && settings.WindowWidth is int savedWidth && settings.WindowHeight is int savedHeight)
            {
                // Keep the saved window position when it is still on a display,
                // but never restore below the new, larger standard size.
                var saved = new RectInt32(
                    settings.WindowX ?? x,
                    settings.WindowY ?? y,
                    Math.Min(work.Width, Math.Max(width, savedWidth)),
                    Math.Min(work.Height, Math.Max(height, savedHeight)));
                if (IsRectVisibleOnAnyDisplay(saved))
                {
                    width = saved.Width;
                    height = saved.Height;
                    x = Math.Clamp(saved.X, work.X, Math.Max(work.X, work.X + work.Width - width));
                    y = Math.Clamp(saved.Y, work.Y, Math.Max(work.Y, work.Y + work.Height - height));
                }
            }

            appWindow.MoveAndResize(new RectInt32(x, y, width, height));
            if (openMaximized && appWindow.Presenter is OverlappedPresenter presenter)
            {
                try { presenter.Maximize(); } catch { }
            }
        }
        catch
        {
            try { AppWindow.Resize(new SizeInt32(1360, 900)); } catch { }
        }
    }

    /// <summary>
    /// Returns the window icon file. When the Assets folder is missing from the
    /// installed copy, the icon that is embedded in PBrowser.exe is written to
    /// the data folder and used instead.
    /// </summary>
    private static string? ResolveAppIconPath()
    {
        var iconPath = Path.Combine(AppContext.BaseDirectory, "Assets", "PBrowser.ico");
        if (File.Exists(iconPath))
            return iconPath;
        try
        {
            using var stream = typeof(MainWindow).Assembly.GetManifestResourceStream("PBrowser.Assets.PBrowser.ico");
            if (stream is null)
                return null;
            var folder = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "PBrowser");
            Directory.CreateDirectory(folder);
            var fallback = Path.Combine(folder, "PBrowser.ico");
            using (var file = File.Create(fallback))
                stream.CopyTo(file);
            return fallback;
        }
        catch
        {
            return null;
        }
    }

    private static bool IsRectVisibleOnAnyDisplay(RectInt32 rect)
    {
        try
        {
            foreach (var display in DisplayArea.FindAll())
            {
                var work = display.WorkArea;
                var left = Math.Max(rect.X, work.X);
                var top = Math.Max(rect.Y, work.Y);
                var right = Math.Min(rect.X + rect.Width, work.X + work.Width);
                var bottom = Math.Min(rect.Y + rect.Height, work.Y + work.Height);
                if (right - left >= 160 && bottom - top >= 80)
                    return true;
            }
        }
        catch
        {
            // Treat unknown display data as not visible; the window opens centered.
        }
        return false;
    }

    private void SaveWindowPlacement()
    {
        if (_isPrivateWindow)
            return;
        try
        {
            var appWindow = AppWindow;
            var state = (appWindow.Presenter as OverlappedPresenter)?.State ?? OverlappedPresenterState.Restored;
            var updated = SettingsStore.Clone(_services.Settings.Current);
            if (state == OverlappedPresenterState.Maximized)
            {
                if (updated.WindowMaximized)
                    return;
                // Keep the restored bounds that were saved before maximizing.
                updated.WindowMaximized = true;
            }
            else if (state == OverlappedPresenterState.Restored)
            {
                var position = appWindow.Position;
                var size = appWindow.Size;
                if (size.Width < 640 || size.Height < 480)
                    return;
                updated.WindowX = position.X;
                updated.WindowY = position.Y;
                updated.WindowWidth = size.Width;
                updated.WindowHeight = size.Height;
                updated.WindowMaximized = false;
            }
            else
            {
                return;
            }
            // The settings store continues on a worker thread, so waiting here
            // is safe while the window closes.
            _services.Settings.SaveAsync(updated).GetAwaiter().GetResult();
        }
        catch
        {
            // Window placement is a convenience; never block closing on it.
        }
    }

    private void Root_Loaded(object sender, RoutedEventArgs e)
    {
        // The tab strip is the title-bar element. Windows moves the window from
        // the empty parts of the strip with its normal title-bar behavior; the
        // tabs and the "+" button are passthrough regions so they keep XAML
        // pointer input. MainWindow.TitleBar.cs handles tab drag, reorder, and
        // tear-off.
        try { SetTitleBar(_dragRegion); } catch { }
        if (_root.XamlRoot is { } xamlRoot)
        {
            // Caption insets are in physical pixels, so refresh the reserve
            // column and the passthrough regions when the display scale changes.
            xamlRoot.Changed += (_, _) =>
            {
                UpdateCaptionReserve();
                UpdateTitleBarPassthrough();
            };
        }
        UpdateCaptionReserve();
        UpdateTitleBarColors();
        UpdateTitleBarPassthrough();
        CheckRuntime();
        _ = RunAutomaticAppUpdateAsync(immediate: false);
        _ = RefreshPinnedExtensionInfoAsync();
    }

    private void UpdateTitleBarPassthrough()
    {
        if (_dragRegion is null || _root.XamlRoot is null)
            return;
        try
        {
            var xamlRoot = _root.XamlRoot;
            if (_dragRegion.ActualWidth <= 0 || _dragRegion.ActualHeight <= 0)
            {
                ClearTitleBarPassthrough();
                return;
            }

            // _dragRegion is the element passed to SetTitleBar, so Windows treats
            // the whole tab strip as the window title bar: dragging it moves the
            // window with the normal title-bar behavior (snap, double-click
            // maximize, restore under the pointer, system menu). Only the tabs and
            // the new-tab button are punched out as passthrough regions so those
            // keep normal XAML pointer input (tab clicks, tab drag and reorder,
            // tear-off, wheel click, context menu). The gaps between tabs and the
            // empty strip stay native title bar.
            var scale = xamlRoot.RasterizationScale;
            if (scale <= 0)
                scale = 1.0;

            var dragRegion = GetTitleBarPhysicalBounds(_dragRegion, scale);
            if (dragRegion.Width <= 0 || dragRegion.Height <= 0)
            {
                ClearTitleBarPassthrough();
                return;
            }

            // Tabs scroll inside the tab viewport. Anything outside it is clipped
            // and must stay title bar so the grip strip before the caption
            // buttons still drags the window.
            var rects = new List<RectInt32>();
            if (_tabScroll.XamlRoot is not null)
            {
                var viewport = IntersectTitleBarRects(GetTitleBarPhysicalBounds(_tabScroll, scale), dragRegion);
                if (viewport.Width > 0 && viewport.Height > 0)
                {
                    foreach (var tab in _tabs)
                    {
                        if (tab.Root is { } root)
                            AddTitleBarPassthroughRect(rects, root, scale, viewport);
                    }
                    AddTitleBarPassthroughRect(rects, _newTabButton, scale, viewport);
                }
            }

            if (SameTitleBarRects(rects, _titleBarPassthroughRects))
                return;

            // Always clear first: with two or more rects the platform does not
            // reset the previous passthrough regions by itself.
            _titleBarInput ??= InputNonClientPointerSource.GetForWindowId(AppWindow.Id);
            _titleBarInput.ClearRegionRects(NonClientRegionKind.Passthrough);
            if (rects.Count > 0)
                _titleBarInput.SetRegionRects(NonClientRegionKind.Passthrough, rects.ToArray());
            _titleBarPassthroughRects = rects.ToArray();
        }
        catch
        {
            // Keep the default title-bar behavior when the non-client input APIs are unavailable.
        }
    }

    private void ClearTitleBarPassthrough()
    {
        if (_titleBarPassthroughRects.Length == 0)
            return;
        try
        {
            _titleBarInput ??= InputNonClientPointerSource.GetForWindowId(AppWindow.Id);
            _titleBarInput.ClearRegionRects(NonClientRegionKind.Passthrough);
        }
        catch
        {
            // Keep the default title-bar behavior when the non-client input APIs are unavailable.
        }
        _titleBarPassthroughRects = Array.Empty<RectInt32>();
    }

    /// <summary>Element bounds in physical pixels relative to the window's client area.</summary>
    private static RectInt32 GetTitleBarPhysicalBounds(FrameworkElement element, double scale)
    {
        var bounds = element.TransformToVisual(null).TransformBounds(
            new Windows.Foundation.Rect(0, 0, element.ActualWidth, element.ActualHeight));
        var left = (int)Math.Floor(bounds.X * scale);
        var top = (int)Math.Floor(bounds.Y * scale);
        var right = (int)Math.Ceiling((bounds.X + bounds.Width) * scale);
        var bottom = (int)Math.Ceiling((bounds.Y + bounds.Height) * scale);
        return new RectInt32(left, top, Math.Max(0, right - left), Math.Max(0, bottom - top));
    }

    private static RectInt32 IntersectTitleBarRects(RectInt32 a, RectInt32 b)
    {
        var left = Math.Max(a.X, b.X);
        var top = Math.Max(a.Y, b.Y);
        var right = Math.Min(a.X + a.Width, b.X + b.Width);
        var bottom = Math.Min(a.Y + a.Height, b.Y + b.Height);
        return right > left && bottom > top
            ? new RectInt32(left, top, right - left, bottom - top)
            : default;
    }

    private static void AddTitleBarPassthroughRect(List<RectInt32> rects, FrameworkElement element, double scale, RectInt32 clip)
    {
        if (element.XamlRoot is null || element.Visibility != Visibility.Visible)
            return;
        if (element.ActualWidth <= 0 || element.ActualHeight <= 0)
            return;
        var rect = IntersectTitleBarRects(GetTitleBarPhysicalBounds(element, scale), clip);
        if (rect.Width > 0 && rect.Height > 0)
            rects.Add(rect);
    }

    private static bool SameTitleBarRects(List<RectInt32> rects, RectInt32[] previous)
    {
        if (rects.Count != previous.Length)
            return false;
        for (var i = 0; i < previous.Length; i++)
        {
            if (rects[i].X != previous[i].X || rects[i].Y != previous[i].Y
                || rects[i].Width != previous[i].Width || rects[i].Height != previous[i].Height)
                return false;
        }
        return true;
    }

    private void UpdateCaptionReserve()
    {
        // AppWindowTitleBar insets are in physical pixels. XAML column widths are
        // in DIPs, so divide by the display scale. At 150% the caption buttons
        // take 138 DIPs (207 px); using 207 directly left a dead, non-draggable
        // strip between the drag region and the caption buttons.
        var scale = 1.0;
        if (_root.XamlRoot is { RasterizationScale: > 0 } xamlRoot)
            scale = xamlRoot.RasterizationScale;

        var reserve = 138.0;
        try
        {
            var inset = AppWindow.TitleBar.RightInset;
            if (inset > 0)
                reserve = inset / scale;
        }
        catch { }
        if (_captionColumn is not null && Math.Abs(_captionColumn.Width.Value - reserve) > 0.5)
            _captionColumn.Width = new GridLength(reserve);
    }

    private void UpdateTitleBarColors()
    {
        try
        {
            var bar = AppWindow.TitleBar;
            bar.ButtonBackgroundColor = Colors.Transparent;
            bar.ButtonInactiveBackgroundColor = Colors.Transparent;
            bar.ButtonHoverBackgroundColor = Palette.SubtleHover.Color;
            bar.ButtonPressedBackgroundColor = Palette.SubtlePressed.Color;
            bar.ButtonForegroundColor = Palette.TextPrimary.Color;
            bar.ButtonInactiveForegroundColor = Palette.TextTertiary.Color;
            bar.ButtonHoverForegroundColor = Palette.TextPrimary.Color;
            bar.ButtonPressedForegroundColor = Palette.TextSecondary.Color;
        }
        catch { }
    }

    private void ApplyThemeSetting()
    {
        _root.RequestedTheme = _services.Settings.Current.Theme switch
        {
            "Light" => ElementTheme.Light,
            "Dark" => ElementTheme.Dark,
            _ => ElementTheme.Default
        };
        UpdatePaletteFromRoot();
        UpdateTitleBarColors();
    }

    private void UpdatePaletteFromRoot()
    {
        var dark = _root.ActualTheme switch
        {
            ElementTheme.Dark => true,
            ElementTheme.Light => false,
            _ => Application.Current.RequestedTheme == ApplicationTheme.Dark
        };
        Palette.SetDark(dark);
    }

    /// <summary>Applies Mica (Windows 11), falls back to Desktop Acrylic, then a solid color.</summary>
    private void ApplyBackdrop()
    {
        if (!_services.Settings.Current.UseMica)
        {
            SystemBackdrop = null;
            _activeBackdrop = "Solid";
        }
        else if (MicaController.IsSupported())
        {
            SystemBackdrop = new MicaBackdrop { Kind = MicaKind.Base };
            _activeBackdrop = "Mica";
        }
        else if (DesktopAcrylicController.IsSupported())
        {
            SystemBackdrop = new DesktopAcrylicBackdrop();
            _activeBackdrop = "Acrylic";
        }
        else
        {
            SystemBackdrop = null;
            _activeBackdrop = "Solid";
        }

        _root.Background = _activeBackdrop == "Solid" ? Palette.WindowFallback : Palette.NtpBackground;
    }

    private void OnSettingsChanged()
    {
        ApplySettingsToWindow();
        try { App.Current.NotifySettingsChanged(this); } catch { }
    }

    /// <summary>Called by App for every other window after settings are saved.</summary>
    internal void OnSettingsChangedExternally()
    {
        try
        {
            ApplySettingsToWindow();
        }
        catch (Exception ex)
        {
            CrashReporter.Report("Apply settings", ex);
        }
    }

    private void ApplySettingsToWindow()
    {
        var settings = _services.Settings.Current;
        ApplyThemeSetting();
        Palette.ApplyAccentSetting(_services.Settings.Current.UseSystemAccentColor, _services.Settings.Current.AccentColor);
        ApplyBackdrop();

        // Rebuilding the toolbar and the sidebar is only needed when one of
        // their items changed; theme and other settings leave them alone.
        var chromeSignature = ComputeChromeSignature(settings);
        if (!string.Equals(chromeSignature, _appliedChromeSignature, StringComparison.Ordinal))
        {
            _appliedChromeSignature = chromeSignature;
            ApplyChromeCustomization();
        }

        RefreshBookmarksBar();
        UpdateBackdropAwareness();
        ApplyPageFrame();
        UpdateProfileButton();
        ApplyColorSchemeToTabs(settings);
        _settingsView?.Refresh();
        RefreshNewTabIfVisible();

        var activeProfileId = settings.ActiveProfileId;
        if (!string.Equals(activeProfileId, _appliedProfileId, StringComparison.OrdinalIgnoreCase))
        {
            _appliedProfileId = activeProfileId;
            _ = ReloadTabsForProfileChangeAsync();
            try { App.Current.NotifyProfileChanged(this); } catch { }
        }
        ApplyMemorySaver();
    }

    /// <summary>Applies the dark color scheme flag to the WebView2 profile of open tabs.</summary>
    private void ApplyColorSchemeToTabs(BrowserSettings settings)
    {
        var scheme = settings.ForceDarkMode
            ? CoreWebView2PreferredColorScheme.Dark
            : CoreWebView2PreferredColorScheme.Auto;
        foreach (var tab in _tabs)
        {
            if (tab.Kind != BrowserTabKind.Web)
                continue;
            try
            {
                var profile = tab.WebView?.CoreWebView2?.Profile;
                if (profile is not null && profile.PreferredColorScheme != scheme)
                    profile.PreferredColorScheme = scheme;
            }
            catch
            {
                // Keep the current color scheme when the profile cannot change it.
            }
        }
    }

    private void UpdateBackdropAwareness()
    {
        // Pages and the new-tab surface use shared brushes, so only the root
        // fallback and the title-bar colours need to be refreshed here.
        _root.Background = _activeBackdrop == "Solid" ? Palette.WindowFallback : Palette.NtpBackground;
        UpdateTitleBarColors();
    }

    /// <summary>
    /// Shows or removes the frame around the page: rounded corners, a thin
    /// border, and a small gap from the window edge. Full screen always fills
    /// the window.
    /// </summary>
    private void ApplyPageFrame()
    {
        if (_pageFrame is null || _contentHost is null)
            return;
        var enabled = _services.Settings.Current.ShowPageFrame && !_isFullScreen;
        // Smaller gap around the page so the frame is not too big.
        _pageFrame.Margin = enabled ? new Thickness(4, 0, 4, 4) : new Thickness(0);
        _pageFrame.CornerRadius = enabled ? new CornerRadius(8) : new CornerRadius(0);
        // The frame is the single line around the page that divides all UI
        // elements, so it keeps a full border (top included).
        _pageFrame.BorderThickness = enabled ? new Thickness(1) : new Thickness(0);
        _pageFrame.BorderBrush = enabled ? Palette.CardStroke : null;
        // Hide the status bar top border while the frame is the divider.
        if (_statusBar is not null)
            _statusBar.BorderThickness = enabled ? new Thickness(0) : new Thickness(0, 1, 0, 0);
        UpdatePageFrameClip(enabled);
        // Re-apply after layout so the clip size matches the final frame size.
        DispatcherQueue?.TryEnqueue(() =>
            UpdatePageFrameClip(_services.Settings.Current.ShowPageFrame && !_isFullScreen));
    }

    /// <summary>
    /// Clips the page surface (including WebView2) to the rounded inner corners
    /// with a composition geometric clip. The frame border still shows when the
    /// clip cannot be created.
    /// </summary>
    private void UpdatePageFrameClip(bool enabled)
    {
        if (_contentHost is null)
            return;
        try
        {
            var visual = ElementCompositionPreview.GetElementVisual(_contentHost);
            if (!enabled)
            {
                visual.Clip = null;
                _pageFrameClipGeometry = null;
                return;
            }
            var compositor = visual.Compositor;
            if (_pageFrameClipGeometry is null)
            {
                _pageFrameClipGeometry = compositor.CreateRoundedRectangleGeometry();
                visual.Clip = compositor.CreateGeometricClip(_pageFrameClipGeometry);
            }
            _pageFrameClipGeometry.CornerRadius = new Vector2(7f, 7f);
            _pageFrameClipGeometry.Size = new Vector2(
                (float)Math.Max(0, _contentHost.ActualWidth),
                (float)Math.Max(0, _contentHost.ActualHeight));
        }
        catch
        {
            // Keep the frame border without the clip when composition is unavailable.
        }
    }

    // ------------------------------------------------------------------
    // Chrome construction
    // ------------------------------------------------------------------

    private void BuildTopChrome()
    {
        _topChrome.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _topChrome.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _topChrome.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _topChrome.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        _tabRow = BuildTabRow();
        _toolbar = BuildToolbar();
        _bookmarksBar = BuildBookmarksBar();
        _chromeDivider = new Border
        {
            Height = 1,
            Background = Palette.Divider,
            Visibility = Visibility.Collapsed
        };

        Grid.SetRow(_tabRow, 0);
        Grid.SetRow(_toolbar, 1);
        Grid.SetRow(_bookmarksBar, 2);
        Grid.SetRow(_chromeDivider, 3);
        _topChrome.Children.Add(_tabRow);
        _topChrome.Children.Add(_toolbar);
        _topChrome.Children.Add(_bookmarksBar);
        _topChrome.Children.Add(_chromeDivider);

        Grid.SetRow(_topChrome, 0);
        _root.Children.Add(_topChrome);
    }

    private Grid BuildTabRow()
    {
        var row = new Grid { Height = 40, ColumnSpacing = 0 };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        _captionColumn = new ColumnDefinition { Width = new GridLength(142) };
        row.ColumnDefinitions.Add(_captionColumn);

        // The tab strip lives inside the title-bar element. Tabs and the "+"
        // button are punched out as passthrough regions (UpdateTitleBarPassthrough)
        // so they keep XAML pointer input; the gaps and the empty strip stay
        // native title bar and move the window with the system behavior.
        _dragRegion = new Grid
        {
            Background = _transparentBrush,
            VerticalAlignment = VerticalAlignment.Stretch,
            HorizontalAlignment = HorizontalAlignment.Stretch
        };
        Grid.SetColumn(_dragRegion, 0);
        row.Children.Add(_dragRegion);

        _tabScroll = new ScrollViewer
        {
            HorizontalScrollBarVisibility = ScrollBarVisibility.Hidden,
            VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
            HorizontalScrollMode = ScrollMode.Auto,
            VerticalScrollMode = ScrollMode.Disabled,
            VerticalAlignment = VerticalAlignment.Stretch,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            // Leave an empty strip at the right end of the tab strip, before the
            // caption buttons. Tabs and the "+" button never cover it.
            Margin = new Thickness(0, 0, TitleBarGripWidth, 0)
        };
        _tabPanel = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(8, 0, 8, 0),
            Background = _transparentBrush
        };

        // Fluent motion: new tabs animate in and the remaining tabs slide
        // to their new positions when a tab is opened or closed. The entrance
        // transition is kept in a field so a tab drag can pause it while the
        // dragged tab changes slots.
        var entrance = new EntranceThemeTransition { IsStaggeringEnabled = false, FromHorizontalOffset = 28, FromVerticalOffset = 0 };
        _tabEntranceTransition = entrance;
        _tabPanel.ChildrenTransitions = new TransitionCollection
        {
            entrance,
            new RepositionThemeTransition()
        };

        // The "+" button sits directly after the last tab, like in the design.
        _newTabButton = Fluent.IconButton("\uE710", "New tab (Ctrl+T)", (_, _) => NewTab(), 12, 24, 24, 6);
        _newTabButton.Margin = new Thickness(2, 14, 0, 6);
        _newTabButton.VerticalAlignment = VerticalAlignment.Center;
        _tabPanel.Children.Add(_newTabButton);

        _tabScroll.Content = _tabPanel;
        Grid.SetColumn(_tabScroll, 0);
        _dragRegion.Children.Add(_tabScroll);

        // Keep the passthrough regions aligned with the tabs when the strip, the
        // tab panel, or the tab viewport changes size or scrolls.
        _dragRegion.SizeChanged += (_, _) => UpdateTitleBarPassthrough();
        _tabScroll.SizeChanged += (_, _) => UpdateTitleBarPassthrough();
        _tabScroll.ViewChanged += (_, _) => UpdateTitleBarPassthrough();
        _tabPanel.SizeChanged += (_, _) => UpdateTitleBarPassthrough();
        // LayoutUpdated runs after every arrange pass. When the strip does not
        // overflow, adding, removing or moving a tab changes no panel or window
        // size, so SizeChanged never fires; without this hook the new tab and
        // the shifted tabs kept stale passthrough rects and lost mouse input.
        _tabPanel.LayoutUpdated += (_, _) => UpdateTitleBarPassthrough();

        return row;
    }

    private Grid BuildToolbar()
    {
        var bar = new Grid
        {
            Height = 46,
            Padding = new Thickness(8, 0, 8, 0),
            ColumnSpacing = 2
        };
        // Columns: 0 back, 1 forward, 2 reload, 3 toolbar buttons, 4 media
        // control, 5 address bar, 6 InPrivate badge, 7 profile, 8 menu.
        for (var i = 0; i < 9; i++)
            bar.ColumnDefinitions.Add(new ColumnDefinition
            {
                Width = i == 5 ? new GridLength(1, GridUnitType.Star) : GridLength.Auto
            });

        // Toolbar buttons are icon-only: no background or border in any state.
        _backButton = Fluent.ToolbarButton("\uE72B", "Back (Alt+Left)", (_, _) => GoBack());
        _forwardButton = Fluent.ToolbarButton("\uE72A", "Forward (Alt+Right)", (_, _) => GoForward());
        _reloadGlyph = Fluent.Icon("\uE72C", 16, Palette.TextPrimary);
        _reloadButton = Fluent.ToolbarButton(_reloadGlyph, "Reload (Ctrl+R)", (_, _) => ReloadOrStop());

        AddToolbarChild(bar, _backButton, 0);
        AddToolbarChild(bar, _forwardButton, 1);
        AddToolbarChild(bar, _reloadButton, 2);

        // Customizable toolbar buttons (Home, Bookmarks, History, Downloads,
        // Passwords, Extensions, Settings) sit between Reload and the address bar.
        _toolbarItemsPanel = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 0,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(2, 0, 0, 0)
        };
        AddToolbarChild(bar, _toolbarItemsPanel, 3);

        // Media icon for the page that is playing audio or video. It opens a
        // flyout with the cover, title, and controls.
        _mediaButton = BuildMediaControl();
        AddToolbarChild(bar, _mediaButton, 4);

        // Address bar
        _addressBarHost = new Border
        {
            Height = 34,
            CornerRadius = new CornerRadius(8),
            Background = Palette.InputFill,
            BorderBrush = Palette.TabStroke,
            BorderThickness = new Thickness(1),
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(6, 0, 6, 0)
        };

        var addressGrid = new Grid();
        addressGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        addressGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        addressGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        // The lock (or warning) icon opens the site information panel: connection
        // security, cookies, and permissions for this site.
        _securityIcon = Fluent.Icon("\uE774", 14, Palette.TextSecondary);
        _securityIcon.Margin = new Thickness(9, 0, 3, 0);
        _securityButton = Fluent.ToolbarButton((UIElement)_securityIcon, "View site information", (_, _) => _ = ShowSiteInfoAsync(), 30, 28);
        ToolTipService.SetToolTip(_securityButton, "View site information");
        Grid.SetColumn(_securityButton, 0);
        addressGrid.Children.Add(_securityButton);

        _addressBar = new TextBox
        {
            PlaceholderText = "Search or enter web address",
            Background = _transparentBrush,
            BorderBrush = _transparentBrush,
            BorderThickness = new Thickness(0),
            Foreground = Palette.TextPrimary,
            FontSize = 14,
            Padding = new Thickness(0),
            MinHeight = 0,
            Height = 32,
            VerticalAlignment = VerticalAlignment.Center,
            VerticalContentAlignment = VerticalAlignment.Center,
                        Margin = new Thickness(4, 0, 4, 0)
        };

        Fluent.CenterTextBoxText(_addressBar);
        foreach (var key in new[] { "TextControlBackground", "TextControlBackgroundPointerOver", "TextControlBackgroundFocused", "TextControlBackgroundDisabled", "TextControlBorderBrush", "TextControlBorderBrushPointerOver", "TextControlBorderBrushFocused", "TextControlBorderBrushDisabled" })
            _addressBar.Resources[key] = _transparentBrush;
        _addressBar.CanDrag = true;
        _addressBar.DragStarting += (_, e) =>
        {
            var text = _addressBar.SelectedText;
            if (string.IsNullOrWhiteSpace(text))
                text = _addressBar.Text;
            if (!string.IsNullOrWhiteSpace(text))
            {
                e.Data.SetText(text);
                e.AllowedOperations = DataPackageOperation.Copy | DataPackageOperation.Move;
            }
        };
        Grid.SetColumn(_addressBar, 1);
        addressGrid.Children.Add(_addressBar);

        _bookmarkGlyph = Fluent.Icon("\uE734", 14, Palette.TextSecondary);
        _bookmarkButton = Fluent.ToolbarButton(_bookmarkGlyph, "Bookmark this page (Ctrl+D)", (_, _) => ToggleBookmark(), 28, 28);
        _bookmarkButton.Margin = new Thickness(0, 0, 3, 0);
        Grid.SetColumn(_bookmarkButton, 2);
        addressGrid.Children.Add(_bookmarkButton);

        _addressBarHost.Child = addressGrid;
        Grid.SetColumn(_addressBarHost, 5);
        bar.Children.Add(_addressBarHost);

        _privateBadge = Fluent.Pill("InPrivate", Palette.CardBackgroundStrong, Palette.TextPrimary);
        _privateBadge.Margin = new Thickness(4, 0, 4, 0);
        _privateBadge.Visibility = _isPrivateWindow ? Visibility.Visible : Visibility.Collapsed;
        ToolTipService.SetToolTip(_privateBadge, "InPrivate window: history and cookies from this window are not saved.");
        Grid.SetColumn(_privateBadge, 6);
        bar.Children.Add(_privateBadge);

        // Active profile button: avatar plus a menu to switch, add, or manage profiles.
        _profileAvatarHost = new Grid { Width = 28, Height = 28 };
        _profileAvatarHost.Children.Add(Fluent.Avatar("Personal", 0, 26));
        _profileButton = Fluent.ToolbarButton((UIElement)_profileAvatarHost, "Profile", (_, _) => ShowProfileMenu());
        AddToolbarChild(bar, _profileButton, 7);

        _menuButton = Fluent.ToolbarButton("\uE712", "Settings and more", (_, _) => ShowMainMenu());
        AddToolbarChild(bar, _menuButton, 8);

        _loadingBar = new ProgressBar
        {
            IsIndeterminate = true,
            Height = 2,
            VerticalAlignment = VerticalAlignment.Bottom,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            Foreground = Palette.Accent,
            Visibility = Visibility.Collapsed
        };
        Grid.SetColumn(_loadingBar, 0);
        Grid.SetColumnSpan(_loadingBar, 9);
        bar.Children.Add(_loadingBar);

        RebuildToolbarItems();

        var toolbarFlyout = new MenuFlyout();
        toolbarFlyout.Opening += (_, _) =>
        {
            toolbarFlyout.Items.Clear();
            var reopenClosedTabItem = new MenuFlyoutItem
            {
                Text = "Reopen closed tab",
                IsEnabled = _closedTabs.Count > 0,
                Icon = Fluent.Icon("\uE7A7", 14, Palette.TextPrimary)
            };
            reopenClosedTabItem.Click += (_, _) => ReopenClosedTab();
            toolbarFlyout.Items.Add(reopenClosedTabItem);
            if (_closedTabs.Count > 0)
            {
                var recentMenu = new MenuFlyoutSubItem { Text = "Recently closed" };
                foreach (var closed in _closedTabs.Take(10))
                {
                    var item = new MenuFlyoutItem { Text = string.IsNullOrWhiteSpace(closed.Title) ? closed.Url : closed.Title };
                    var url = closed.Url;
                    item.Click += (_, _) => OpenNewTab(url, background: false);
                    recentMenu.Items.Add(item);
                }
                toolbarFlyout.Items.Add(recentMenu);
            }
        };
        bar.ContextFlyout = toolbarFlyout;

        return bar;
    }

    private async Task HandleSidebarDropAsync(DragEventArgs e)
    {
        try
        {
            string? url = null;
            string title = "";
            if (e.DataView.Contains(StandardDataFormats.Text))
            {
                var text = (await e.DataView.GetTextAsync())?.Trim() ?? "";
                if (UrlHelper.TryNormalizeSiteUrl(text, out var normalized))
                {
                    url = normalized;
                    title = UrlHelper.GetDisplayHost(normalized);
                }
                else
                {
                    var dragged = _services.Bookmarks.FindById(text);
                    if (dragged is not null)
                    {
                        url = dragged.Url;
                        title = dragged.Title;
                    }
                }
            }
            if (url is null && e.DataView.Contains(StandardDataFormats.Uri))
            {
                var uri = await e.DataView.GetUriAsync();
                if (uri is not null && UrlHelper.TryNormalizeSiteUrl(uri.AbsoluteUri, out var normalized))
                {
                    url = normalized;
                    title = string.IsNullOrWhiteSpace(uri.Host) ? "" : uri.Host;
                }
            }
            if (string.IsNullOrWhiteSpace(url))
                return;
            await _services.Bookmarks.AddAsync(string.IsNullOrWhiteSpace(title) ? UrlHelper.GetDisplayHost(url) : title, url);
            RefreshBookmarksBar();
            ShowNotice("Added bookmark", NoticeKind.Success);
        }
        catch
        {
            // Ignore malformed drops.
        }
    }

    private static void AddToolbarChild(Grid bar, FrameworkElement element, int column)
    {
        Grid.SetColumn(element, column);
        bar.Children.Add(element);
    }

    private Border BuildBookmarksBar()
    {
        _bookmarksItems = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 2,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(8, 0, 4, 0)
        };
        _bookmarksItems.AllowDrop = true;
        _bookmarkDropIndicator = new Border
        {
            Width = 3,
            Height = 24,
            Background = Palette.Accent,
            CornerRadius = new CornerRadius(2),
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(1, 0, 1, 0),
            Visibility = Visibility.Collapsed
        };
        _bookmarksItems.DragOver += (s, e) =>
        {
            e.AcceptedOperation = DataPackageOperation.Move | DataPackageOperation.Copy;
            e.DragUIOverride.IsGlyphVisible = false;
            e.DragUIOverride.Caption = "Move";
            e.Handled = true;
            UpdateBookmarkDropIndicator(null, e);
        };
        _bookmarksItems.DragLeave += (_, _) => HideBookmarkDropIndicator();
        _bookmarksItems.Drop += async (s, e) =>
        {
            e.Handled = true;
            var index = _bookmarkDropIndex;
            HideBookmarkDropIndicator();
            await HandleBookmarkDropAsync(e, null, index);
        };
        _bookmarksScroll = new ScrollViewer
        {
            AllowDrop = true,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Hidden,
            VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
            HorizontalScrollMode = ScrollMode.Disabled,
            VerticalScrollMode = ScrollMode.Disabled,
            Content = _bookmarksItems,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Center
        };
        _bookmarksScroll.SizeChanged += (_, _) => UpdateBookmarkOverflow();

        _bookmarksOverflowButton = new Button
        {
            Content = Fluent.Icon("\uE70D", 14, Palette.TextSecondary),
            Width = 28,
            Height = 28,
            MinWidth = 0,
            MinHeight = 0,
            Padding = new Thickness(0),
            Background = _transparentBrush,
            BorderThickness = new Thickness(0),
            CornerRadius = new CornerRadius(5),
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(4, 0, 0, 0),
            Visibility = Visibility.Collapsed
        };
        _bookmarksOverflowButton.Click += (_, _) => ShowBookmarkOverflowFlyout();

        var grid = new Grid { ColumnSpacing = 8 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(_bookmarksScroll, 0);
        grid.Children.Add(_bookmarksScroll);
        Grid.SetColumn(_bookmarksOverflowButton, 1);
        grid.Children.Add(_bookmarksOverflowButton);

        var border = new Border
        {
            Height = 34,
            Background = _transparentBrush,
            BorderBrush = Palette.Divider,
            BorderThickness = new Thickness(0),
            Child = grid,
            Visibility = Visibility.Collapsed
        };
        border.AllowDrop = true;
        border.DragOver += (_, e) =>
        {
            e.AcceptedOperation = DataPackageOperation.Copy | DataPackageOperation.Move;
            e.DragUIOverride.IsGlyphVisible = false;
            e.DragUIOverride.Caption = "Add";
            e.Handled = true;
        };
        border.Drop += async (_, e) =>
        {
            e.Handled = true;
            await HandleBookmarkDropAsync(e, null);
        };
        _bookmarksScroll.DragOver += (_, e) =>
        {
            e.AcceptedOperation = DataPackageOperation.Copy | DataPackageOperation.Move;
            e.DragUIOverride.IsGlyphVisible = false;
            e.DragUIOverride.Caption = "Add";
            e.Handled = true;
        };
        _bookmarksScroll.Drop += async (_, e) =>
        {
            e.Handled = true;
            await HandleBookmarkDropAsync(e, null);
        };
        border.SizeChanged += (_, _) => UpdateBookmarkOverflow();
        _bookmarksBar = border;
        return border;
    }

    private void BuildStrip()
    {
        _stripHost.Orientation = Orientation.Vertical;
        _stripHost.Spacing = 6;
        _stripHost.Margin = new Thickness(8, 8, 8, 0);
        _stripHost.Visibility = Visibility.Collapsed;

        _noticeBar = new InfoBar
        {
            IsOpen = false,
            IsClosable = true,
            Visibility = Visibility.Collapsed,
            HorizontalAlignment = HorizontalAlignment.Stretch
        };
        _noticeBar.CloseButtonClick += (_, _) =>
        {
            _noticeTimer.Stop();
            _noticeBar.IsOpen = false;
            _noticeBar.Visibility = Visibility.Collapsed;
            UpdateStripHost();
        };
        _stripHost.Children.Add(_noticeBar);

        // Save-password prompt
        var promptGrid = new Grid { ColumnSpacing = 10 };
        promptGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        promptGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        promptGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var keyTile = new Border
        {
            Width = 32,
            Height = 32,
            CornerRadius = new CornerRadius(8),
            Background = Palette.AccentSubtle,
            VerticalAlignment = VerticalAlignment.Center,
            Child = Fluent.Icon("\uE8D7", 15, Palette.AccentText)
        };
        Grid.SetColumn(keyTile, 0);
        promptGrid.Children.Add(keyTile);

        var promptText = new StackPanel { Spacing = 1, VerticalAlignment = VerticalAlignment.Center };
        _saveTitle = Fluent.Strong("Save password?", 13, Palette.TextPrimary, ellipsis: true);
        _saveSubtitle = Fluent.Caption("", ellipsis: true);
        promptText.Children.Add(_saveTitle);
        promptText.Children.Add(_saveSubtitle);
        Grid.SetColumn(promptText, 1);
        promptGrid.Children.Add(promptText);

        var promptActions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, VerticalAlignment = VerticalAlignment.Center };
        _savePrimaryLabel = Fluent.Text("Save", 13, Microsoft.UI.Text.FontWeights.SemiBold, Palette.OnAccent);
        var primaryContent = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, VerticalAlignment = VerticalAlignment.Center };
        primaryContent.Children.Add(_savePrimaryLabel);
        var saveButton = new Button
        {
            Content = primaryContent,
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(14, 6, 14, 6),
            MinHeight = 30,
            MinWidth = 0
        };
        if (Application.Current.Resources.TryGetValue("AccentButtonStyle", out var style) && style is Style accentStyle)
            saveButton.Style = accentStyle;
        saveButton.Click += async (_, _) => await AcceptSavePromptAsync();
        promptActions.Children.Add(saveButton);

        var notNow = Fluent.SecondaryButton("Not now", (_, _) => DismissSavePrompt(clearPending: true));
        notNow.Padding = new Thickness(12, 6, 12, 6);
        notNow.MinHeight = 30;
        promptActions.Children.Add(notNow);

        var closePrompt = Fluent.IconButton("\uE711", "Close", (_, _) => DismissSavePrompt(clearPending: true), 10, 28, 28);
        promptActions.Children.Add(closePrompt);

        Grid.SetColumn(promptActions, 2);
        promptGrid.Children.Add(promptActions);

        _savePrompt = new Border
        {
            Background = Palette.CardBackgroundStrong,
            BorderBrush = Palette.CardStroke,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(10, 8, 10, 8),
            Child = promptGrid,
            Visibility = Visibility.Collapsed
        };
        _stripHost.Children.Add(_savePrompt);

        // Find bar
        var findPanel = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, VerticalAlignment = VerticalAlignment.Center };
        findPanel.Children.Add(Fluent.Icon("\uE721", 14, Palette.TextSecondary));
        _findBox = new TextBox
        {
            PlaceholderText = "Find on page",
            Width = 240,
            FontSize = 13,
            Padding = new Thickness(8, 5, 8, 5),
            MinHeight = 30,
            Background = Palette.InputFill,
            Foreground = Palette.TextPrimary,
            BorderBrush = Palette.CardStroke,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(6)
        };
        findPanel.Children.Add(_findBox);
        _findStatus = Fluent.Caption("");
        _findStatus.MinWidth = 64;
        _findStatus.Margin = new Thickness(4, 0, 4, 0);
        findPanel.Children.Add(_findStatus);
        findPanel.Children.Add(Fluent.IconButton("\uE70E", "Previous match (Shift+Enter)", async (_, _) => await FindInPageAsync(true), 11, 28, 28));
        findPanel.Children.Add(Fluent.IconButton("\uE70D", "Next match (Enter)", async (_, _) => await FindInPageAsync(false), 11, 28, 28));
        findPanel.Children.Add(Fluent.IconButton("\uE711", "Close find bar (Esc)", (_, _) => HideFindBar(), 10, 28, 28));

        _findBar = new Border
        {
            Background = Palette.CardBackgroundStrong,
            BorderBrush = Palette.CardStroke,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(10, 6, 10, 6),
            HorizontalAlignment = HorizontalAlignment.Left,
            Child = findPanel,
            Visibility = Visibility.Collapsed
        };
        _stripHost.Children.Add(_findBar);

        Grid.SetRow(_stripHost, 1);
        _root.Children.Add(_stripHost);
    }

    private void BuildMainArea()
    {
        _mainRow = new Grid();
        _mainRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        _mainRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        // The rail (sidebar) is rebuilt from settings: pinned apps, visible
        // buttons, and a left/right position chosen in the customize dialog.
        _rail = new Grid { Width = 48 };
        _rail.AllowDrop = true;
        _rail.DragOver += (_, e) =>
        {
            e.AcceptedOperation = DataPackageOperation.Move | DataPackageOperation.Copy;
            e.DragUIOverride.IsGlyphVisible = false;
            e.DragUIOverride.Caption = "Add";
            e.Handled = true;
        };
        _rail.Drop += async (_, e) =>
        {
            e.Handled = true;
            await HandleSidebarDropAsync(e);
        };
        Grid.SetColumn(_rail, 0);
        _mainRow.Children.Add(_rail);

        _contentHost = new Grid();
        _webViewHost = new Grid();
        _contentHost.Children.Add(_webViewHost);

        _newTabView = new NewTabView(_services) { Visibility = Visibility.Collapsed };
        _newTabView.NavigateRequested += input => SubmitAddressInput(input);
        _newTabView.OpenInNewTabRequested += url => OpenNewTab(url, background: false);
        _newTabView.OpenHubRequested += section => OpenHub(section);
        _newTabView.CustomizeRequested += () => _ = ShowNewTabCustomizeDialogAsync();
        _contentHost.Children.Add(_newTabView);

        _hubContext = BuildHubContext();
        _hubView = new HubView(_hubContext) { Visibility = Visibility.Collapsed };
        _hubView.CloseRequested += CloseHub;
        _contentHost.Children.Add(_hubView);

        // The page sits in a thin frame with rounded corners. ApplyPageFrame
        // removes the frame, the corners, and the gap when the setting is off.
        _pageFrame = new Border
        {
            Child = _contentHost,
            Background = _transparentBrush,
            CornerRadius = new CornerRadius(0),
            BorderThickness = new Thickness(0)
        };
        _contentHost.SizeChanged += (_, _) =>
            UpdatePageFrameClip(_services.Settings.Current.ShowPageFrame && !_isFullScreen);
        _pageFrame.SizeChanged += (_, _) =>
            UpdatePageFrameClip(_services.Settings.Current.ShowPageFrame && !_isFullScreen);
        Grid.SetColumn(_pageFrame, 1);
        _mainRow.Children.Add(_pageFrame);

        Grid.SetRow(_mainRow, 2);
        _root.Children.Add(_mainRow);

        RebuildSidebar();
        ApplySidebarSide();
    }

    private Button CreateRailButton(string glyph, string tooltip, Action onClick)
    {
        var icon = Fluent.Icon(glyph, 17, Palette.TextSecondary);
        var button = new Button
        {
            Content = icon,
            Width = 36,
            Height = 36,
            MinWidth = 0,
            MinHeight = 0,
            Padding = new Thickness(0),
            Background = _transparentBrush,
            BorderThickness = new Thickness(0),
            CornerRadius = new CornerRadius(8),
            HorizontalContentAlignment = HorizontalAlignment.Center,
            VerticalContentAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center
        };
        ToolTipService.SetToolTip(button, tooltip);
        button.Click += (_, _) => onClick();
        return button;
    }

    private void BuildStatusBar()
    {
        _statusText = Fluent.Caption("", ellipsis: true);
        _statusText.Margin = new Thickness(8, 0, 8, 0);
        _zoomText = Fluent.Caption("100%");
        _zoomText.Margin = new Thickness(8, 0, 8, 0);

        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.Children.Add(_statusText);
        Grid.SetColumn(_zoomText, 1);
        grid.Children.Add(_zoomText);

        _statusBar = new Border
        {
            Height = 24,
            Background = _transparentBrush,
            BorderBrush = Palette.Divider,
            BorderThickness = new Thickness(0, 1, 0, 0),
            Child = grid,
            Visibility = Visibility.Collapsed
        };
        Grid.SetRow(_statusBar, 3);
        _root.Children.Add(_statusBar);
    }

    private void BuildTimers()
    {
        _noticeTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(6) };
        _noticeTimer.Tick += (_, _) => HideNotice();

        _savePromptTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(30) };
        _savePromptTimer.Tick += (_, _) => DismissSavePrompt(clearPending: true);

        _autoLockTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(20) };
        _autoLockTimer.Tick += (_, _) =>
        {
            var minutes = _services.Settings.Current.AutoLockMinutes;
            if (minutes <= 0 || !_services.Vault.IsUnlocked)
                return;
            if (_services.Vault.LockIfIdle(TimeSpan.FromMinutes(minutes)))
            {
                OnVaultChanged();
                ShowNotice("Password vault locked after inactivity.", NoticeKind.Informational);
            }
        };
        _autoLockTimer.Start();

        // Session saves are coalesced: the timer restarts on every change and
        // fires once after the user stops opening tabs and pages.
        _sessionTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
        _sessionTimer.Tick += (_, _) =>
        {
            _sessionTimer.Stop();
            App.Current.SaveSessionNow();
        };
    }

    // ------------------------------------------------------------------
    // Shutdown
    // ------------------------------------------------------------------

    private void MainWindow_Closed(object sender, WindowEventArgs args)
    {
        _isClosing = true;
        _sessionTimer?.Stop();
        SaveWindowPlacement();
        App.Current.SaveSessionNow();
        CancelTabDrag();
        try { _mediaBridge?.Dispose(); } catch { }
        _mediaBridge = null;
        _noticeTimer.Stop();
        _savePromptTimer.Stop();
        _autoLockTimer.Stop();
        _services.NewBrowserVersionAvailable -= OnNewBrowserVersionAvailable;

        foreach (var tab in _tabs.ToList())
            DetachWebView(tab);

        foreach (var host in _detachedDownloadHosts.Values.ToList())
        {
            try
            {
                _webViewHost.Children.Remove(host);
                host.Close();
            }
            catch { }
        }
        _detachedDownloadHosts.Clear();

        if (_extensionHostWebView is not null)
        {
            try { _extensionHostWebView.Close(); } catch { }
            _extensionHostWebView = null;
        }
        _downloadOperations.Clear();
        _pendingCredential = null;
    }
}
