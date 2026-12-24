using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using PBrowser.Core.Services;
using PBrowser.Ui;
using PBrowser.Views;
using PBrowser.Views.Pages;
using HubSection = PBrowser.Views.HubSection;

namespace PBrowser;

// Settings tab, profiles, session restore, and Memory Saver.
public sealed partial class MainWindow
{
    // ------------------------------------------------------------------
    // Settings tab
    // ------------------------------------------------------------------

    private static string SettingsSectionKey(SettingsSection section) => section switch
    {
        SettingsSection.Import => "import",
        SettingsSection.Privacy => "privacy",
        SettingsSection.Performance => "performance",
        SettingsSection.Appearance => "appearance",
        SettingsSection.SearchEngines => "searchengines",
        SettingsSection.OnStartup => "onstartup",
        SettingsSection.Languages => "languages",
        SettingsSection.About => "about",
        SettingsSection.Flags => "flags",
        _ => "profiles"
    };

    private static SettingsSection SettingsSectionFromKey(string? key) => key switch
    {
        "import" => SettingsSection.Import,
        "privacy" => SettingsSection.Privacy,
        "performance" => SettingsSection.Performance,
        "appearance" => SettingsSection.Appearance,
        "searchengines" => SettingsSection.SearchEngines,
        "onstartup" => SettingsSection.OnStartup,
        "languages" => SettingsSection.Languages,
        "about" => SettingsSection.About,
        "flags" => SettingsSection.Flags,
        _ => SettingsSection.Profiles
    };

    private static string HubUrlFor(HubSection section) => section switch
    {
        HubSection.Bookmarks => UrlHelper.BookmarksUrl,
        HubSection.History => UrlHelper.HistoryUrl,
        HubSection.Downloads => UrlHelper.DownloadsUrl,
        _ => UrlHelper.ExtensionsUrl
    };

    private static HubSection? HubSectionFromKey(string? key) => key switch
    {
        "bookmarks" => HubSection.Bookmarks,
        "history" => HubSection.History,
        "downloads" => HubSection.Downloads,
        "extensions" => HubSection.Extensions,
        _ => null
    };

    private static string SettingsTabTitle(SettingsSection section) =>
        section == SettingsSection.Flags ? "Flags" : "Settings";

    /// <summary>Opens a built-in PBrowser address such as pbrowser://flags or ://history.</summary>
    private void OpenInternalPage(InternalPage page)
    {
        if (_isClosing)
            return;
        switch (page.Kind)
        {
            case InternalPageKind.NewTab:
                GoHome();
                break;
            case InternalPageKind.Settings:
                OpenSettingsTab(SettingsSectionFromKey(page.Section));
                break;
            case InternalPageKind.Flags:
                OpenSettingsTab(SettingsSection.Flags);
                break;
            case InternalPageKind.Hub:
                if (HubSectionFromKey(page.Section) is HubSection hub)
                    OpenHub(hub);
                break;
        }
    }

    private SettingsPage EnsureSettingsView()
    {
        if (_settingsView is not null)
            return _settingsView;
        var view = new SettingsPage(_hubContext) { Visibility = Visibility.Collapsed };
        view.SectionChanged += section =>
        {
            if (_activeTab is { Kind: BrowserTabKind.Settings } settingsTab)
            {
                settingsTab.SettingsSection = section;
                settingsTab.Title = SettingsTabTitle(section);
                UpdateTabVisual(settingsTab);
                UpdateAddressBarFromTab(force: true);
                UpdateWindowTitle();
            }
        };
        _contentHost.Children.Add(view);
        _settingsView = view;
        return view;
    }

    private void HideSettingsView()
    {
        if (_settingsView is not null && _settingsView.Visibility != Visibility.Collapsed)
            _settingsView.Visibility = Visibility.Collapsed;
    }

