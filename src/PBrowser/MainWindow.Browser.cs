using System.Text.Json;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Imaging;
using Microsoft.Web.WebView2.Core;
using PBrowser.Controls;
using PBrowser.Core.Models;
using PBrowser.Core.Services;
using PBrowser.Dialogs;
using PBrowser.Ui;
using PBrowser.Views;
using Windows.Storage.Pickers;
using Windows.System;
using HubSection = PBrowser.Views.HubSection;

namespace PBrowser;

public sealed partial class MainWindow
{
    private sealed class ActiveDownload
    {
        public required DownloadRecord Record { get; init; }
        public required CoreWebView2DownloadOperation Operation { get; init; }
        public Guid TabId { get; init; }
        public DateTimeOffset LastPersisted { get; set; }
        public DateTimeOffset LastUiUpdate { get; set; }
    }

    // WebViews kept alive while a download from a closed tab is still running.
    private readonly Dictionary<Guid, WebView2> _detachedDownloadHosts = new();
    // Store extensions with an install running from a store page button.
    private readonly HashSet<string> _storePageInstalls = new(StringComparer.OrdinalIgnoreCase);

    // ------------------------------------------------------------------
    // WebView2 runtime and environment
    // ------------------------------------------------------------------

    // Every window shares the environment that AppServices creates.
    private Task<CoreWebView2Environment> GetEnvironmentAsync() => _services.GetEnvironmentAsync();

    private async Task<CoreWebView2> EnsureWebViewAsync(BrowserTab tab)
    {
        if (tab.WebView?.CoreWebView2 is { } ready)
            return ready;

        if (_webViewInitTasks.TryGetValue(tab.Id, out var inFlight))
            return await inFlight;

        var task = InitializeWebViewAsync(tab);
        _webViewInitTasks[tab.Id] = task;
        try
        {
            return await task;
        }
        finally
        {
            _webViewInitTasks.Remove(tab.Id);
        }
    }

    /// <summary>
    /// Connects a WebView to the right WebView2 profile: the private profile for
    /// InPrivate tabs, the unnamed profile for the default "Personal" profile, and
    /// a "pb-" profile for every other local profile.
    /// </summary>
    private async Task EnsureWebViewProfileAsync(WebView2 webView, CoreWebView2Environment environment, bool isPrivate)
    {
        if (isPrivate)
        {
            var options = environment.CreateCoreWebView2ControllerOptions();
            options.ProfileName = "PBrowserInPrivate";
            options.IsInPrivateModeEnabled = true;
            await webView.EnsureCoreWebView2Async(environment, options);
            return;
        }

        // The default profile keeps the unnamed WebView2 profile so existing
        // cookies and site data stay available. Other profiles use their own.
        var profile = _services.Settings.Current.ActiveProfile;
        if (profile.Id.Equals(BrowserSettings.DefaultProfileId, StringComparison.OrdinalIgnoreCase))
        {
            await webView.EnsureCoreWebView2Async(environment);
            return;
        }

        var profileOptions = environment.CreateCoreWebView2ControllerOptions();
        profileOptions.ProfileName = "pb-" + profile.Id;
        await webView.EnsureCoreWebView2Async(environment, profileOptions);
    }

    private async Task<CoreWebView2> InitializeWebViewAsync(BrowserTab tab)
    {
        var environment = await GetEnvironmentAsync();
        if (_isClosing || !_tabs.Contains(tab))
            throw new OperationCanceledException();

        var webView = new PBrowserWebView
        {
            Visibility = Visibility.Collapsed,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch
        };

        try
        {
            await EnsureWebViewProfileAsync(webView, environment, tab.IsPrivate);
        }
        catch
        {
            try { webView.Close(); } catch { }
            throw;
        }

        if (_isClosing || !_tabs.Contains(tab))
        {
            try { webView.Close(); } catch { }
            throw new OperationCanceledException();
        }

        tab.WebView = webView;
        _webViewHost.Children.Add(webView);

        var core = webView.CoreWebView2;
        try
        {
            await ConfigureCoreAsync(tab, webView, core);
        }
        catch (Exception ex)
        {
            ShowNotice("The browser engine could not be fully configured: " + ex.Message, NoticeKind.Warning);
        }

        return core;
    }

    private async Task ConfigureCoreAsync(BrowserTab tab, WebView2 webView, CoreWebView2 core)
    {
        ApplyWebViewFlags(core, _services.Settings.Current);

        core.NavigationStarting += (_, args) => OnNavigationStarting(tab, args);
        core.NavigationCompleted += (_, args) => OnNavigationCompleted(tab, core, args);
        core.SourceChanged += (_, _) => OnSourceChanged(tab, core);
        core.DocumentTitleChanged += (_, _) => OnDocumentTitleChanged(tab, core);
        core.FaviconChanged += (_, _) => OnFaviconChanged(tab, core);
        core.HistoryChanged += (_, _) =>
        {
            if (ReferenceEquals(tab, _activeTab) && _openHub is null)
                UpdateNavigationButtons();
        };
        core.NewWindowRequested += (_, args) => OnNewWindowRequested(tab, args);
        core.ContainsFullScreenElementChanged += (_, _) => OnContainsFullScreenElementChanged(tab, core);
        core.WebMessageReceived += (_, args) => OnWebMessageReceived(tab, args);
        core.DownloadStarting += (_, args) => OnDownloadStarting(tab, args);
        core.PermissionRequested += (_, args) => OnPermissionRequested(core, args);

        await core.AddScriptToExecuteOnDocumentCreatedAsync(BrowserScripts.ShortcutScript);
        await core.AddScriptToExecuteOnDocumentCreatedAsync(BrowserScripts.StoreInstallScript);
        await core.AddScriptToExecuteOnDocumentCreatedAsync(BrowserScripts.MediaSessionScript);
        await core.AddScriptToExecuteOnDocumentCreatedAsync(BrowserScripts.VideoHoverScript);
    }

    /// <summary>Calls one WebView2 flag setter without breaking the other flags on older runtimes.</summary>
    private static void TryApplyWebViewFlag(Action apply)
    {
        try { apply(); } catch { }
    }

    private static CoreWebView2TrackingPreventionLevel ParseTrackingPreventionLevel(string? level) => level switch
    {
        "None" => CoreWebView2TrackingPreventionLevel.None,
        "Basic" => CoreWebView2TrackingPreventionLevel.Basic,
        "Strict" => CoreWebView2TrackingPreventionLevel.Strict,
        _ => CoreWebView2TrackingPreventionLevel.Balanced
    };

