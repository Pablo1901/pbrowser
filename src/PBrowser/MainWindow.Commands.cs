using System.Text.Json;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.Web.WebView2.Core;
using PBrowser.Core.Services;
using PBrowser.Ui;
using PBrowser.Views;
using PBrowser.Views.Pages;
using Windows.ApplicationModel.DataTransfer;
using Windows.System;
using HubSection = PBrowser.Views.HubSection;

namespace PBrowser;

public sealed partial class MainWindow
{
    private MenuFlyoutItem? _zoomInItem;
    private MenuFlyoutItem? _zoomOutItem;
    private MenuFlyoutItem? _zoomResetItem;
    private bool _findInitialized;

    private CoreWebView2? ActiveCore()
    {
        var tab = _activeTab;
        return tab is { Kind: BrowserTabKind.Web } ? tab.WebView?.CoreWebView2 : null;
    }

    // ------------------------------------------------------------------
    // Navigation commands
    // ------------------------------------------------------------------

    private void GoBack()
    {
        if (_openHub is not null)
        {
            CloseHub();
            return;
        }
        var core = ActiveCore();
        if (core?.CanGoBack == true)
            core.GoBack();
    }

    private void GoForward()
    {
        if (_openHub is not null)
            return;
        var core = ActiveCore();
        if (core?.CanGoForward == true)
            core.GoForward();
    }

    private void ReloadOrStop()
    {
        if (_openHub is not null)
            return;
        var tab = _activeTab;
        if (tab is not { Kind: BrowserTabKind.Web } || tab.WebView?.CoreWebView2 is not { } core)
            return;
        if (tab.IsLoading)
            core.Stop();
        else
            core.Reload();
    }