    private void OpenSettingsTab(SettingsSection section = SettingsSection.Profiles, bool showAddProfile = false)
    {
        if (_isClosing)
            return;

        CloseHub();
        var tab = _tabs.FirstOrDefault(t => t.Kind == BrowserTabKind.Settings);
        if (tab is null)
        {
            tab = CreateTabInternal(_isPrivateWindow);
            tab.Kind = BrowserTabKind.Settings;
            tab.Title = SettingsTabTitle(section);
            tab.Url = "";
            tab.IsLoading = false;
            ClearFavicon(tab);
            UpdateTabVisual(tab);
            UpdateTabStripAppearance();
        }
        else
        {
            tab.Title = SettingsTabTitle(section);
            UpdateTabVisual(tab);
        }

        tab.SettingsSection = section;
        var settingsView = EnsureSettingsView();
        if (!ReferenceEquals(_activeTab, tab))
        {
            ActivateTab(tab, focusAddress: false);
        }
        else
        {
            ShowActiveTabSurface();
            UpdateAddressBarFromTab(force: true);
            UpdateNavigationButtons();
            UpdateStatusBar();
            UpdateWindowTitle();
            UpdateRailState();
            HideFindBar();
            HideSuggestions();
        }

        if (showAddProfile)
            _ = settingsView.AddProfileAsync();
    }

    // ------------------------------------------------------------------
    // Profiles
    // ------------------------------------------------------------------

    private void UpdateProfileButton()
    {
        if (_profileButton is null || _profileAvatarHost is null)
            return;

        var profile = _services.Settings.Current.ActiveProfile;
        var signature = profile.Id + "|" + profile.Name + "|" + profile.ColorIndex + "|" + profile.PicturePath;
        if (!string.Equals(signature, _profileButtonSignature, StringComparison.Ordinal))
        {
            _profileButtonSignature = signature;
            _profileAvatarHost.Children.Clear();
            _profileAvatarHost.Children.Add(Fluent.Avatar(profile.Name, profile.ColorIndex, 26, profile.PicturePath));
        }
        ToolTipService.SetToolTip(_profileButton, _isPrivateWindow
            ? $"Profile: {profile.Name} (InPrivate windows use a private session)"
            : $"Profile: {profile.Name}");
    }

    private void ShowProfileMenu()
    {
        if (_profileButton is null)
            return;

        UpdateProfileButton();
        var settings = _services.Settings.Current;
        var flyout = new MenuFlyout();

        if (_isPrivateWindow)
        {
            flyout.Items.Add(new MenuFlyoutItem
            {
                Text = "InPrivate windows use a private session",
                IsEnabled = false,
                Icon = Fluent.Icon("\uE727", 14, Palette.TextSecondary)
            });
        }
        else
        {
            flyout.Items.Add(new MenuFlyoutItem
            {
                Text = "Profiles",
                IsEnabled = false,
                Icon = Fluent.Icon("\uE77B", 14, Palette.TextSecondary)
            });
            foreach (var profile in settings.Profiles)
            {
                var active = profile.Id.Equals(settings.ActiveProfileId, StringComparison.OrdinalIgnoreCase);
                var item = new MenuFlyoutItem
                {
                    Text = active ? profile.Name + " (active)" : profile.Name,
                    Icon = active
                        ? Fluent.Icon("\uE73E", 14, Palette.AccentText)
                        : Fluent.Icon("\uE77B", 14, Palette.TextSecondary)
                };
                var id = profile.Id;
                if (active)
                    item.Click += (_, _) => OpenSettingsTab(SettingsSection.Profiles);
                else
                    item.Click += (_, _) => _ = SwitchProfileAsync(id);
                flyout.Items.Add(item);
            }
            flyout.Items.Add(new MenuFlyoutSeparator());
            AddFlyoutItem(flyout, "Add profile", "\uE710", () => OpenSettingsTab(SettingsSection.Profiles, showAddProfile: true));
        }

        AddFlyoutItem(flyout, "Manage profiles", "\uE713", () => OpenSettingsTab(SettingsSection.Profiles));
        flyout.ShowAt(_profileButton);
    }