    /// <summary>
    /// Applies the Flags settings to a WebView2. Page settings change at once;
    /// the environment flags in AppServices apply after PBrowser restarts.
    /// </summary>
    private static void ApplyWebViewFlags(CoreWebView2 core, BrowserSettings flags)
    {
        var settings = core.Settings;
        TryApplyWebViewFlag(() => settings.AreBrowserAcceleratorKeysEnabled = flags.BrowserAcceleratorKeysEnabled);
        TryApplyWebViewFlag(() => settings.AreDefaultContextMenusEnabled = flags.DefaultContextMenusEnabled);
        TryApplyWebViewFlag(() => settings.AreDefaultScriptDialogsEnabled = flags.ScriptDialogsEnabled);
        TryApplyWebViewFlag(() => settings.AreDevToolsEnabled = flags.DevToolsEnabled);
        TryApplyWebViewFlag(() => settings.AreHostObjectsAllowed = flags.HostObjectsAllowed);
        TryApplyWebViewFlag(() => settings.IsBuiltInErrorPageEnabled = flags.BuiltInErrorPageEnabled);
        TryApplyWebViewFlag(() => settings.IsGeneralAutofillEnabled = flags.GeneralAutofillEnabled);
        TryApplyWebViewFlag(() => settings.IsPasswordAutosaveEnabled = flags.PasswordAutosaveEnabled);
        TryApplyWebViewFlag(() => settings.IsPinchZoomEnabled = flags.PinchZoomEnabled);
        TryApplyWebViewFlag(() => settings.IsReputationCheckingRequired = flags.ReputationCheckingRequired);
        TryApplyWebViewFlag(() => settings.IsScriptEnabled = flags.ScriptEnabled);
        TryApplyWebViewFlag(() => settings.IsStatusBarEnabled = flags.StatusBarEnabled);
        TryApplyWebViewFlag(() => settings.IsSwipeNavigationEnabled = flags.SwipeNavigationEnabled);
        TryApplyWebViewFlag(() => settings.IsWebMessageEnabled = flags.WebMessageEnabled);
        TryApplyWebViewFlag(() => settings.IsZoomControlEnabled = flags.ZoomControlEnabled);
        TryApplyWebViewFlag(() => settings.IsNonClientRegionSupportEnabled = flags.NonClientRegionSupportEnabled);

        TryApplyWebViewFlag(() =>
        {
            var profile = core.Profile;
            profile.PreferredColorScheme = flags.ForceDarkMode
                ? CoreWebView2PreferredColorScheme.Dark
                : CoreWebView2PreferredColorScheme.Auto;
            profile.PreferredTrackingPreventionLevel = ParseTrackingPreventionLevel(flags.TrackingPreventionLevel);
            profile.AreWebViewScriptApisEnabledForServiceWorkers = flags.ServiceWorkerWebViewApisEnabled;
            profile.IsGeneralAutofillEnabled = flags.GeneralAutofillEnabled;
            profile.IsPasswordAutosaveEnabled = flags.PasswordAutosaveEnabled;
        });
    }

    /// <summary>
    /// Applies the allow or block choice from the site information panel to a
    /// permission request. Sites without a saved choice keep the engine default.
    /// </summary>
    private void OnPermissionRequested(CoreWebView2 core, CoreWebView2PermissionRequestedEventArgs args)
    {
        try
        {
            var origin = UrlHelper.GetOrigin(core.Source);
            if (string.IsNullOrEmpty(origin))
                return;
            var decision = _services.SitePermissions.Get(origin, args.PermissionKind.ToString());
            if (decision is bool allow)
            {
                args.State = allow ? CoreWebView2PermissionState.Allow : CoreWebView2PermissionState.Deny;
                args.Handled = true;
            }
        }
        catch
        {
            // Keep the engine default when the decision cannot be applied.
        }
    }

    // ------------------------------------------------------------------
    // Navigation
    // ------------------------------------------------------------------

    private async Task NavigateInTabAsync(BrowserTab tab, string url)
    {
        tab.Kind = BrowserTabKind.Web;
        tab.Url = url;
        tab.IsDeferredLoad = false;
        tab.IsLoading = true;
        var host = UrlHelper.GetDisplayHost(url);
        tab.Title = host.Length > 0 ? host : url.StartsWith("file:", StringComparison.OrdinalIgnoreCase) ? "Local file" : "Loading…";
        UpdateTabVisual(tab);
        UpdateTabStripAppearance();
        ScheduleSessionSave();

        if (ReferenceEquals(tab, _activeTab))
        {
            UpdateAddressBarFromTab(force: true);
            UpdateNavigationButtons();
            UpdateStatusBar();
            UpdateWindowTitle();
        }

        try
        {
            var core = await EnsureWebViewAsync(tab);
            if (!_tabs.Contains(tab) || tab.Kind != BrowserTabKind.Web || _isClosing)
                return;

            if (ReferenceEquals(tab, _activeTab) && _openHub is null)
            {
                foreach (var other in _tabs)
                {
                    if (other.WebView is not null)
                        other.WebView.Visibility = ReferenceEquals(other, tab) ? Visibility.Visible : Visibility.Collapsed;
                }
                _newTabView.Visibility = Visibility.Collapsed;
                _hubView.Visibility = Visibility.Collapsed;
                HideSettingsView();
            }

            tab.ZoomFactor = GetSiteZoom(url);
            _ = ApplyZoomAsync(tab, core);
            core.Navigate(url);
            if (ReferenceEquals(tab, _activeTab) && _openHub is null && tab.WebView is not null)
                tab.WebView.Focus(FocusState.Programmatic);
        }
        catch (OperationCanceledException)
        {
            // The tab or window was closed while the engine started.
        }
        catch (Exception ex)
        {
            RevertFailedTab(tab);
            if (!_runtimeAvailable)
            {
                ShowNotice(
                    "The Microsoft Edge WebView2 Runtime is not installed. Install it from https://aka.ms/webview2, then try again.",
                    NoticeKind.Error,
                    "WebView2 Runtime required");
            }
            else
            {
                ShowNotice("Could not open the page: " + ex.Message, NoticeKind.Error);
            }
        }
    }

    private void RevertFailedTab(BrowserTab tab)
    {
        tab.Kind = BrowserTabKind.NewTab;
        tab.Url = "";
        tab.Title = "New tab";
        tab.IsLoading = false;
        UpdateTabVisual(tab);
        UpdateTabStripAppearance();

        if (ReferenceEquals(tab, _activeTab))
        {
            ShowActiveTabSurface();
            UpdateAddressBarFromTab(force: true);
            UpdateNavigationButtons();
            UpdateStatusBar();
            UpdateWindowTitle();
        }
    }

