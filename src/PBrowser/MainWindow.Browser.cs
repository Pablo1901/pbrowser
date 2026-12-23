using System.Text.Json;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Imaging;
using Microsoft.Web.WebView2.Core;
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

    private sealed class PendingCredential
    {
        public string Url { get; init; } = "";
        public string SiteName { get; init; } = "";
        public string Username { get; init; } = "";
        public string Password { get; init; } = "";
    }

    private PendingCredential? _pendingCredential;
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

        var webView = new WebView2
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
        var settings = core.Settings;
        settings.AreDefaultScriptDialogsEnabled = true;
        settings.AreDefaultContextMenusEnabled = true;
        settings.AreDevToolsEnabled = true;
        settings.IsStatusBarEnabled = true;
        settings.IsZoomControlEnabled = true;
        settings.IsBuiltInErrorPageEnabled = true;
        settings.AreBrowserAcceleratorKeysEnabled = false;
        settings.IsPasswordAutosaveEnabled = false;
        settings.IsGeneralAutofillEnabled = true;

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
        try
        {
            core.Profile.PreferredColorScheme = _services.Settings.Current.ForceDarkMode
                ? CoreWebView2PreferredColorScheme.Dark
                : CoreWebView2PreferredColorScheme.Auto;
        }
        catch
        {
            // Keep the default color scheme when the profile does not support it.
        }

        await core.AddScriptToExecuteOnDocumentCreatedAsync(BrowserScripts.ShortcutScript);
        await core.AddScriptToExecuteOnDocumentCreatedAsync(BrowserScripts.PasswordCaptureScript);
        await core.AddScriptToExecuteOnDocumentCreatedAsync(BrowserScripts.PasswordAutofillScript);
        await core.AddScriptToExecuteOnDocumentCreatedAsync(BrowserScripts.StoreInstallScript);
        await core.AddScriptToExecuteOnDocumentCreatedAsync(BrowserScripts.MediaSessionScript);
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
            UpdateVaultUi();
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
            UpdateVaultUi();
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
            UpdateVaultUi();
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
            UpdateVaultUi();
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

    private async Task UpdateHistoryTitleAsync(string url, string title)
    {
        try
        {
            if (await _services.History.UpdateTitleAsync(url, title))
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
        _ = LoadFaviconAsync(tab, core, uri);
    }

    private async Task LoadFaviconAsync(BrowserTab tab, CoreWebView2 core, string uri)
    {
        try
        {
            var stream = await core.GetFaviconAsync(CoreWebView2FaviconImageFormat.Png);
            if (stream is null || _isClosing || !_tabs.Contains(tab) || tab.FaviconImage is null)
                return;
            if (!string.Equals(tab.FaviconUri, uri, StringComparison.Ordinal))
                return;

            // Keep a copy of the page's own icon for bookmarks, the new tab page,
            // and address suggestions.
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

            stream.Seek(0);
            var bitmap = new BitmapImage();
            await bitmap.SetSourceAsync(stream);
            if (_isClosing || !_tabs.Contains(tab) || !string.Equals(tab.FaviconUri, uri, StringComparison.Ordinal))
                return;

            tab.FaviconImage.Source = bitmap;
            UpdateTabVisual(tab);
            if (iconBytes is not null)
            {
                var siteUrl = UrlHelper.IsHttpUrl(core.Source) ? core.Source : tab.Url;
                _ = Task.Run(() =>
                {
                    try { _services.Favicons.SaveIcon(siteUrl, iconBytes); } catch { }
                });
            }
        }
        catch
        {
            // Keep the default tab glyph when a favicon cannot be loaded or decoded.
        }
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
        if (_savePrompt.Visibility == Visibility.Visible || _findBar.Visibility == Visibility.Visible)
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
    // Web messages: shortcuts, password capture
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
                if (!string.IsNullOrEmpty(key) && ReferenceEquals(tab, _activeTab))
                    HandleShortcut(key!);
            }
            else if (type == "credentials-submitted")
            {
                if (root.TryGetProperty("payload", out var payload))
                    HandleCredentialSubmitted(tab, payload);
            }
            else if (type == "install-store-extension")
            {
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
            else if (type == "password-query")
            {
                _ = HandlePasswordQueryAsync(tab);
            }
            else if (type == "unlock-vault")
            {
                var password = "";
                if (root.TryGetProperty("payload", out var unlockPayload) &&
                    unlockPayload.TryGetProperty("password", out var passwordElement))
                    password = passwordElement.GetString() ?? "";
                _ = HandleUnlockVaultAsync(tab, password);
            }
            else if (type == "password-fill")
            {
                var username = "";
                if (root.TryGetProperty("payload", out var fillPayload) &&
                    fillPayload.TryGetProperty("username", out var usernameElement))
                    username = usernameElement.GetString() ?? "";
                _ = HandlePasswordFillAsync(tab, username);
            }
            else if (type == "open-passwords")
            {
                try { DispatcherQueue?.TryEnqueue(() => OpenHub(HubSection.Passwords)); } catch { }
            }
        }
        catch (JsonException)
        {
            // Ignore malformed messages from pages.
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

    private async Task HandlePasswordQueryAsync(BrowserTab tab)
    {
        try
        {
            if (!_tabs.Contains(tab) || tab.Kind != BrowserTabKind.Web)
                return;
            var core = tab.WebView?.CoreWebView2;
            if (core is null)
                return;
            if (!_services.Vault.IsUnlocked)
            {
                core.PostWebMessageAsJson(System.Text.Json.JsonSerializer.Serialize(new { source = "pbbrowser", type = "password-locked" }));
                return;
            }
            var matches = _services.Vault.FindForUrl(tab.Url).Take(8).ToList();
            if (matches.Count == 0)
                return;
            var payload = matches.Select(m => new { title = m.Title, username = m.Username }).ToArray();
            var json = System.Text.Json.JsonSerializer.Serialize(new
            {
                source = "pbbrowser",
                type = "password-list",
                payload
            });
            core.PostWebMessageAsJson(json);
        }
        catch
        {
            // The autofill helper is an add-on; never let it break the page.
        }
    }

    private async Task HandlePasswordFillAsync(BrowserTab tab, string username)
    {
        try
        {
            if (!_tabs.Contains(tab) || tab.Kind != BrowserTabKind.Web || !_services.Vault.IsUnlocked)
                return;
            var matches = _services.Vault.FindForUrl(tab.Url);
            PasswordEntry? entry = matches.FirstOrDefault(e =>
                string.Equals(e.Username ?? "", username, StringComparison.OrdinalIgnoreCase));
            if (entry is null && matches.Count == 1)
                entry = matches[0];
            if (entry is null)
                return;
            await FillCredentialAsync(tab, entry);
        }
        catch
        {
            // Ignore fill failures.
        }
    }

    private async Task HandleUnlockVaultAsync(BrowserTab tab, string password)
    {
        try
        {
            if (!_tabs.Contains(tab) || tab.Kind != BrowserTabKind.Web)
                return;
            var core = tab.WebView?.CoreWebView2;
            if (core is null)
                return;
            var result = await _services.Vault.UnlockAsync(password);
            if (result == VaultUnlockResult.Success)
            {
                await HandlePasswordQueryAsync(tab);
            }
            else
            {
                core.PostWebMessageAsJson(System.Text.Json.JsonSerializer.Serialize(new { source = "pbbrowser", type = "unlock-failed" }));
            }
        }
        catch
        {
            // Ignore unlock failures from the page helper.
        }
    }

    // ------------------------------------------------------------------
    // Password manager: fill and save
    // ------------------------------------------------------------------

    private void OnPasswordButtonClick()
    {
        var tab = _activeTab;
        if (tab is not { Kind: BrowserTabKind.Web } || !UrlHelper.IsHttpUrl(tab.Url) || !_services.Vault.IsUnlocked)
        {
            OpenHub(HubSection.Passwords);
            return;
        }

        var matches = _services.Vault.FindForUrl(tab.Url);
        if (matches.Count == 0)
        {
            OpenHub(HubSection.Passwords);
            return;
        }

        if (matches.Count == 1)
        {
            _ = FillCredentialAsync(tab, matches[0]);
            return;
        }

        var flyout = new MenuFlyout();
        foreach (var entry in matches.Take(8))
        {
            var captured = entry;
            var item = new MenuFlyoutItem
            {
                Text = string.IsNullOrWhiteSpace(captured.Username) ? captured.Title : $"{captured.Title} — {captured.Username}",
                Icon = Fluent.Icon("\uE8D7", 14, Palette.TextPrimary)
            };
            item.Click += (_, _) => _ = FillCredentialAsync(tab, captured);
            flyout.Items.Add(item);
        }
        flyout.Items.Add(new MenuFlyoutSeparator());
        var manage = new MenuFlyoutItem
        {
            Text = "Manage passwords",
            Icon = Fluent.Icon("\uE713", 14, Palette.TextPrimary)
        };
        manage.Click += (_, _) => OpenHub(HubSection.Passwords);
        flyout.Items.Add(manage);
        flyout.ShowAt(_passwordButton ?? (FrameworkElement)_menuButton);
    }

    private async Task FillCredentialAsync(BrowserTab tab, PasswordEntry entry)
    {
        try
        {
            CloseHub();
            if (!ReferenceEquals(tab, _activeTab))
                ActivateTab(tab);
            if (!_tabs.Contains(tab) || tab.Kind != BrowserTabKind.Web || !UrlHelper.HostMatches(tab.Url, entry.Url))
            {
                ShowNotice("Open the saved site before filling this login.", NoticeKind.Warning);
                return;
            }

            var core = await EnsureWebViewAsync(tab);
            var script = BrowserScripts.BuildFillScript(entry.Username, entry.Password);
            var result = await core.ExecuteScriptAsync(script);
            var ok = string.Equals((result ?? "").Trim().Trim('"'), "true", StringComparison.OrdinalIgnoreCase);
            _services.Vault.Touch();
            if (ok)
            {
                DismissSavePrompt(clearPending: true);
                ShowNotice("Filled saved login for " + UrlHelper.GetDisplayHost(entry.Url), NoticeKind.Success);
            }
            else
            {
                ShowNotice("No password field was found on this page. Open the site's sign-in page and try again.", NoticeKind.Warning);
            }
        }
        catch (Exception ex)
        {
            ShowNotice("Could not fill the saved login: " + ex.Message, NoticeKind.Error);
        }
    }

    private void OnContainsFullScreenElementChanged(BrowserTab tab, CoreWebView2 core)
    {
        if (!ReferenceEquals(tab, _activeTab))
            return;
        _webFullScreen = core.ContainsFullScreenElement;
        ApplyFullScreenState();
    }

    private void HandleCredentialSubmitted(BrowserTab tab, JsonElement payload)
    {
        if (tab.IsPrivate || tab.Kind != BrowserTabKind.Web || !UrlHelper.IsHttpUrl(tab.Url))
            return;
        if (!_services.Settings.Current.OfferSavePasswords)
            return;

        var username = payload.TryGetProperty("username", out var userElement) ? userElement.GetString() ?? "" : "";
        var password = payload.TryGetProperty("password", out var passElement) ? passElement.GetString() ?? "" : "";
        username = username.Trim();
        if (password.Length == 0)
            return;

        var update = false;
        if (_services.Vault.IsUnlocked)
        {
            var existing = _services.Vault.FindForUrl(tab.Url)
                .FirstOrDefault(e => string.Equals(e.Username ?? "", username, StringComparison.OrdinalIgnoreCase));
            if (existing is not null && existing.Password == password)
                return;
            update = existing is not null;
        }

        ShowSavePrompt(tab.Url, username, password, update);
    }

    private void ShowSavePrompt(string url, string username, string password, bool update)
    {
        var site = UrlHelper.GetDisplayHost(url);
        if (site.Length == 0)
            site = "this site";

        _pendingCredential = new PendingCredential
        {
            Url = url,
            SiteName = site,
            Username = username,
            Password = password
        };

        _saveTitle.Text = update ? $"Update password for {site}?" : $"Save password for {site}?";
        _saveSubtitle.Text = string.IsNullOrWhiteSpace(username) ? "PBrowser password manager" : username;
        _savePrimaryLabel.Text = update ? "Update password" : "Save";
        _savePrompt.Visibility = Visibility.Visible;
        UpdateStripHost();
        _savePromptTimer.Stop();
        _savePromptTimer.Start();
    }

    private void DismissSavePrompt(bool clearPending)
    {
        _savePromptTimer.Stop();
        _savePrompt.Visibility = Visibility.Collapsed;
        if (clearPending)
            _pendingCredential = null;
        UpdateStripHost();
    }

    private async Task AcceptSavePromptAsync()
    {
        var credential = _pendingCredential;
        if (credential is null)
        {
            DismissSavePrompt(clearPending: true);
            return;
        }
        if (_isPrivateWindow || credential.Password.Length == 0)
        {
            DismissSavePrompt(clearPending: true);
            return;
        }

        var xamlRoot = _root.XamlRoot;
        if (xamlRoot is null)
            return;

        try
        {
            if (!await VaultDialogs.EnsureUnlockedAsync(xamlRoot, _services.Vault))
                return;

            var existing = _services.Vault.FindForUrl(credential.Url)
                .FirstOrDefault(e => string.Equals(e.Username ?? "", credential.Username, StringComparison.OrdinalIgnoreCase));

            if (existing is not null && existing.Password == credential.Password)
            {
                DismissSavePrompt(clearPending: true);
                OnVaultChanged();
                ShowNotice("That password is already saved.", NoticeKind.Informational);
                return;
            }

            PasswordEntry entry;
            if (existing is not null)
            {
                entry = existing;
                entry.Password = credential.Password;
            }
            else
            {
                entry = new PasswordEntry
                {
                    Title = credential.SiteName,
                    Url = UrlHelper.GetOrigin(credential.Url),
                    Username = credential.Username,
                    Password = credential.Password
                };
            }

            await _services.Vault.SaveAsync(entry);
            DismissSavePrompt(clearPending: true);
            OnVaultChanged();
            ShowNotice(existing is not null
                ? $"Password updated for {credential.SiteName}"
                : $"Password saved for {credential.SiteName}",
                NoticeKind.Success);
        }
        catch (Exception ex)
        {
            DismissSavePrompt(clearPending: true);
            ShowNotice("Could not save password: " + ex.Message, NoticeKind.Error);
        }
    }

    private void OnVaultChanged()
    {
        UpdateVaultUi();
        if (_hubView is not null)
            _hubView.NotifyVaultChanged();
        _settingsView?.Refresh();
    }

    private void UpdateVaultUi()
    {
        if (_passwordButton is null || _passwordGlyph is null)
            return;

        var tab = _activeTab;
        var matches = tab is { Kind: BrowserTabKind.Web } && UrlHelper.IsHttpUrl(tab.Url) && _services.Vault.IsUnlocked
            ? _services.Vault.FindForUrl(tab.Url)
            : Array.Empty<PasswordEntry>();

        // Icon-only toolbar button: show the match with the icon colour, not a background.
        var hasMatch = matches.Count > 0;
        _passwordGlyph.Foreground = hasMatch ? Palette.AccentText : Palette.TextPrimary;

        var tooltip = hasMatch
            ? $"Fill saved password ({matches.Count})"
            : _services.Vault.IsUnlocked
                ? "Passwords (vault unlocked)"
                : _services.Vault.HasVault
                    ? "Passwords (vault locked)"
                    : "Passwords";
        ToolTipService.SetToolTip(_passwordButton, tooltip);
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
        _hubView.UpdateDownload(record.Clone());
        NotifyUnlessPrompt($"Download started: {record.FileName}", NoticeKind.Informational);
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
            _hubView.UpdateDownload(active.Record.Clone());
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
            _hubView.UpdateDownload(active.Record.Clone());
            NotifyUnlessPrompt($"Download complete: {active.Record.FileName}", NoticeKind.Success);
        }
        else if (operation.State == CoreWebView2DownloadState.Interrupted)
        {
            if (active.Record.State != DownloadState.Paused)
                active.Record.State = DownloadState.Interrupted;
            _ = PersistDownloadAsync(active.Record);
            _hubView.UpdateDownload(active.Record.Clone());
            NotifyUnlessPrompt($"Download interrupted: {active.Record.FileName}", NoticeKind.Warning);
        }
        else if (active.Record.State != DownloadState.Paused)
        {
            active.Record.State = DownloadState.InProgress;
            _ = PersistDownloadAsync(active.Record);
            _hubView.UpdateDownload(active.Record.Clone());
        }
    }

    private async Task PersistDownloadAsync(DownloadRecord record)
    {
        try
        {
            await _services.Downloads.UpdateAsync(record.Clone());
        }
        catch { }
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
                _hubView.UpdateDownload(active.Record.Clone());
                break;

            case DownloadAction.Resume:
                active.Operation.Resume();
                active.Record.State = DownloadState.InProgress;
                await PersistDownloadAsync(active.Record);
                _hubView.UpdateDownload(active.Record.Clone());
                break;

            case DownloadAction.Cancel:
                _downloadOperations.Remove(id);
                active.Record.State = DownloadState.Cancelled;
                active.Record.CompletedAt = DateTimeOffset.UtcNow;
                try { active.Operation.Cancel(); } catch { }
                ReleaseFinishedDownloadHosts();
                await PersistDownloadAsync(active.Record);
                _hubView.UpdateDownload(active.Record.Clone());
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
            .Select(e => new BrowserExtensionItem(e.Id, string.IsNullOrWhiteSpace(e.Name) ? e.Id : e.Name, e.IsEnabled))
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