    private async Task SwitchProfileAsync(string profileId)
    {
        var settings = _services.Settings.Current;
        var target = settings.Profiles.FirstOrDefault(p => p.Id.Equals(profileId, StringComparison.OrdinalIgnoreCase));
        if (target is null)
            return;

        if (_isPrivateWindow || target.Id.Equals(settings.ActiveProfileId, StringComparison.OrdinalIgnoreCase))
        {
            OpenSettingsTab(SettingsSection.Profiles);
            return;
        }

        try
        {
            var updated = SettingsStore.Clone(settings);
            updated.ActiveProfileId = target.Id;
            await _services.Settings.SaveAsync(updated);
        }
        catch (Exception ex)
        {
            ShowNotice("Could not switch the profile: " + ex.Message, NoticeKind.Error);
            return;
        }

        // OnSettingsChanged sees the new active profile, reloads the web tabs
        // in this window, and tells the other windows to do the same.
        OnSettingsChanged();
        ShowNotice($"Switched to {target.Name}", NoticeKind.Success);
    }

    /// <summary>Called by App for every other window after the active profile changes.</summary>
    internal void OnProfileChangedExternally()
    {
        var activeProfileId = _services.Settings.Current.ActiveProfileId;
        if (string.Equals(activeProfileId, _appliedProfileId, StringComparison.OrdinalIgnoreCase))
            return;

        _appliedProfileId = activeProfileId;
        UpdateProfileButton();
        RefreshBookmarksBar();
        if (_openHub is not null)
            _hubView.RefreshCurrent();
        RefreshNewTabIfVisible();
        _settingsView?.Refresh();
        _ = ReloadTabsForProfileChangeAsync();
    }

    private async Task ReloadTabsForProfileChangeAsync()
    {
        // Pending title updates belong to the previous profile's history.
        _pendingHistoryTitles.Clear();
        _historyTitleTimer?.Stop();
        // Extensions belong to a WebView2 profile, so the extension host must
        // connect again with the new active profile.
        ResetExtensionHost();
        if (_isPrivateWindow)
            return;

        try
        {
            foreach (var tab in _tabs.ToList())
            {
                if (tab.Kind != BrowserTabKind.Web || !UrlHelper.IsHttpUrl(tab.Url) || !_tabs.Contains(tab))
                    continue;
                var url = tab.Url;
                DetachWebView(tab);
                await NavigateInTabAsync(tab, url);
            }
            ShowActiveTabSurface();
            UpdateNavigationButtons();
            UpdateAddressBarFromTab(force: true);
        }
        catch (Exception ex)
        {
            CrashReporter.Report("Reload tabs for profile change", ex);
        }
    }

    // ------------------------------------------------------------------
    // On startup: session store
    // ------------------------------------------------------------------

    /// <summary>
    /// Adds this window's web pages to a session snapshot. App.SaveSessionNow
    /// collects the pages of every normal window.
    /// </summary>
    internal void AppendSessionUrls(List<string> urls)
    {
        if (_isPrivateWindow)
            return;
        foreach (var tab in _tabs)
        {
            if (urls.Count >= SessionStore.MaxUrls)
                break;
            if (tab.Kind == BrowserTabKind.Web && UrlHelper.IsHttpUrl(tab.Url) &&
                !urls.Contains(tab.Url, StringComparer.OrdinalIgnoreCase))
            {
                urls.Add(tab.Url);
            }
        }
    }

    /// <summary>Asks for a session save shortly after tabs or addresses change.</summary>
    internal void ScheduleSessionSave()
    {
        if (_isPrivateWindow || _isClosing || _sessionTimer is null)
            return;
        _sessionTimer.Stop();
        _sessionTimer.Start();
    }

    // ------------------------------------------------------------------
    // Per-site zoom
    // ------------------------------------------------------------------

    private double GetSiteZoom(string? url)
    {
        var key = UrlHelper.GetSiteKey(url);
        if (key.Length == 0)
            return 1.0;
        return _services.Settings.Current.SiteZoomLevels.TryGetValue(key, out var factor) && factor > 0
            ? Math.Clamp(factor, MinZoom, MaxZoom)
            : 1.0;
    }