    private void OnNavigationStarting(BrowserTab tab, CoreWebView2NavigationStartingEventArgs args)
    {
        if (tab.Kind != BrowserTabKind.Web)
            return;

        tab.IsLoading = true;
        tab.Media = null;
        UpdateMediaUi();
        ClearFavicon(tab);
        if (!string.IsNullOrWhiteSpace(args.Uri) &&
            (UrlHelper.IsHttpUrl(args.Uri) || args.Uri.StartsWith("file:", StringComparison.OrdinalIgnoreCase)))
        {
            tab.Url = args.Uri;
        }

        if (tab.Title is "New tab" or "Loading…")
        {
            var host = UrlHelper.GetDisplayHost(tab.Url);
            if (host.Length > 0)
                tab.Title = host;
        }

        UpdateTabVisual(tab);
        UpdateTabStripAppearance();
        HideSuggestions();

        if (ReferenceEquals(tab, _activeTab))
        {
            ClearVideoHover();
            UpdateAddressBarFromTab();
            UpdateNavigationButtons();
            UpdateStatusBar();
        }
    }

    private void OnSourceChanged(BrowserTab tab, CoreWebView2 core)
    {
        if (tab.Kind != BrowserTabKind.Web)
            return;

        var source = core.Source;
        if (!string.IsNullOrWhiteSpace(source) && source != "about:blank" &&
            (UrlHelper.IsHttpUrl(source) || source.StartsWith("file:", StringComparison.OrdinalIgnoreCase)))
        {
            tab.Url = source;
        }

        if (ReferenceEquals(tab, _activeTab))
        {
            UpdateAddressBarFromTab();
            UpdateNavigationButtons();
            UpdateStatusBar();
        }
    }

    private void OnDocumentTitleChanged(BrowserTab tab, CoreWebView2 core)
    {
        if (tab.Kind != BrowserTabKind.Web)
            return;

        var title = core.DocumentTitle;
        if (string.IsNullOrWhiteSpace(title))
            return;

        tab.Title = title.Trim();
        UpdateTabVisual(tab);

        if (ReferenceEquals(tab, _activeTab))
            UpdateWindowTitle();

        if (!tab.IsPrivate && _services.Settings.Current.SaveHistory && UrlHelper.IsHttpUrl(tab.Url))
            _ = UpdateHistoryTitleAsync(tab.Url, tab.Title);
    }

    private void OnNavigationCompleted(BrowserTab tab, CoreWebView2 core, CoreWebView2NavigationCompletedEventArgs args)
    {
        tab.IsLoading = false;

        if (tab.Kind == BrowserTabKind.Web && args.IsSuccess)
        {
            var current = core.Source;
            if (!string.IsNullOrWhiteSpace(current) && current != "about:blank" &&
                (UrlHelper.IsHttpUrl(current) || current.StartsWith("file:", StringComparison.OrdinalIgnoreCase)))
            {
                tab.Url = current;
            }

            var title = core.DocumentTitle;
            if (!string.IsNullOrWhiteSpace(title))
                tab.Title = title.Trim();
            else
            {
                var host = UrlHelper.GetDisplayHost(tab.Url);
                if (host.Length > 0)
                    tab.Title = host;
            }

            if (!tab.IsPrivate && _services.Settings.Current.SaveHistory && UrlHelper.IsHttpUrl(tab.Url))
                _ = AddHistoryAsync(tab.Url, tab.Title);

            // Each site keeps its own zoom level, like other browsers.
            tab.ZoomFactor = GetSiteZoom(tab.Url);
            _ = ApplyZoomAsync(tab, core);
            EnsureBestFaviconResolution(tab, core);
            ScheduleSessionSave();
        }
        else if (tab.Kind == BrowserTabKind.Web)
        {
            var host = UrlHelper.GetDisplayHost(tab.Url);
            if (!string.IsNullOrWhiteSpace(host) && tab.Title is "New tab" or "Loading…")
                tab.Title = host;
        }

        UpdateTabVisual(tab);
        UpdateTabStripAppearance();

        if (ReferenceEquals(tab, _activeTab))
        {
            UpdateAddressBarFromTab();
            UpdateNavigationButtons();
            UpdateStatusBar();
            UpdateWindowTitle();
            if (_openHub is null && tab.WebView is not null && tab.Kind == BrowserTabKind.Web)
            {
                foreach (var other in _tabs)
                {
                    if (other.WebView is not null)
                        other.WebView.Visibility = ReferenceEquals(other, tab) ? Visibility.Visible : Visibility.Collapsed;
                }
                tab.WebView.Visibility = Visibility.Visible;
            }
        }
    }

    private async Task AddHistoryAsync(string url, string title)
    {
        try
        {
            await _services.History.AddVisitAsync(url, title);
            RefreshNewTabIfVisible();
        }
        catch { }
    }

    // Title changes on dynamic pages can fire many times per second. Coalesce
    // them into one history save after the title stops changing.
    private readonly Dictionary<string, (string Url, string Title)> _pendingHistoryTitles = new();
    private DispatcherTimer? _historyTitleTimer;