    private static void AddMiddleClick(Button button, Action action)
    {
        button.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler((_, e) =>
        {
            if (!e.GetCurrentPoint(button).Properties.IsMiddleButtonPressed)
                return;
            e.Handled = true;
            action();
        }), handledEventsToo: true);
    }

    private static bool IsHistoryTargetUrl(string? url) =>
        !string.IsNullOrWhiteSpace(url) &&
        (UrlHelper.IsHttpUrl(url) ||
         url.StartsWith("file:", StringComparison.OrdinalIgnoreCase) ||
         url.StartsWith("chrome-extension://", StringComparison.OrdinalIgnoreCase));

    private void OpenReloadInNewTab()
    {
        if (_openHub is not null || _isClosing)
            return;
        var tab = _activeTab;
        if (tab is not { Kind: BrowserTabKind.Web })
            return;
        var source = tab.WebView?.CoreWebView2?.Source;
        var url = IsHistoryTargetUrl(source) ? source! : tab.Url;
        if (!IsHistoryTargetUrl(url))
            return;
        OpenNewTab(url, background: false);
    }

    private async Task OpenHistoryStepInNewTabAsync(int delta)
    {
        if (_openHub is not null || _isClosing)
            return;
        var tab = _activeTab;
        if (tab is not { Kind: BrowserTabKind.Web } || tab.WebView?.CoreWebView2 is not { } core)
            return;
        if (delta < 0 && !core.CanGoBack)
            return;
        if (delta > 0 && !core.CanGoForward)
            return;

        string? target = null;
        try
        {
            var json = await core.CallDevToolsProtocolMethodAsync("Page.getNavigationHistory", "{}");
            if (string.IsNullOrWhiteSpace(json))
                return;
            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object ||
                !root.TryGetProperty("currentIndex", out var indexElement) ||
                !indexElement.TryGetInt32(out var currentIndex) ||
                !root.TryGetProperty("entries", out var entries) ||
                entries.ValueKind != JsonValueKind.Array)
                return;
            var targetIndex = currentIndex + delta;
            if (targetIndex < 0 || targetIndex >= entries.GetArrayLength())
                return;
            var entry = entries[targetIndex];
            if (entry.ValueKind == JsonValueKind.Object &&
                entry.TryGetProperty("url", out var urlElement) &&
                urlElement.ValueKind == JsonValueKind.String)
                target = urlElement.GetString();
        }
        catch
        {
            return;
        }

        if (_isClosing || !_tabs.Contains(tab) || !IsHistoryTargetUrl(target))
            return;
        OpenNewTab(target, background: false);
    }

    private void SwitchTab(int delta)
    {
        if (_tabs.Count < 2)
            return;
        var current = _activeTab is null ? 0 : _tabs.IndexOf(_activeTab);
        if (current < 0)
            current = 0;
        var next = (current + delta + _tabs.Count) % _tabs.Count;
        ActivateTab(_tabs[next], focusAddress: false);
    }

    private void ActivateTabIndex(int index)
    {
        if (_tabs.Count == 0)
            return;
        if (index < 0)
            index = _tabs.Count - 1;
        if (index >= _tabs.Count)
            index = _tabs.Count - 1;
        ActivateTab(_tabs[index], focusAddress: false);
    }

    // ------------------------------------------------------------------
    // Zoom
    // ------------------------------------------------------------------

    private void ZoomIn()
    {
        var tab = _activeTab;
        if (tab is not { Kind: BrowserTabKind.Web } || tab.WebView is null)
            return;
        SetZoom(ZoomSteps.FirstOrDefault(z => z > tab.ZoomFactor + 0.001, MaxZoom));
    }

    private void ZoomOut()
    {
        var tab = _activeTab;
        if (tab is not { Kind: BrowserTabKind.Web } || tab.WebView is null)
            return;
        SetZoom(ZoomSteps.LastOrDefault(z => z < tab.ZoomFactor - 0.001, MinZoom));
    }

    private void ResetZoom()
    {
        var tab = _activeTab;
        if (tab is not { Kind: BrowserTabKind.Web } || tab.WebView is null)
            return;
        SetZoom(1.0);
    }

    private void SetZoom(double factor)
    {
        var tab = _activeTab;
        if (tab is not { Kind: BrowserTabKind.Web } || tab.WebView is null)
            return;
        var clamped = Math.Clamp(Math.Round(factor, 2), MinZoom, MaxZoom);
        tab.ZoomFactor = clamped;
        if (tab.WebView.CoreWebView2 is { } core)
            _ = ApplyZoomAsync(tab, core);
        _ = SaveSiteZoomAsync(tab.Url, clamped);
        UpdateStatusBar();
        ShowNotice($"Zoom: {Math.Round(clamped * 100)}%", NoticeKind.Informational, "Zoom");
    }

    // ------------------------------------------------------------------
    // Print, developer tools, full screen
    // ------------------------------------------------------------------

    private void PrintPage()
    {
        var core = ActiveCore();
        if (core is null)
        {
            ShowNotice("Open a web page to print it.", NoticeKind.Informational);
            return;
        }
        try
        {
            core.ShowPrintUI(CoreWebView2PrintDialogKind.Browser);
        }
        catch (Exception ex)
        {
            ShowNotice("Could not open print: " + ex.Message, NoticeKind.Error);
        }
    }

    private void OpenDevTools()
    {
        OpenDockedDevTools();
    }

    private void ToggleFullScreen()
    {
        _userFullScreen = !_userFullScreen;
        ApplyFullScreenState();
    }

    private void ApplyFullScreenState()
    {
        var target = _userFullScreen || _webFullScreen;
        if (target == _isFullScreen)
        {
            UpdateFullScreenCursorWatcher();
            return;
        }
        try
        {
            AppWindow.SetPresenter(target ? Microsoft.UI.Windowing.AppWindowPresenterKind.FullScreen : Microsoft.UI.Windowing.AppWindowPresenterKind.Overlapped);
            _isFullScreen = target;
        }
        catch (Exception ex)
        {
            ShowNotice("Could not change full screen mode: " + ex.Message, NoticeKind.Warning);
        }
        UpdateChromeVisibility();
        ApplyPageFrame();
        RefreshBookmarksBar();
        UpdateStatusBar();
        UpdateFullScreenCursorWatcher();
    }

    private void UpdateChromeVisibility()
    {
        var topVisibility = _isFullScreen ? Visibility.Collapsed : Visibility.Visible;
        if (_topChrome.Visibility != topVisibility)
            _topChrome.Visibility = topVisibility;
        var railVisibility = !_services.Settings.Current.ShowSidebar || (_isFullScreen && _openHub is null)
            ? Visibility.Collapsed
            : Visibility.Visible;
        if (_rail.Visibility != railVisibility)
            _rail.Visibility = railVisibility;
        UpdateStripHost();
        // The title-bar strip is hidden in full screen, so its passthrough holes
        // must not stay behind.
        if (_isFullScreen)
            ClearTitleBarPassthrough();
    }

    // ------------------------------------------------------------------
    // Keyboard shortcuts
    // ------------------------------------------------------------------

    private void InitializeKeyboardAccelerators()
    {
        // Window-level accelerators must not add an automatic tooltip to the
        // root panel. Otherwise hovering the window background shows the first
        // shortcut (Ctrl+T) in a stray tooltip.
        _root.KeyboardAcceleratorPlacementMode = KeyboardAcceleratorPlacementMode.Hidden;

        void Add(VirtualKey key, VirtualKeyModifiers modifiers, Action action)
        {
            var accelerator = new KeyboardAccelerator
            {
                Key = key,
                Modifiers = modifiers
            };
            accelerator.Invoked += (_, args) =>
            {
                args.Handled = true;
                action();
            };
            _root.KeyboardAccelerators.Add(accelerator);
        }

        const VirtualKeyModifiers Ctrl = VirtualKeyModifiers.Control;
        const VirtualKeyModifiers CtrlShift = VirtualKeyModifiers.Control | VirtualKeyModifiers.Shift;
        const VirtualKeyModifiers Alt = VirtualKeyModifiers.Menu;
        const VirtualKeyModifiers None = VirtualKeyModifiers.None;

        Add(VirtualKey.T, Ctrl, NewTab);
        Add(VirtualKey.W, Ctrl, CloseActiveTab);
        Add(VirtualKey.W, CtrlShift, () => Close());
        Add(VirtualKey.N, Ctrl, () => App.Current.CreateWindow(inPrivate: false));
        Add(VirtualKey.N, CtrlShift, () => App.Current.CreateWindow(inPrivate: true));
        Add(VirtualKey.T, CtrlShift, ReopenClosedTab);
        Add(VirtualKey.D, Ctrl, ToggleBookmark);
        Add(VirtualKey.H, Ctrl, () => OpenHub(HubSection.History));
        Add(VirtualKey.J, Ctrl, () => OpenHub(HubSection.Downloads));
        Add(VirtualKey.J, CtrlShift, OpenDevTools);
        Add(VirtualKey.B, CtrlShift, () => _ = SetBookmarksBarAsync(!_services.Settings.Current.ShowBookmarksBar));
        Add(VirtualKey.O, CtrlShift, () => OpenHub(HubSection.Bookmarks));
        Add(VirtualKey.L, Ctrl, () => FocusAddressBar(selectAll: true));
        Add(VirtualKey.K, Ctrl, () => FocusAddressBar(selectAll: true));
        Add(VirtualKey.E, Ctrl, () => FocusAddressBar(selectAll: true));
        Add(VirtualKey.F, Ctrl, OpenFindBar);
        Add(VirtualKey.P, Ctrl, PrintPage);
        Add(VirtualKey.R, Ctrl, ReloadOrStop);
        Add(VirtualKey.F5, None, ReloadOrStop);
        Add(VirtualKey.F11, None, ToggleFullScreen);
        Add(VirtualKey.F12, None, OpenDevTools);
        Add(VirtualKey.Left, Alt, GoBack);
        Add(VirtualKey.Right, Alt, GoForward);
        Add((VirtualKey)189, Ctrl, ZoomOut); // OEM minus
        Add(VirtualKey.Subtract, Ctrl, ZoomOut);
        Add((VirtualKey)187, Ctrl, ZoomIn); // OEM plus / equals
        Add(VirtualKey.Add, Ctrl, ZoomIn);
        Add(VirtualKey.Number0, Ctrl, ResetZoom);
        Add(VirtualKey.NumberPad0, Ctrl, ResetZoom);
        Add(VirtualKey.Tab, Ctrl, () => SwitchTab(1));
        Add(VirtualKey.Tab, CtrlShift, () => SwitchTab(-1));
        Add(VirtualKey.Delete, CtrlShift, () => OpenSettingsTab(SettingsSection.Privacy));

        for (var i = 0; i < 8; i++)
        {
            var index = i;
            Add((VirtualKey)((int)VirtualKey.Number1 + i), Ctrl, () => ActivateTabIndex(index));
        }
        Add(VirtualKey.Number9, Ctrl, () => ActivateTabIndex(-1));
        Add((VirtualKey)188, Ctrl, () => OpenSettingsTab(SettingsSection.Profiles)); // Ctrl+, (OEM comma)
    }

    private void HandleShortcut(string key)
    {
        switch (key)
        {
            case "alt-left": GoBack(); break;
            case "alt-right": GoForward(); break;
            case "reload": ReloadOrStop(); break;
            case "fullscreen": ToggleFullScreen(); break;
            case "devtools": OpenDevTools(); break;
            case "escape":
                // A fullscreen page element handles Escape itself. Do not turn
                // on browser full screen when the page leaves video full screen.
                if (_webFullScreen)
                    break;
                if (_isFullScreen) ToggleFullScreen();
                else if (_findBar.Visibility == Visibility.Visible) HideFindBar();
                break;
            case "reopen-tab": ReopenClosedTab(); break;
            case "new-tab": NewTab(); break;
            case "close-tab": CloseActiveTab(); break;
            case "close-window": Close(); break;
            case "toggle-bookmarks-bar": _ = SetBookmarksBarAsync(!_services.Settings.Current.ShowBookmarksBar); break;
            case "focus-address": FocusAddressBar(selectAll: true); break;
            case "bookmark": ToggleBookmark(); break;
            case "history": OpenHub(HubSection.History); break;
            case "downloads": OpenHub(HubSection.Downloads); break;
            case "find": OpenFindBar(); break;
            case "print": PrintPage(); break;
            case "new-private": App.Current.CreateWindow(inPrivate: true); break;
            case "new-window": App.Current.CreateWindow(inPrivate: false); break;
            case "next-tab": SwitchTab(1); break;
            case "prev-tab": SwitchTab(-1); break;
            case "bookmarks": OpenHub(HubSection.Bookmarks); break;
            case "clear-data": OpenSettingsTab(SettingsSection.Privacy); break;
            case "settings": OpenSettingsTab(SettingsSection.Profiles); break;
            case "zoom-in": ZoomIn(); break;
            case "zoom-out": ZoomOut(); break;
            case "zoom-reset": ResetZoom(); break;
            default:
                if (key.StartsWith("tab-", StringComparison.Ordinal) && int.TryParse(key.AsSpan(4), out var number))
                    ActivateTabIndex(number >= 9 ? -1 : number - 1);
                break;
        }
    }

    // ------------------------------------------------------------------
    // Main menu
    // ------------------------------------------------------------------

    private MenuFlyoutItem AddMenuItem(MenuFlyout menu, string text, string glyph, Action action, string shortcut = "")
    {
        var item = new MenuFlyoutItem
        {
            Text = text,
            Icon = Fluent.Icon(glyph, 14, Palette.TextPrimary),
            KeyboardAcceleratorTextOverride = shortcut
        };
        item.Click += (_, _) => action();
        menu.Items.Add(item);
        return item;
    }

    private void BuildMainMenu()
    {
        _mainMenu = new MenuFlyout();
        AddMenuItem(_mainMenu, "New tab", "\uE710", NewTab, "Ctrl+T");
        AddMenuItem(_mainMenu, "New window", "\uE78B", () => App.Current.CreateWindow(inPrivate: false), "Ctrl+N");
        AddMenuItem(_mainMenu, "New InPrivate window", "\uE727", () => App.Current.CreateWindow(inPrivate: true), "Ctrl+Shift+N");
        AddMenuItem(_mainMenu, "Close window", "\uE8BB", () => Close(), "Ctrl+Shift+W");
        _mainMenu.Items.Add(new MenuFlyoutSeparator());
        AddMenuItem(_mainMenu, "History", "\uE81C", () => OpenHub(HubSection.History), "Ctrl+H");
        AddMenuItem(_mainMenu, "Downloads", "\uE896", () => OpenHub(HubSection.Downloads), "Ctrl+J");
        AddMenuItem(_mainMenu, "Bookmarks", "\uE734", () => OpenHub(HubSection.Bookmarks), "Ctrl+Shift+O");
        AddMenuItem(_mainMenu, "Extensions", "\uEA86", () => OpenHub(HubSection.Extensions));
        AddMenuItem(_mainMenu, "Import from another browser", "\uE8B5", () => OpenSettingsTab(SettingsSection.Import));
        _mainMenu.Items.Add(new MenuFlyoutSeparator());
        AddMenuItem(_mainMenu, "Find on page", "\uE721", OpenFindBar, "Ctrl+F");
        AddMenuItem(_mainMenu, "Print", "\uE749", PrintPage, "Ctrl+P");
        _zoomOutItem = AddMenuItem(_mainMenu, "Zoom out", "\uE71F", ZoomOut, "Ctrl+-");
        _zoomInItem = AddMenuItem(_mainMenu, "Zoom in", "\uE8A3", ZoomIn, "Ctrl++");
        _zoomResetItem = AddMenuItem(_mainMenu, "Reset zoom", "\uE7A7", ResetZoom, "Ctrl+0");
        _mainMenu.Items.Add(new MenuFlyoutSeparator());
        _bookmarksBarMenuItem = new ToggleMenuFlyoutItem
        {
            Text = "Show bookmarks bar",
            IsChecked = _services.Settings.Current.ShowBookmarksBar,
            Icon = Fluent.Icon("\uE8A4", 14, Palette.TextPrimary)
        };
        _bookmarksBarMenuItem.Click += async (_, _) => await ToggleBookmarksBarAsync();
        _mainMenu.Items.Add(_bookmarksBarMenuItem);
        AddMenuItem(_mainMenu, "Customize toolbar and sidebar", "\uE70F", () => _ = ShowCustomizeDialogAsync());
        AddMenuItem(_mainMenu, "Full screen", "\uE740", ToggleFullScreen, "F11");
        AddMenuItem(_mainMenu, "Developer tools", "\uE943", OpenDevTools, "F12");
        AddMenuItem(_mainMenu, "Settings", "\uE713", () => OpenSettingsTab(SettingsSection.Profiles), "Ctrl+,");
        AddMenuItem(_mainMenu, "Flags", "\uE943", () => OpenSettingsTab(SettingsSection.Flags));
        _mainMenu.Items.Add(new MenuFlyoutSeparator());
        AddMenuItem(_mainMenu, "Check for Chromium updates", "\uE895", () => _ = CheckForChromiumUpdatesManuallyAsync());
        AddMenuItem(_mainMenu, "Check for PBrowser updates", "\uE895", () => _ = CheckForAppUpdatesManuallyAsync());
        AddMenuItem(_mainMenu, "About PBrowser", "\uE946", () => OpenSettingsTab(SettingsSection.About));
        AddMenuItem(_mainMenu, "Exit", "\uE7E8", Close, "Alt+F4");
    }

    private async Task ToggleBookmarksBarAsync()
    {
        await SetBookmarksBarAsync(!_services.Settings.Current.ShowBookmarksBar);
    }

    private async Task SetBookmarksBarAsync(bool show)
    {
        try
        {
            var settings = SettingsStore.Clone(_services.Settings.Current);
            if (settings.ShowBookmarksBar == show)
            {
                RefreshBookmarksBar();
                return;
            }
            settings.ShowBookmarksBar = show;
            await _services.Settings.SaveAsync(settings);
        }
        catch (Exception ex)
        {
            ShowNotice("Could not save the setting: " + ex.Message, NoticeKind.Error);
            RefreshBookmarksBar();
            return;
        }
        // Apply here and tell the other windows about the new value.
        OnSettingsChanged();
    }

    private void ShowMainMenu()
    {
        if (_mainMenu is null)
            BuildMainMenu();
        var menu = _mainMenu;
        if (menu is null)
            return;
        if (_bookmarksBarMenuItem is not null)
            _bookmarksBarMenuItem.IsChecked = _services.Settings.Current.ShowBookmarksBar;

        var zoomTab = _activeTab;
        var isWeb = zoomTab is { Kind: BrowserTabKind.Web };
        var zoom = isWeb && zoomTab is not null ? zoomTab.ZoomFactor : 1.0;
        if (_zoomOutItem is not null)
            _zoomOutItem.IsEnabled = isWeb && zoom > MinZoom + 0.001;
        if (_zoomInItem is not null)
            _zoomInItem.IsEnabled = isWeb && zoom < MaxZoom - 0.001;
        if (_zoomResetItem is not null)
            _zoomResetItem.IsEnabled = isWeb && Math.Abs(zoom - 1.0) > 0.001;

        menu.ShowAt(_menuButton);
    }

    // ------------------------------------------------------------------
    // Notices and strip
    // ------------------------------------------------------------------

    private void ShowNotice(string message, NoticeKind kind = NoticeKind.Informational, string? title = null)
    {
        if (_noticeBar is null)
            return;

        _noticeBar.Severity = kind switch
        {
            NoticeKind.Success => InfoBarSeverity.Success,
            NoticeKind.Warning => InfoBarSeverity.Warning,
            NoticeKind.Error => InfoBarSeverity.Error,
            _ => InfoBarSeverity.Informational
        };
        _noticeBar.Title = title ?? kind switch
        {
            NoticeKind.Success => "Done",
            NoticeKind.Warning => "Warning",
            NoticeKind.Error => "Error",
            _ => "PBrowser"
        };
        _noticeBar.Message = message;
        _noticeBar.IsOpen = true;
        _noticeBar.Visibility = Visibility.Visible;

        _noticeTimer.Stop();
        _noticeTimer.Interval = TimeSpan.FromSeconds(kind is NoticeKind.Error or NoticeKind.Warning ? 9 : 5);
        _noticeTimer.Start();
        UpdateStripHost();
    }

    private void HideNotice()
    {
        _noticeTimer.Stop();
        _noticeBar.IsOpen = false;
        _noticeBar.Visibility = Visibility.Collapsed;
        UpdateStripHost();
    }

    private void UpdateStripHost()
    {
        if (_stripHost is null || _noticeBar is null)
            return;
        var anyVisible =
            _noticeBar.Visibility == Visibility.Visible ||
            _findBar.Visibility == Visibility.Visible;
        var show = _isFullScreen
            ? _findBar.Visibility == Visibility.Visible
            : anyVisible;
        var visibility = show ? Visibility.Visible : Visibility.Collapsed;
        if (_stripHost.Visibility != visibility)
            _stripHost.Visibility = visibility;
    }

    // ------------------------------------------------------------------
    // Find bar
    // ------------------------------------------------------------------

    private void OpenFindBar()
    {
        if (_openHub is not null)
        {
            ShowNotice("Find on page works on web pages. Close the current page first.", NoticeKind.Informational);
            return;
        }
        if (_activeTab is not { Kind: BrowserTabKind.Web })
        {
            ShowNotice("Open a web page to find text on it.", NoticeKind.Informational);
            return;
        }

        if (!_findInitialized)
        {
            _findInitialized = true;
            _findBox.TextChanged += (_, _) =>
            {
                if (_findBox.Text.Length == 0)
                {
                    _findStatus.Text = "";
                    return;
                }
                _ = FindInPageAsync(false);
            };
            _findBox.KeyDown += (_, e) =>
            {
                if (e.Key == VirtualKey.Enter)
                {
                    e.Handled = true;
                    var shift = false;
                    try
                    {
                        shift = Microsoft.UI.Input.InputKeyboardSource
                            .GetKeyStateForCurrentThread(VirtualKey.Shift)
                            .HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down);
                    }
                    catch { }
                    _ = FindInPageAsync(shift);
                }
                else if (e.Key == VirtualKey.Escape)
                {
                    e.Handled = true;
                    HideFindBar();
                    FocusActiveWebView();
                }
            };
        }

        HideSuggestions();
        _findBar.Visibility = Visibility.Visible;
        UpdateStripHost();
        _findBox.Focus(FocusState.Programmatic);
        _findBox.SelectAll();
        if (!string.IsNullOrEmpty(_findBox.Text))
            _ = FindInPageAsync(false);
    }

    private void HideFindBar()
    {
        if (_findBar is null || _findBar.Visibility == Visibility.Collapsed)
            return;
        _findBar.Visibility = Visibility.Collapsed;
        _findBox.Text = "";
        _findStatus.Text = "";
        UpdateStripHost();
    }

    private void FocusActiveWebView()
    {
        var tab = _activeTab;
        if (tab is { Kind: BrowserTabKind.Web } && tab.WebView is not null && _openHub is null)
        {
            try { tab.WebView.Focus(FocusState.Programmatic); } catch { }
        }
    }

    // ------------------------------------------------------------------
    // Clipboard
    // ------------------------------------------------------------------

    private static void CopyToClipboard(string text)
    {
        var package = new DataPackage();
        package.SetText(text ?? "");
        Clipboard.SetContent(package);
        try { Clipboard.Flush(); } catch { }
    }

    private void CopyToClipboardWithNotice(string text, string message = "Copied to clipboard")
    {
        try
        {
            CopyToClipboard(text);
            ShowNotice(string.IsNullOrWhiteSpace(message) ? "Copied to clipboard" : message, NoticeKind.Success);
        }
        catch (Exception ex)
        {
            ShowNotice("Could not copy to the clipboard: " + ex.Message, NoticeKind.Error);
        }
    }

    // ------------------------------------------------------------------
    // Hub wiring
    // ------------------------------------------------------------------

    private HubContext BuildHubContext()
    {
        return new HubContext
        {
            Services = _services,
            GetXamlRoot = () => _root.XamlRoot,
            Notify = (message, kind) => ShowNotice(message, kind),
            NavigateInCurrentTab = url => NavigateInActiveTab(url),
            OpenNewTab = url => OpenNewTab(url, background: false),
            CopyText = (text, message) => CopyToClipboardWithNotice(text, message),
            SettingsChanged = OnSettingsChanged,
            CustomizeChromeAsync = ShowCustomizeDialogAsync,
            ClearBrowsingDataAsync = ClearBrowsingDataAsync,
            GetBackdropStatus = () => _activeBackdrop,
            GetRuntimeVersion = GetRuntimeVersionText,
            GetChromiumUpdateSummary = GetChromiumUpdateSummary,
            CheckForChromiumUpdatesAsync = CheckForChromiumUpdatesManuallyAsync,
            GetAppUpdateSummary = GetAppUpdateSummary,
            CheckForAppUpdatesAsync = CheckForAppUpdatesManuallyAsync,
            SwitchProfileAsync = SwitchProfileAsync,
            PickProfilePictureAsync = PickProfilePictureAsync,
            GetExtensionsAsync = GetExtensionsAsync,
            PickExtensionFolderAsync = PickExtensionFolderAsync,
            InstallExtensionAsync = InstallExtensionAsync,
            SetExtensionEnabledAsync = SetExtensionEnabledAsync,
            RemoveExtensionAsync = RemoveExtensionAsync,
            InstallStoreExtensionAsync = InstallStoreExtensionAsync,
            DownloadActionAsync = DownloadActionAsync,
            RemoveDownloadAsync = RemoveDownloadAsync,
            HasActiveDownload = id => _downloadOperations.ContainsKey(id),
            DownloadsFolder = _services.EffectiveDownloadsFolder
        };
    }
}