    private async Task SaveSiteZoomAsync(string? url, double factor)
    {
        var key = UrlHelper.GetSiteKey(url);
        if (key.Length == 0)
            return;
        factor = Math.Clamp(Math.Round(factor, 2), MinZoom, MaxZoom);
        var levels = _services.Settings.Current.SiteZoomLevels;
        var has = levels.TryGetValue(key, out var existing);
        if (Math.Abs(factor - 1.0) < 0.001)
        {
            if (!has)
                return;
        }
        else if (has && Math.Abs(existing - factor) < 0.001)
        {
            return;
        }

        try
        {
            var updated = SettingsStore.Clone(_services.Settings.Current);
            if (Math.Abs(factor - 1.0) < 0.001)
                updated.SiteZoomLevels.Remove(key);
            else
                updated.SiteZoomLevels[key] = factor;
            await _services.Settings.SaveAsync(updated);
            OnSettingsChanged();
        }
        catch
        {
            // The zoom still applies to the open tab when the setting cannot be saved.
        }
    }

    // ------------------------------------------------------------------
    // Memory Saver
    // ------------------------------------------------------------------

    /// <summary>Suspends inactive background WebViews when Memory Saver is on.</summary>
    private void ApplyMemorySaver()
    {
        _memorySaverTimer ??= CreateMemorySaverTimer();
        _memorySaverTimer.Stop();
        if (!_services.Settings.Current.MemorySaver)
            return;
        foreach (var tab in _tabs)
        {
            if (tab.Kind != BrowserTabKind.Web || ReferenceEquals(tab, _activeTab) || tab.IsSuspended)
                continue;
            var webView = tab.WebView;
            if (webView?.CoreWebView2 is null || webView.Visibility == Visibility.Visible)
                continue;
            if (IsTabPlayingMedia(tab, webView))
                continue;
            _memorySaverTimer.Start();
            return;
        }
    }

    /// <summary>
    /// Returns true when a tab is playing audio or video. Memory Saver keeps
    /// these tabs awake so media does not pause in the background, like in
    /// other browsers.
    /// </summary>
    private static bool IsTabPlayingMedia(BrowserTab tab, WebView2 webView)
    {
        if (tab.Media?.IsPlaying == true)
            return true;
        try
        {
            return webView.CoreWebView2?.IsDocumentPlayingAudio == true;
        }
        catch
        {
            return false;
        }
    }

    private DispatcherTimer CreateMemorySaverTimer()
    {
        // Wait a while before sleeping a background tab. Suspending right after
        // a switch makes the next switch back slower.
        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(20) };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            if (!_services.Settings.Current.MemorySaver || _isClosing)
                return;
            foreach (var tab in _tabs.ToList())
            {
                if (tab.Kind != BrowserTabKind.Web || ReferenceEquals(tab, _activeTab) || tab.IsSuspended)
                    continue;
                var webView = tab.WebView;
                if (webView?.CoreWebView2 is null || webView.Visibility == Visibility.Visible)
                    continue;
                if (IsTabPlayingMedia(tab, webView))
                    continue;
                _ = SuspendWebViewAsync(tab, webView);
            }
        };
        return timer;
    }

    private async Task SuspendWebViewAsync(BrowserTab tab, WebView2 webView)
    {
        try
        {
            if (_isClosing || !_tabs.Contains(tab) || ReferenceEquals(tab, _activeTab))
                return;
            if (!_services.Settings.Current.MemorySaver || webView.Visibility == Visibility.Visible)
                return;
            if (IsTabPlayingMedia(tab, webView))
                return;
            var core = webView.CoreWebView2;
            if (core is null)
                return;
            if (await core.TrySuspendAsync()
                && !ReferenceEquals(tab, _activeTab)
                && _tabs.Contains(tab)
                && webView.Visibility != Visibility.Visible)
                tab.IsSuspended = true;
        }
        catch
        {
            // Suspending is best-effort. The tab keeps running when the engine refuses.
        }
    }
}