    private Task UpdateHistoryTitleAsync(string url, string title)
    {
        if (string.IsNullOrWhiteSpace(title) || !UrlHelper.IsHttpUrl(url))
            return Task.CompletedTask;
        _pendingHistoryTitles[UrlHelper.NormalizeForCompare(url)] = (url, title.Trim());
        if (_historyTitleTimer is null)
        {
            _historyTitleTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(700) };
            _historyTitleTimer.Tick += async (_, _) => await FlushHistoryTitlesAsync();
        }
        _historyTitleTimer.Stop();
        _historyTitleTimer.Start();
        return Task.CompletedTask;
    }

    private async Task FlushHistoryTitlesAsync()
    {
        _historyTitleTimer?.Stop();
        if (_pendingHistoryTitles.Count == 0)
            return;
        var pending = _pendingHistoryTitles.Values.ToList();
        _pendingHistoryTitles.Clear();
        try
        {
            var changed = false;
            foreach (var (url, title) in pending)
                changed |= await _services.History.UpdateTitleAsync(url, title);
            if (changed)
                RefreshNewTabIfVisible();
        }
        catch { }
    }

    private void OnFaviconChanged(BrowserTab tab, CoreWebView2 core)
    {
        if (tab.Kind != BrowserTabKind.Web || !_tabs.Contains(tab) || _isClosing)
            return;

        var uri = core.FaviconUri;
        if (string.IsNullOrEmpty(uri))
            return;
        if (string.Equals(tab.FaviconUri, uri, StringComparison.Ordinal) && tab.FaviconImage?.Source is not null)
            return;

        tab.FaviconUri = uri;
        var version = ++tab.FaviconVersion;
        _ = LoadFaviconAsync(tab, core, uri, version);
    }

    private void EnsureBestFaviconResolution(BrowserTab tab, CoreWebView2 core)
    {
        if (tab.Kind != BrowserTabKind.Web || !_tabs.Contains(tab) || _isClosing || tab.FaviconResolutionStarted)
            return;
        var pageUrl = UrlHelper.IsHttpUrl(tab.Url) ? tab.Url : core.Source;
        if (!UrlHelper.IsHttpUrl(pageUrl))
            return;
        tab.FaviconResolutionStarted = true;
        _ = ResolveBestFaviconAsync(tab, core, pageUrl);
    }

    private async Task ResolveBestFaviconAsync(BrowserTab tab, CoreWebView2 core, string pageUrl)
    {
        try
        {
            var siteKey = FaviconStore.GetSiteKey(pageUrl);
            if (siteKey is null)
                return;
            if (!string.Equals(CurrentSiteKey(tab, core), siteKey, StringComparison.OrdinalIgnoreCase))
                return;
            string? raw = null;
            try { raw = await core.ExecuteScriptAsync(BrowserScripts.FaviconCandidatesScript); } catch { }
            if (!string.Equals(CurrentSiteKey(tab, core), siteKey, StringComparison.OrdinalIgnoreCase))
                return;
            var candidates = ParseFaviconCandidates(raw);
            var bestPath = await _services.Favicons.FetchBestIconAsync(pageUrl, candidates);
            if (bestPath is null || _isClosing || !_tabs.Contains(tab) || tab.Kind != BrowserTabKind.Web)
                return;
            if (!string.Equals(FaviconStore.GetSiteKey(tab.Url), siteKey, StringComparison.OrdinalIgnoreCase))
                return;
            ApplyTabFavicon(tab, bestPath);
        }
        catch
        {
            // Keep whatever favicon the tab already shows.
        }
    }

    private static string? CurrentSiteKey(BrowserTab tab, CoreWebView2 core) =>
        FaviconStore.GetSiteKey(core.Source) ?? FaviconStore.GetSiteKey(tab.Url);

    private static List<string> ParseFaviconCandidates(string? raw)
    {
        var result = new List<string>();
        if (string.IsNullOrWhiteSpace(raw))
            return result;
        try
        {
            using var document = JsonDocument.Parse(raw);
            if (document.RootElement.ValueKind != JsonValueKind.Array)
                return result;
            foreach (var item in document.RootElement.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.String)
                    continue;
                var url = item.GetString();
                if (!string.IsNullOrWhiteSpace(url))
                    result.Add(url);
            }
        }
        catch { }
        return result;
    }

    private async Task LoadFaviconAsync(BrowserTab tab, CoreWebView2 core, string uri, int version)
    {
        try
        {
            var stream = await core.GetFaviconAsync(CoreWebView2FaviconImageFormat.Png);
            if (stream is null || _isClosing || !_tabs.Contains(tab) || tab.FaviconImage is null)
                return;
            if (tab.FaviconVersion != version || !string.Equals(tab.FaviconUri, uri, StringComparison.Ordinal))
                return;

            // Keep a copy of the page's own icon for bookmarks, the new tab page,
            // and address suggestions. The store keeps the best quality icon.
            stream.Seek(0);
            byte[]? iconBytes = null;
            try
            {
                var size = stream.Size;
                if (size > 0 && size <= FaviconStore.MaxBytes)
                {
                    using var reader = new Windows.Storage.Streams.DataReader(stream.GetInputStreamAt(0));
                    await reader.LoadAsync((uint)size);
                    iconBytes = new byte[(int)size];
                    reader.ReadBytes(iconBytes);
                }
            }
            catch
            {
                iconBytes = null;
            }

            var siteUrl = UrlHelper.IsHttpUrl(core.Source) ? core.Source : tab.Url;
            string? savedPath = null;
            if (iconBytes is not null)
            {
                try
                {
                    savedPath = await Task.Run(() => _services.Favicons.SaveIcon(siteUrl, iconBytes));
                }
                catch { }
            }

            if (_isClosing || !_tabs.Contains(tab) || tab.FaviconImage is null ||
                tab.FaviconVersion != version || !string.Equals(tab.FaviconUri, uri, StringComparison.Ordinal))
                return;

            // Show the best cached icon so tabs match the bookmark bar quality.
            var bestPath = savedPath ?? _services.Favicons.FindCachedFile(siteUrl);
            if (bestPath is not null)
            {
                ApplyTabFavicon(tab, bestPath);
            }
            else
            {
                stream.Seek(0);
                var bitmap = new BitmapImage();
                await bitmap.SetSourceAsync(stream);
                if (_isClosing || !_tabs.Contains(tab) || tab.FaviconImage is null ||
                    tab.FaviconVersion != version || !string.Equals(tab.FaviconUri, uri, StringComparison.Ordinal))
                    return;
                tab.FaviconImage.Source = bitmap;
                UpdateTabVisual(tab);
            }

            EnsureBestFaviconResolution(tab, core);
        }
        catch
        {
            // Keep the default tab glyph when a favicon cannot be loaded or decoded.
        }
    }

    private void ApplyTabFavicon(BrowserTab tab, string path)
    {
        if (tab.FaviconImage is null)
            return;
        try
        {
            var bitmap = new BitmapImage
            {
                DecodePixelWidth = 64,
                CreateOptions = BitmapCreateOptions.IgnoreImageCache
            };
            bitmap.UriSource = new Uri(Path.GetFullPath(path));
            tab.FaviconImage.Source = bitmap;
            UpdateTabVisual(tab);
        }
        catch { }
    }

    // The WinUI WebView2 control does not expose the controller ZoomFactor, so
    // page zoom uses the standardized CSS zoom property on the root element.
    // It is applied on every completed navigation so each site starts at its
    // saved zoom level.
    private static async Task ApplyZoomAsync(BrowserTab tab, CoreWebView2 core)
    {
        try
        {
            await core.ExecuteScriptAsync(BrowserScripts.BuildZoomScript(tab.ZoomFactor));
        }
        catch { }
    }

    private void NotifyUnlessPrompt(string message, NoticeKind kind)
    {
        if (_findBar.Visibility == Visibility.Visible)
            return;
        ShowNotice(message, kind);
    }

    private void OnNewWindowRequested(BrowserTab sourceTab, CoreWebView2NewWindowRequestedEventArgs args)
    {
        args.Handled = true;
        var uri = args.Uri;
        if (string.IsNullOrWhiteSpace(uri))
            return;

        if (UrlHelper.IsHttpUrl(uri) || uri.StartsWith("file:", StringComparison.OrdinalIgnoreCase))
        {
            CloseHub();
            var tab = CreateTabInternal(sourceTab.IsPrivate);
            ActivateTab(tab, focusAddress: false);
            _ = NavigateInTabAsync(tab, uri);
        }
        else
        {
            _ = LaunchExternalAsync(uri);
        }
    }

    private async Task LaunchExternalAsync(string uri)
    {
        try
        {
            if (!Uri.TryCreate(uri, UriKind.Absolute, out var parsed) || !await Launcher.LaunchUriAsync(parsed))
                ShowNotice("No app is available to open this link.", NoticeKind.Warning);
        }
        catch (Exception ex)
        {
            ShowNotice("Could not open this link: " + ex.Message, NoticeKind.Error);
        }
    }

    // ------------------------------------------------------------------
    // Web messages: shortcuts, store installs, media state
    // ------------------------------------------------------------------

    private void OnWebMessageReceived(BrowserTab tab, CoreWebView2WebMessageReceivedEventArgs args)
    {
        string json;
        try
        {
            json = args.WebMessageAsJson;
        }
        catch
        {
            return;
        }
        if (string.IsNullOrWhiteSpace(json))
            return;

        try
        {
            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
                return;
            if (!root.TryGetProperty("source", out var source) || source.GetString() != "pbbrowser")
                return;
            if (!root.TryGetProperty("type", out var typeElement))
                return;

            var type = typeElement.GetString();
            if (type == "shortcut")
            {
                var key = root.TryGetProperty("key", out var keyElement) ? keyElement.GetString() : null;
                if (!string.IsNullOrEmpty(key) && ReferenceEquals(tab, _activeTab) && IsMessageFromTabOrigin(tab, args))
                    HandleShortcut(key!);
            }
            else if (type == "install-store-extension")
            {
                if (!IsStoreMessage(args))
                    return;
                var url = root.TryGetProperty("url", out var urlElement) ? urlElement.GetString() : null;
                if (!string.IsNullOrWhiteSpace(url) &&
                    ExtensionStoreLinks.TryParse(url, ExtensionStore.ChromeWebStore, out var storeLink) && storeLink is not null)
                {
                    StartStorePageInstall(storeLink);
                }
            }
            else if (type == "media-state")
            {
                if (root.TryGetProperty("payload", out var mediaPayload))
                    HandleMediaState(tab, mediaPayload);
            }
            else if (type == "video-hover")
            {
                var hover = root.TryGetProperty("hover", out var hoverElement) &&
                    hoverElement.ValueKind == JsonValueKind.True;
                SetVideoHover(tab, hover);
            }
        }
        catch (JsonException)
        {
            // Ignore malformed messages from pages.
        }
    }

    /// <summary>True when a page message comes from the top-level document of the tab.</summary>
    private static bool IsMessageFromTabOrigin(BrowserTab tab, CoreWebView2WebMessageReceivedEventArgs args)
    {
        try
        {
            var source = args.Source ?? "";
            if (!Uri.TryCreate(source, UriKind.Absolute, out var sourceUri))
                return false;
            if (sourceUri.Scheme != Uri.UriSchemeHttp &&
                sourceUri.Scheme != Uri.UriSchemeHttps &&
                sourceUri.Scheme != Uri.UriSchemeFile)
                return false;
            if (!Uri.TryCreate(tab.Url, UriKind.Absolute, out var tabUri))
                return false;
            return string.Equals(
                sourceUri.GetLeftPart(UriPartial.Authority),
                tabUri.GetLeftPart(UriPartial.Authority),
                StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
        }
    }

    /// <summary>True when a store install message comes from a supported extension store page.</summary>
    private static bool IsStoreMessage(CoreWebView2WebMessageReceivedEventArgs args)
    {
        try
        {
            if (!Uri.TryCreate(args.Source ?? "", UriKind.Absolute, out var uri))
                return false;
            if (uri.Scheme != Uri.UriSchemeHttps)
                return false;
            var host = uri.Host.ToLowerInvariant();
            return host is "chromewebstore.google.com" or "chrome.google.com" or "microsoftedge.microsoft.com";
        }
        catch
        {
            return false;
        }
    }

    /// <summary>Updates the toolbar media control and the Windows media overlay from a page report.</summary>
    private void HandleMediaState(BrowserTab tab, JsonElement payload)
    {
        if (!_tabs.Contains(tab))
            return;
        var info = MediaSessionMessages.Parse(payload);
        if (info is null)
        {
            if (tab.Media is null)
                return;
            // A top-level frame with no media element reports null. Ignore such
            // reports briefly so an iframe that is actually playing audio is not
            // wiped out.
            if (Environment.TickCount64 - tab.MediaUpdatedAt < 5000)
                return;
            tab.Media = null;
        }
        else
        {
            tab.Media = info;
            tab.MediaUpdatedAt = Environment.TickCount64;
        }
        UpdateMediaUi();
    }

    private void OnContainsFullScreenElementChanged(BrowserTab tab, CoreWebView2 core)
    {
        if (!ReferenceEquals(tab, _activeTab))
            return;
        _webFullScreen = core.ContainsFullScreenElement;
        ApplyFullScreenState();
    }

    // ------------------------------------------------------------------
    // Downloads
    // ------------------------------------------------------------------

    private bool HasActiveDownloadsForTab(Guid tabId) =>
        _downloadOperations.Values.Any(d => d.TabId == tabId);

    /// <summary>Keeps a closed tab's hidden WebView alive until its downloads finish.</summary>
    private void DetachWebViewForDownload(BrowserTab tab)
    {
        var webView = tab.WebView;
        tab.WebView = null;
        if (webView is null)
            return;
        try
        {
            webView.Visibility = Visibility.Collapsed;
            _detachedDownloadHosts[tab.Id] = webView;
        }
        catch
        {
            try
            {
                _webViewHost.Children.Remove(webView);
                webView.Close();
            }
            catch { }
        }
    }

    private void ReleaseFinishedDownloadHosts()
    {
        foreach (var pair in _detachedDownloadHosts.ToList())
        {
            if (HasActiveDownloadsForTab(pair.Key))
                continue;
            _detachedDownloadHosts.Remove(pair.Key);
            try
            {
                _webViewHost.Children.Remove(pair.Value);
                pair.Value.Close();
            }
            catch { }
        }
    }

    private void OnDownloadStarting(BrowserTab tab, CoreWebView2DownloadStartingEventArgs args)
    {
        var operation = args.DownloadOperation;

        // WebView2 cannot install an extension from a store page. The store's
        // install button starts a CRX download, which WebView2 can interrupt.
        // Cancel that download and install the extension through the store
        // installer instead.
        if (ExtensionStoreLinks.TryParseCrxUrl(operation.Uri, out var storeLink) && storeLink is not null)
        {
            args.Cancel = true;
            StartStorePageInstall(storeLink);
            return;
        }

        var folder = _services.EffectiveDownloadsFolder;
        try
        {
            Directory.CreateDirectory(folder);
        }
        catch (Exception ex)
        {
            args.Cancel = true;
            ShowNotice("Could not create the downloads folder: " + ex.Message, NoticeKind.Error);
            return;
        }

        var rawName = Path.GetFileName(args.ResultFilePath);
        if (string.IsNullOrWhiteSpace(rawName))
            rawName = "download";
        var fileName = SanitizeFileName(rawName);
        var targetPath = GetUniqueDownloadPath(folder, fileName);

        args.ResultFilePath = targetPath;
        args.Handled = true;

        var record = new DownloadRecord
        {
            FileName = Path.GetFileName(targetPath),
            Url = operation.Uri ?? "",
            FullPath = targetPath,
            TotalBytes = Math.Max(0, operation.TotalBytesToReceive),
            BytesReceived = 0,
            State = DownloadState.InProgress,
            StartedAt = DateTimeOffset.UtcNow
        };

        var active = new ActiveDownload
        {
            Record = record,
            Operation = operation,
            TabId = tab.Id,
            LastPersisted = DateTimeOffset.UtcNow,
            LastUiUpdate = DateTimeOffset.UtcNow
        };
        _downloadOperations[record.Id] = active;

        operation.StateChanged += (_, _) => OnDownloadStateChanged(record.Id, operation);
        operation.BytesReceivedChanged += (_, _) => OnDownloadBytesChanged(record.Id, operation);

        _ = PersistDownloadAsync(record);
        ShowDownloadsPopupForDownload();
        UpdateDownloadUi(record.Clone());
    }

    private static string SanitizeFileName(string name)
    {
        foreach (var invalid in Path.GetInvalidFileNameChars())
            name = name.Replace(invalid, '_');
        name = name.Trim();
        return name.Length == 0 ? "download" : name;
    }

    private string GetUniqueDownloadPath(string folder, string fileName)
    {
        var baseName = Path.GetFileNameWithoutExtension(fileName);
        var extension = Path.GetExtension(fileName);
        var candidate = Path.Combine(folder, fileName);
        var counter = 1;

        bool InUse(string path) =>
            File.Exists(path) ||
            _downloadOperations.Values.Any(d => string.Equals(d.Record.FullPath, path, StringComparison.OrdinalIgnoreCase));

        while (InUse(candidate))
        {
            candidate = Path.Combine(folder, $"{baseName} ({counter}){extension}");
            counter++;
        }
        return candidate;
    }

    private void OnDownloadBytesChanged(string id, CoreWebView2DownloadOperation operation)
    {
        if (!_downloadOperations.TryGetValue(id, out var active))
            return;
        if (active.Record.State != DownloadState.InProgress)
            return;

        active.Record.BytesReceived = Math.Max(0, operation.BytesReceived);
        active.Record.TotalBytes = Math.Max(0, operation.TotalBytesToReceive);

        var now = DateTimeOffset.UtcNow;
        if (now - active.LastPersisted > TimeSpan.FromMilliseconds(350))
        {
            active.LastPersisted = now;
            _ = PersistDownloadAsync(active.Record);
        }
        // Progress events fire many times per second. A few updates per second
        // are enough for the downloads page.
        if (now - active.LastUiUpdate > TimeSpan.FromMilliseconds(200))
        {
            active.LastUiUpdate = now;
            UpdateDownloadUi(active.Record.Clone());
        }
    }

    private void OnDownloadStateChanged(string id, CoreWebView2DownloadOperation operation)
    {
        if (!_downloadOperations.TryGetValue(id, out var active))
            return;

        active.Record.BytesReceived = Math.Max(0, operation.BytesReceived);
        active.Record.TotalBytes = Math.Max(0, operation.TotalBytesToReceive);

        if (operation.State == CoreWebView2DownloadState.Completed)
        {
            active.Record.State = DownloadState.Completed;
            active.Record.CompletedAt = DateTimeOffset.UtcNow;
            _downloadOperations.Remove(id);
            ReleaseFinishedDownloadHosts();
            _ = PersistDownloadAsync(active.Record);
            UpdateDownloadUi(active.Record.Clone());
        }
        else if (operation.State == CoreWebView2DownloadState.Interrupted)
        {
            if (active.Record.State != DownloadState.Paused)
                active.Record.State = DownloadState.Interrupted;
            _ = PersistDownloadAsync(active.Record);
            UpdateDownloadUi(active.Record.Clone());
            NotifyUnlessPrompt($"Download interrupted: {active.Record.FileName}", NoticeKind.Warning);
        }
        else if (active.Record.State != DownloadState.Paused)
        {
            active.Record.State = DownloadState.InProgress;
            _ = PersistDownloadAsync(active.Record);
            UpdateDownloadUi(active.Record.Clone());
        }
    }

    private async Task PersistDownloadAsync(DownloadRecord record)
    {
        try
        {
            var copy = record.Clone();
            // A new download is not in the store yet, so UpdateAsync returns
            // false for it. Add it so the downloads list and popup can find it.
            if (!await _services.Downloads.UpdateAsync(copy))
                await _services.Downloads.AddAsync(copy);
        }
        catch { }
    }

    /// <summary>Sends a download update to the hub list and the popup window.</summary>
    private void UpdateDownloadUi(DownloadRecord record)
    {
        _hubView.UpdateDownload(record);
        _downloadsPopupWindow?.UpdateDownload(record);
    }

    private async Task DownloadActionAsync(string id, DownloadAction action)
    {
        if (!_downloadOperations.TryGetValue(id, out var active))
            return;

        switch (action)
        {
            case DownloadAction.Pause:
                active.Operation.Pause();
                active.Record.BytesReceived = Math.Max(0, active.Operation.BytesReceived);
                active.Record.TotalBytes = Math.Max(0, active.Operation.TotalBytesToReceive);
                active.Record.State = DownloadState.Paused;
                await PersistDownloadAsync(active.Record);
                UpdateDownloadUi(active.Record.Clone());
                break;

            case DownloadAction.Resume:
                active.Operation.Resume();
                active.Record.State = DownloadState.InProgress;
                await PersistDownloadAsync(active.Record);
                UpdateDownloadUi(active.Record.Clone());
                break;

            case DownloadAction.Cancel:
                _downloadOperations.Remove(id);
                active.Record.State = DownloadState.Cancelled;
                active.Record.CompletedAt = DateTimeOffset.UtcNow;
                try { active.Operation.Cancel(); } catch { }
                ReleaseFinishedDownloadHosts();
                await PersistDownloadAsync(active.Record);
                UpdateDownloadUi(active.Record.Clone());
                NotifyUnlessPrompt($"Download cancelled: {active.Record.FileName}", NoticeKind.Informational);
                break;
        }
    }

    private async Task RemoveDownloadAsync(string id)
    {
        if (_downloadOperations.TryGetValue(id, out var active))
        {
            _downloadOperations.Remove(id);
            if (active.Record.State is DownloadState.InProgress or DownloadState.Paused)
            {
                try { active.Operation.Cancel(); } catch { }
            }
            ReleaseFinishedDownloadHosts();
        }
        await _services.Downloads.RemoveAsync(id);
    }

    // ------------------------------------------------------------------
    // Extensions (WebView2 profile API)
    // ------------------------------------------------------------------

    private async Task<CoreWebView2Profile> GetExtensionProfileAsync()
    {
        if (_extensionHostWebView?.CoreWebView2 is { } existing)
            return existing.Profile;

        if (_extensionProfileTask is not null)
        {
            try
            {
                return await _extensionProfileTask;
            }
            catch
            {
                _extensionProfileTask = null;
                throw;
            }
        }

        _extensionProfileTask = CreateExtensionProfileAsync();
        try
        {
            return await _extensionProfileTask;
        }
        catch
        {
            _extensionProfileTask = null;
            throw;
        }
    }

    private async Task<CoreWebView2Profile> CreateExtensionProfileAsync()
    {
        var environment = await GetEnvironmentAsync();
        var webView = new WebView2
        {
            Visibility = Visibility.Collapsed,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch
        };
        _webViewHost.Children.Add(webView);
        try
        {
            // Extensions belong to the active profile, like in Chrome. The host
            // WebView is hidden; it only holds the profile for extension calls.
            await EnsureWebViewProfileAsync(webView, environment, isPrivate: false);
        }
        catch
        {
            try
            {
                _webViewHost.Children.Remove(webView);
                webView.Close();
            }
            catch { }
            throw;
        }
        _extensionHostWebView = webView;
        return webView.CoreWebView2.Profile;
    }

    /// <summary>Closes the hidden extension host so the next call uses the active profile.</summary>
    private void ResetExtensionHost()
    {
        CloseExtensionPopup();
        if (_extensionHostWebView is not null)
        {
            try
            {
                _webViewHost.Children.Remove(_extensionHostWebView);
                _extensionHostWebView.Close();
            }
            catch { }
            _extensionHostWebView = null;
        }
        if (_extensionProfileTask is null || _extensionProfileTask.IsCompleted)
            _extensionProfileTask = null;
    }

    private async Task<IReadOnlyList<BrowserExtensionItem>> GetExtensionsAsync()
    {
        var profile = await GetExtensionProfileAsync();
        var extensions = await profile.GetBrowserExtensionsAsync();
        return extensions
            .Select(e =>
            {
                var folder = ExtensionManifest.FindInstalledFolder(
                    _services.Paths.ExtensionsFolder,
                    e.Id,
                    _services.ExtensionFolders.GetFolder(e.Id));
                var iconPath = folder is null ? "" : ExtensionManifest.ReadIconPath(folder, 48);
                var accessSummary = folder is null ? "" : ExtensionManifest.ReadAccessSummary(folder);
                return new BrowserExtensionItem(
                    e.Id,
                    string.IsNullOrWhiteSpace(e.Name) ? e.Id : e.Name,
                    e.IsEnabled,
                    iconPath,
                    accessSummary);
            })
            .ToList();
    }

    private async Task<string?> PickExtensionFolderAsync()
    {
        var picker = new FolderPicker();
        picker.FileTypeFilter.Add("*");
        var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(this);
        WinRT.Interop.InitializeWithWindow.Initialize(picker, hwnd);
        var folder = await picker.PickSingleFolderAsync();
        return folder?.Path;
    }

    private async Task<string?> PickProfilePictureAsync()
    {
        var picker = new FileOpenPicker
        {
            SuggestedStartLocation = PickerLocationId.PicturesLibrary
        };
        picker.FileTypeFilter.Add(".jpg");
        picker.FileTypeFilter.Add(".jpeg");
        picker.FileTypeFilter.Add(".png");
        picker.FileTypeFilter.Add(".bmp");
        picker.FileTypeFilter.Add(".gif");
        picker.FileTypeFilter.Add(".webp");
        var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(this);
        WinRT.Interop.InitializeWithWindow.Initialize(picker, hwnd);
        var file = await picker.PickSingleFileAsync();
        return file?.Path;
    }

    private async Task InstallExtensionAsync(string folder)
    {
        var profile = await GetExtensionProfileAsync();
        var added = await profile.AddBrowserExtensionAsync(folder);
        if (!string.IsNullOrWhiteSpace(added?.Id))
            _services.ExtensionFolders.SetFolder(added.Id, folder);
        RefreshNewTabIfVisible();
        _ = RefreshPinnedExtensionInfoAsync();
    }

    /// <summary>
    /// Downloads an extension from the Chrome Web Store or Microsoft Edge Add-ons,
    /// unpacks it into the PBrowser data folder, and loads it in the active profile.
    /// </summary>
    private async Task<ExtensionInstallResult> InstallStoreExtensionAsync(ExtensionStoreLink link, IProgress<ExtensionDownloadProgress>? progress)
    {
        var download = await _services.ExtensionStore.InstallAsync(
            link,
            _services.Paths.ExtensionsFolder,
            cancellationToken: default,
            progress: progress);
        var profile = await GetExtensionProfileAsync();

        // When an older copy of the same extension is registered, remove it first
        // so WebView2 loads the new files.
        var existing = await profile.GetBrowserExtensionsAsync();
        var match = existing.FirstOrDefault(e => e.Id.Equals(download.ExtensionId, StringComparison.OrdinalIgnoreCase));
        if (match is not null)
            await match.RemoveAsync();

        var added = await profile.AddBrowserExtensionAsync(download.FolderPath);
        if (!string.IsNullOrWhiteSpace(added?.Id))
            _services.ExtensionFolders.SetFolder(added.Id, download.FolderPath);
        RefreshNewTabIfVisible();
        _ = RefreshPinnedExtensionInfoAsync();

        var name = !string.IsNullOrWhiteSpace(added?.Name) ? added!.Name : download.Name;
        if (string.IsNullOrWhiteSpace(name))
            name = download.ExtensionId;
        return new ExtensionInstallResult(
            link.Store,
            download.ExtensionId,
            added?.Id ?? download.ExtensionId,
            name,
            download.Version);
    }

    /// <summary>
    /// Installs an extension when its install button on the Chrome Web Store or
    /// Microsoft Edge Add-ons page starts a CRX download. The store installer
    /// retries the download, unpacks the package, and loads it in the active profile.
    /// </summary>
    private void StartStorePageInstall(ExtensionStoreLink link)
    {
        var key = link.Store + ":" + link.ExtensionId;
        if (!_storePageInstalls.Add(key))
            return;

        ShowNotice($"Downloading the extension from {link.StoreName}…", NoticeKind.Informational, "Installing extension");
        _ = RunStorePageInstallAsync(link, key);
    }

    private async Task RunStorePageInstallAsync(ExtensionStoreLink link, string key)
    {
        try
        {
            long lastPercent = -1;
            long lastBytes = -1;
            var progress = new Progress<ExtensionDownloadProgress>(value =>
            {
                var percent = value.TotalBytes > 0 ? value.BytesReceived * 100 / value.TotalBytes : -1;
                if (value.TotalBytes > 0)
                {
                    if (percent == lastPercent)
                        return;
                }
                else if (lastBytes >= 0 && value.BytesReceived - lastBytes < 512 * 1024)
                {
                    return;
                }
                lastPercent = percent;
                lastBytes = value.BytesReceived;
                var received = Fluent.FormatBytes(value.BytesReceived);
                var text = value.TotalBytes > 0
                    ? $"Downloading the extension from {link.StoreName}… {received} of {Fluent.FormatBytes(value.TotalBytes)} ({percent}%)"
                    : $"Downloading the extension from {link.StoreName}… {received}";
                ShowNotice(text, NoticeKind.Informational, "Installing extension");
            });
            var result = await InstallStoreExtensionAsync(link, progress);
            var name = string.IsNullOrWhiteSpace(result.Name) ? result.ExtensionId : result.Name;
            var version = string.IsNullOrWhiteSpace(result.Version) ? "" : " " + result.Version;
            NotifyUnlessPrompt(
                $"Installed {name}{version} from {link.StoreName}. Reload open pages to apply its content scripts.",
                NoticeKind.Success);
        }
        catch (Exception ex)
        {
            NotifyUnlessPrompt(
                $"Could not install the extension from {link.StoreName}: {ex.Message}",
                NoticeKind.Error);
        }
        finally
        {
            _storePageInstalls.Remove(key);
        }
    }

    private async Task SetExtensionEnabledAsync(string id, bool enabled)
    {
        var profile = await GetExtensionProfileAsync();
        var extensions = await profile.GetBrowserExtensionsAsync();
        var extension = extensions.FirstOrDefault(e => e.Id == id);
        if (extension is null)
            throw new InvalidOperationException("The extension was not found. Refresh the list and try again.");
        await extension.EnableAsync(enabled);
        _ = RefreshPinnedExtensionInfoAsync();
    }

    private async Task RemoveExtensionAsync(string id)
    {
        var profile = await GetExtensionProfileAsync();
        var extensions = await profile.GetBrowserExtensionsAsync();
        var extension = extensions.FirstOrDefault(e => e.Id == id);
        if (extension is null)
            throw new InvalidOperationException("The extension was not found. Refresh the list and try again.");
        await extension.RemoveAsync();
        _services.ExtensionFolders.Remove(id);

        // Drop the extension from the pinned toolbar and sidebar buttons.
        var current = _services.Settings.Current;
        if (current.PinnedToolbarExtensions.Any(x => x.Equals(id, StringComparison.OrdinalIgnoreCase)) ||
            current.PinnedSidebarExtensions.Any(x => x.Equals(id, StringComparison.OrdinalIgnoreCase)))
        {
            var updated = SettingsStore.Clone(current);
            updated.PinnedToolbarExtensions.RemoveAll(x => x.Equals(id, StringComparison.OrdinalIgnoreCase));
            updated.PinnedSidebarExtensions.RemoveAll(x => x.Equals(id, StringComparison.OrdinalIgnoreCase));
            await _services.Settings.SaveAsync(updated);
            OnSettingsChanged();
        }
        _ = RefreshPinnedExtensionInfoAsync();
    }

    // ------------------------------------------------------------------
    // Clearing browsing data
    // ------------------------------------------------------------------

    private async Task ClearBrowsingDataAsync(bool clearHistory, bool clearDownloads, bool clearSiteData)
    {
        if (clearHistory)
            await _services.History.ClearAsync();
        if (clearDownloads)
            await _services.Downloads.ClearAsync();
        if (clearSiteData)
        {
            // Cookies and cached files belong to a WebView2 profile. Clear the
            // profile of the active web tab, or the default profile when no
            // web tab is open, so the session that is in use starts clean.
            var activeCore = _activeTab is { Kind: BrowserTabKind.Web } ? _activeTab.WebView?.CoreWebView2 : null;
            var profile = activeCore?.Profile ?? await GetExtensionProfileAsync();
            await profile.ClearBrowsingDataAsync(CoreWebView2BrowsingDataKinds.AllProfile);
        }
        RefreshNewTabIfVisible();
    }

    // ------------------------------------------------------------------
    // Find in page
    // ------------------------------------------------------------------

    private async Task FindInPageAsync(bool backwards)
    {
        var query = _findBox.Text;
        if (string.IsNullOrEmpty(query))
        {
            _findStatus.Text = "";
            return;
        }

        var tab = _activeTab;
        var core = tab is { Kind: BrowserTabKind.Web } ? tab.WebView?.CoreWebView2 : null;
        if (core is null)
        {
            _findStatus.Text = "No web page";
            return;
        }

        try
        {
            var result = await core.ExecuteScriptAsync(BrowserScripts.BuildFindScript(query, backwards));
            var found = string.Equals((result ?? "").Trim().Trim('"'), "true", StringComparison.OrdinalIgnoreCase);
            _findStatus.Text = found ? "Found" : "No matches";
        }
        catch
        {
            _findStatus.Text = "Unavailable";
        }
    }
}
