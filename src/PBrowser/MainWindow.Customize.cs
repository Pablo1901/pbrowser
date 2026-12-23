using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using PBrowser.Core.Models;
using PBrowser.Core.Services;
using PBrowser.Ui;
using PBrowser.Views;
using HubSection = PBrowser.Views.HubSection;

namespace PBrowser;

// Toolbar and sidebar customization: which optional buttons are shown, where
// they live (toolbar and/or sidebar), sidebar side and visibility, pinned apps,
// and pinned extensions.
public sealed partial class MainWindow
{
    private IReadOnlyList<BrowserExtensionItem> _knownExtensions = Array.Empty<BrowserExtensionItem>();
    private string _extensionChromeSignature = "";
    private bool _loadingExtensionChrome;
    private static readonly (string Id, string Title, string Glyph, string Tooltip, HubSection? Section, bool AllowToolbar)[] ChromeItems =
    {
        (BrowserItemIds.NewTab, "New tab", "\uE710", "New tab (Ctrl+T)", null, false),
        (BrowserItemIds.Home, "Home", "\uE80F", "Home", null, true),
        (BrowserItemIds.Bookmarks, "Bookmarks", "\uE734", "Bookmarks (Ctrl+Shift+O)", HubSection.Bookmarks, true),
        (BrowserItemIds.History, "History", "\uE81C", "History (Ctrl+H)", HubSection.History, true),
        (BrowserItemIds.Downloads, "Downloads", "\uE896", "Downloads (Ctrl+J)", HubSection.Downloads, true),
        (BrowserItemIds.Passwords, "Passwords", "\uE8D7", "Passwords", HubSection.Passwords, true),
        (BrowserItemIds.Extensions, "Extensions", "\uEA86", "Extensions", HubSection.Extensions, true),
        (BrowserItemIds.Settings, "Settings", "\uE713", "Settings (Ctrl+,)", null, true)
    };

    private static (string Id, string Title, string Glyph, string Tooltip, HubSection? Section, bool AllowToolbar)? FindChromeItem(string id)
    {
        foreach (var item in ChromeItems)
        {
            if (item.Id.Equals(id, StringComparison.OrdinalIgnoreCase))
                return item;
        }
        return null;
    }

    private static bool IsSidebarOnRight(BrowserSettings settings) =>
        string.Equals(settings.SidebarPosition, "Right", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// A short value that changes only when the toolbar or sidebar content
    /// changes, so other settings do not rebuild those controls.
    /// </summary>
    internal static string ComputeChromeSignature(BrowserSettings settings)
    {
        var parts = new List<string>
        {
            settings.ShowSidebar ? "1" : "0",
            settings.SidebarPosition ?? "",
            string.Join(",", settings.ToolbarItems ?? new List<string>()),
            string.Join(",", settings.SidebarItems ?? new List<string>()),
            string.Join(",", settings.PinnedToolbarExtensions ?? new List<string>()),
            string.Join(",", settings.PinnedSidebarExtensions ?? new List<string>())
        };
        if (settings.PinnedApps is not null)
        {
            foreach (var app in settings.PinnedApps)
                parts.Add((app.Title ?? "") + "|" + (app.Url ?? ""));
        }
        return string.Join("\n", parts);
    }

    private void ApplySidebarSide()
    {
        if (_mainRow is null || _mainRow.ColumnDefinitions.Count < 2)
            return;
        var right = IsSidebarOnRight(_services.Settings.Current);

        // Keep the star width on the page area and the Auto width on the rail.
        // Moving only the column indexes made the rail take all remaining
        // width on the right side (half of the window or more).
        _mainRow.ColumnDefinitions[0].Width = right ? new GridLength(1, GridUnitType.Star) : GridLength.Auto;
        _mainRow.ColumnDefinitions[1].Width = right ? GridLength.Auto : new GridLength(1, GridUnitType.Star);
        Grid.SetColumn(_rail, right ? 1 : 0);
        if (_pageFrame is not null)
            Grid.SetColumn(_pageFrame, right ? 0 : 1);
    }

    private void ApplyChromeCustomization()
    {
        if (_rail is null || _toolbarItemsPanel is null)
            return;

        ApplySidebarSide();
        RebuildToolbarItems();
        RebuildSidebar();
        UpdateChromeVisibility();
        UpdateNavigationButtons();
        UpdateVaultUi();
        UpdateRailState();
        _ = RefreshPinnedExtensionInfoAsync();
    }

    private void RebuildToolbarItems()
    {
        if (_toolbarItemsPanel is null)
            return;

        _toolbarItemsPanel.Children.Clear();
        _homeButton = null;
        _passwordButton = null;
        _passwordGlyph = null;

        foreach (var id in _services.Settings.Current.ToolbarItems)
        {
            var meta = FindChromeItem(id);
            if (meta is null || !meta.Value.AllowToolbar)
                continue;

            Button button;
            if (id == BrowserItemIds.Passwords)
            {
                _passwordGlyph = Fluent.Icon(meta.Value.Glyph, 16, Palette.TextPrimary);
                button = Fluent.ToolbarButton(_passwordGlyph, meta.Value.Tooltip, (_, _) => OnPasswordButtonClick());
                _passwordButton = button;
            }
            else if (id == BrowserItemIds.Home)
            {
                button = Fluent.ToolbarButton(meta.Value.Glyph, meta.Value.Tooltip, (_, _) => GoHome());
                _homeButton = button;
            }
            else if (id == BrowserItemIds.Settings)
            {
                button = Fluent.ToolbarButton(meta.Value.Glyph, meta.Value.Tooltip, (_, _) => OpenSettingsTab());
            }
            else if (meta.Value.Section is HubSection section)
            {
                button = Fluent.ToolbarButton(meta.Value.Glyph, meta.Value.Tooltip, (_, _) => OpenHub(section));
            }
            else
            {
                continue;
            }
            _toolbarItemsPanel.Children.Add(button);
        }

        _toolbarItemsPanel.Children.Add(CreateExtensionsToolbarButton());
    }

    private void RebuildSidebar()
    {
        if (_rail is null)
            return;

        var settings = _services.Settings.Current;
        var right = IsSidebarOnRight(settings);
        _rail.Children.Clear();
        _railButtons.Clear();
        _railNewTabButton = null;
        _railSettingsButton = null;

        _rail.Children.Add(new Border
        {
            Width = 1,
            Background = Palette.Divider,
            HorizontalAlignment = right ? HorizontalAlignment.Left : HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Stretch
        });

        var items = new StackPanel
        {
            Spacing = 4,
            Margin = new Thickness(0, 8, 0, 8),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Top
        };

        if (settings.PinnedApps.Count > 0)
        {
            foreach (var app in settings.PinnedApps)
                items.Children.Add(CreatePinnedAppButton(app.Title, app.Url));
            items.Children.Add(new Border { Height = 1, Width = 24, Background = Palette.Divider, Margin = new Thickness(0, 4, 0, 4) });
        }

        foreach (var id in settings.SidebarItems)
        {
            var meta = FindChromeItem(id);
            if (meta is null)
                continue;

            if (id == BrowserItemIds.NewTab)
            {
                _railNewTabButton = CreateRailButton(meta.Value.Glyph, meta.Value.Tooltip, NewTab);
                items.Children.Add(_railNewTabButton);
            }
            else if (id == BrowserItemIds.Settings)
            {
                _railSettingsButton = CreateRailButton(meta.Value.Glyph, meta.Value.Tooltip, () => OpenSettingsTab());
                items.Children.Add(_railSettingsButton);
            }
            else if (meta.Value.Section is HubSection section)
            {
                var button = CreateRailButton(meta.Value.Glyph, meta.Value.Tooltip, () => OpenHub(section));
                _railButtons[section] = (button, (FontIcon)button.Content!);
                items.Children.Add(button);
            }
            else if (id == BrowserItemIds.Home)
            {
                items.Children.Add(CreateRailButton(meta.Value.Glyph, meta.Value.Tooltip, GoHome));
            }
        }

        if (settings.SidebarItems.Count > 0 || settings.PinnedApps.Count > 0)
            items.Children.Add(new Border { Height = 1, Width = 24, Background = Palette.Divider, Margin = new Thickness(0, 4, 0, 4) });
        items.Children.Add(CreateExtensionsRailButton());

        // The rail itself scrolls when many pinned apps or buttons are shown.
        var scroll = new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Hidden,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            VerticalScrollMode = ScrollMode.Auto,
            HorizontalScrollMode = ScrollMode.Disabled,
            Content = items
        };
        _rail.Children.Add(scroll);
    }

    private Button CreatePinnedAppButton(string title, string url)
    {
        var tile = Fluent.Tile(title, url, 28);
        var button = new Button
        {
            Content = tile,
            Width = 40,
            Height = 40,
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
        ToolTipService.SetToolTip(button, $"{title}\n{url}");
        button.Click += (_, _) => NavigateInActiveTab(url);

        var menu = new MenuFlyout();
        var remove = new MenuFlyoutItem
        {
            Text = "Remove from sidebar",
            Icon = Fluent.Icon("\uE74D", 14, Palette.TextPrimary)
        };
        remove.Click += async (_, _) => await RemovePinnedAppAsync(url);
        menu.Items.Add(remove);
        button.ContextFlyout = menu;
        return button;
    }

    private async Task RemovePinnedAppAsync(string url)
    {
        try
        {
            var updated = SettingsStore.Clone(_services.Settings.Current);
            updated.PinnedApps = updated.PinnedApps
                .Where(a => !string.Equals(a.Url, url, StringComparison.OrdinalIgnoreCase))
                .ToList();
            await _services.Settings.SaveAsync(updated);
            OnSettingsChanged();
            ShowNotice("Removed pinned app from the sidebar", NoticeKind.Informational);
        }
        catch (Exception ex)
        {
            ShowNotice("Could not update pinned apps: " + ex.Message, NoticeKind.Error);
        }
    }

    // ------------------------------------------------------------------
    // Pinned extensions
    // ------------------------------------------------------------------

    private string GetExtensionDisplayName(string extensionId)
    {
        var match = _knownExtensions.FirstOrDefault(e => e.Id.Equals(extensionId, StringComparison.OrdinalIgnoreCase));
        return match is not null && !string.IsNullOrWhiteSpace(match.Name) ? match.Name : "Extension";
    }

    private Button CreateExtensionToolbarButton(string extensionId)
    {
        var name = GetExtensionDisplayName(extensionId);
        return Fluent.ToolbarButton("\uEA86", $"{name} (extension)", (_, _) => OpenExtensionAction(extensionId));
    }

    private Button CreateExtensionsToolbarButton()
    {
        var button = Fluent.ToolbarButton("\uEA86", "Extensions", (_, _) => { }, 16, null, 36, 34);
        var flyout = new MenuFlyout();
        button.Click += (_, _) => ShowExtensionsMenu(flyout, button);
        return button;
    }

    private Button CreateExtensionsRailButton()
    {
        var tile = Fluent.Tile("Extensions", null, 28);
        var button = new Button
        {
            Content = tile,
            Width = 40,
            Height = 40,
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
        ToolTipService.SetToolTip(button, "Extensions");
        var flyout = new MenuFlyout();
        button.Click += (_, _) => ShowExtensionsMenu(flyout, button);
        return button;
    }

    private void ShowExtensionsMenu(MenuFlyout flyout, FrameworkElement placement)
    {
        flyout.Items.Clear();
        if (_knownExtensions.Count == 0)
        {
            flyout.Items.Add(new MenuFlyoutItem { Text = "No extensions installed", IsEnabled = false });
        }
        else
        {
            foreach (var extension in _knownExtensions)
            {
                var item = new MenuFlyoutItem { Text = extension.Name, Icon = Fluent.Icon("\uEA86", 14, Palette.TextPrimary) };
                var id = extension.Id;
                item.Click += (_, _) => OpenExtensionAction(id);
                flyout.Items.Add(item);
            }
        }
        flyout.Items.Add(new MenuFlyoutSeparator());
        var manage = new MenuFlyoutItem { Text = "Manage extensions", Icon = Fluent.Icon("\uE713", 14, Palette.TextPrimary) };
        manage.Click += (_, _) => OpenHub(HubSection.Extensions);
        flyout.Items.Add(manage);
        flyout.ShowAt(placement);
    }

    private Button CreateExtensionRailButton(string extensionId)
    {
        var name = GetExtensionDisplayName(extensionId);
        var tile = Fluent.Tile(name, null, 28);
        var button = new Button
        {
            Content = tile,
            Width = 40,
            Height = 40,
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
        ToolTipService.SetToolTip(button, $"{name} (extension)");
        button.Click += (_, _) => OpenExtensionAction(extensionId);

        var menu = new MenuFlyout();
        var unpin = new MenuFlyoutItem
        {
            Text = "Unpin from sidebar",
            Icon = Fluent.Icon("\uE74D", 14, Palette.TextPrimary)
        };
        unpin.Click += async (_, _) => await UnpinExtensionAsync(extensionId, toolbar: false);
        menu.Items.Add(unpin);
        button.ContextFlyout = menu;
        return button;
    }

    /// <summary>Pins or unpins an extension on the toolbar and/or the sidebar.</summary>
    private async Task SetExtensionPinnedAsync(string extensionId, bool toolbar, bool sidebar)
    {
        try
        {
            var updated = SettingsStore.Clone(_services.Settings.Current);
            updated.PinnedToolbarExtensions = UpdatePinnedList(updated.PinnedToolbarExtensions, extensionId, toolbar);
            updated.PinnedSidebarExtensions = UpdatePinnedList(updated.PinnedSidebarExtensions, extensionId, sidebar);
            await _services.Settings.SaveAsync(updated);
            OnSettingsChanged();
            var name = GetExtensionDisplayName(extensionId);
            var where = toolbar && sidebar ? "toolbar and sidebar" : toolbar ? "toolbar" : sidebar ? "sidebar" : "";
            ShowNotice(where.Length == 0 ? $"{name} unpinned" : $"Pinned {name} to the {where}", NoticeKind.Success);
        }
        catch (Exception ex)
        {
            ShowNotice("Could not update pinned extensions: " + ex.Message, NoticeKind.Error);
        }
    }

    private async Task UnpinExtensionAsync(string extensionId, bool toolbar)
    {
        try
        {
            var updated = SettingsStore.Clone(_services.Settings.Current);
            if (toolbar)
                updated.PinnedToolbarExtensions.RemoveAll(id => id.Equals(extensionId, StringComparison.OrdinalIgnoreCase));
            else
                updated.PinnedSidebarExtensions.RemoveAll(id => id.Equals(extensionId, StringComparison.OrdinalIgnoreCase));
            await _services.Settings.SaveAsync(updated);
            OnSettingsChanged();
            ShowNotice(toolbar ? "Unpinned extension from the toolbar" : "Unpinned extension from the sidebar", NoticeKind.Informational);
        }
        catch (Exception ex)
        {
            ShowNotice("Could not update pinned extensions: " + ex.Message, NoticeKind.Error);
        }
    }

    private static List<string> UpdatePinnedList(List<string> current, string extensionId, bool pinned)
    {
        var result = current.Where(id => !id.Equals(extensionId, StringComparison.OrdinalIgnoreCase)).ToList();
        if (pinned)
            result.Add(extensionId.ToLowerInvariant());
        return result;
    }

    /// <summary>
    /// Opens the extension's popup page, or its options page when it has no
    /// popup, in a new tab. The WebView2 engine has no popup window API, so the
    /// page opens as a tab like chrome-extension:// pages in other browsers.
    /// </summary>
    private void OpenExtensionAction(string extensionId)
    {
        var info = _knownExtensions.FirstOrDefault(e => e.Id.Equals(extensionId, StringComparison.OrdinalIgnoreCase));
        if (info is not null && !info.IsEnabled)
        {
            OpenHub(HubSection.Extensions);
            ShowNotice($"{GetExtensionDisplayName(extensionId)} is disabled. Enable it on the Extensions page to use it.", NoticeKind.Informational);
            return;
        }

        var folder = ExtensionManifest.FindInstalledFolder(
            _services.Paths.ExtensionsFolder,
            extensionId,
            _services.ExtensionFolders.GetFolder(extensionId));
        var url = ExtensionManifest.BuildStartPageUrl(folder ?? "", extensionId);
        if (url is null)
        {
            // No popup or options page is known: show the Extensions page.
            OpenHub(HubSection.Extensions);
            return;
        }
        OpenNewTab(url, background: false);
    }

    /// <summary>Loads extension names for the pinned buttons and rebuilds them when they change.</summary>
    private async Task RefreshPinnedExtensionInfoAsync()
    {
        var settings = _services.Settings.Current;
        if (settings.PinnedToolbarExtensions.Count == 0 && settings.PinnedSidebarExtensions.Count == 0)
            return;
        if (_loadingExtensionChrome)
            return;
        _loadingExtensionChrome = true;
        try
        {
            var extensions = await GetExtensionsAsync();
            var signature = string.Join("|", extensions
                .OrderBy(e => e.Id, StringComparer.Ordinal)
                .Select(e => $"{e.Id}:{e.Name}:{(e.IsEnabled ? "1" : "0")}"));
            if (string.Equals(signature, _extensionChromeSignature, StringComparison.Ordinal))
                return;
            _extensionChromeSignature = signature;
            _knownExtensions = extensions;
            RebuildToolbarItems();
            RebuildSidebar();
            UpdateChromeVisibility();
            UpdateNavigationButtons();
            UpdateRailState();
        }
        catch
        {
            // Keep the generic extension icon when the extension list is unavailable.
        }
        finally
        {
            _loadingExtensionChrome = false;
        }
    }

    // ------------------------------------------------------------------
    // Customize dialog
    // ------------------------------------------------------------------

    private async Task ShowCustomizeDialogAsync()
    {
        var xamlRoot = _root.XamlRoot;
        if (xamlRoot is null)
            return;

        var current = _services.Settings.Current;
        bool Has(List<string> list, string id) => list.Any(i => i.Equals(id, StringComparison.OrdinalIgnoreCase));

        // Optional buttons: choose Toolbar, Sidebar, both, or neither.
        var toolbarChecks = new Dictionary<string, CheckBox>();
        var sidebarChecks = new Dictionary<string, CheckBox>();
        var itemsPanel = new StackPanel { Spacing = 0 };
        foreach (var meta in ChromeItems)
        {
            var toolbarCheck = new CheckBox
            {
                Content = "Toolbar",
                IsChecked = Has(current.ToolbarItems, meta.Id),
                IsEnabled = meta.AllowToolbar,
                MinWidth = 0,
                VerticalAlignment = VerticalAlignment.Center
            };
            var sidebarCheck = new CheckBox
            {
                Content = "Sidebar",
                IsChecked = Has(current.SidebarItems, meta.Id),
                MinWidth = 0,
                VerticalAlignment = VerticalAlignment.Center
            };
            toolbarChecks[meta.Id] = toolbarCheck;
            sidebarChecks[meta.Id] = sidebarCheck;

            var row = new Grid { ColumnSpacing = 8, Padding = new Thickness(0, 4, 0, 4) };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var label = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, VerticalAlignment = VerticalAlignment.Center };
            label.Children.Add(Fluent.Icon(meta.Glyph, 15, Palette.TextSecondary));
            label.Children.Add(Fluent.Text(meta.Title, 13));
            row.Children.Add(label);

            Grid.SetColumn(toolbarCheck, 1);
            row.Children.Add(toolbarCheck);
            Grid.SetColumn(sidebarCheck, 2);
            row.Children.Add(sidebarCheck);
            itemsPanel.Children.Add(row);
        }

        // Sidebar options.
        var showSidebarToggle = new ToggleSwitch
        {
            IsOn = current.ShowSidebar,
            OnContent = "",
            OffContent = "",
            MinWidth = 0,
            VerticalAlignment = VerticalAlignment.Center
        };
        var sideCombo = Fluent.ComboBox(new[] { "Left", "Right" }, IsSidebarOnRight(current) ? "Right" : "Left", 130);

        // Pinned apps.
        var pinned = current.PinnedApps.Where(a => a is not null).Select(a => a.Clone()).ToList();
        var pinnedPanel = new StackPanel { Spacing = 2 };
        var pinnedError = Fluent.Caption("");
        pinnedError.Foreground = Palette.Danger;
        pinnedError.Visibility = Visibility.Collapsed;

        void RenderPinned()
        {
            pinnedPanel.Children.Clear();
            if (pinned.Count == 0)
            {
                pinnedPanel.Children.Add(Fluent.Caption("No pinned apps yet. Pin the page in the active tab or add an address below."));
                return;
            }
            foreach (var app in pinned)
            {
                var entry = app;
                var row = new Grid { ColumnSpacing = 10, Padding = new Thickness(0, 3, 0, 3) };
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                var tile = Fluent.Tile(entry.Title, entry.Url, 26);
                Grid.SetColumn(tile, 0);
                row.Children.Add(tile);

                var text = new StackPanel { Spacing = 0, VerticalAlignment = VerticalAlignment.Center };
                text.Children.Add(Fluent.Strong(entry.Title, 13, ellipsis: true));
                text.Children.Add(Fluent.Caption(UrlHelper.GetDisplayHost(entry.Url), ellipsis: true));
                Grid.SetColumn(text, 1);
                row.Children.Add(text);

                var remove = Fluent.IconButton("\uE74D", "Remove pinned app", (_, _) =>
                {
                    pinned.Remove(entry);
                    RenderPinned();
                }, 12, 28, 28, 6, null, Palette.TextSecondary);
                Grid.SetColumn(remove, 2);
                row.Children.Add(remove);
                pinnedPanel.Children.Add(row);
            }
        }

        bool TryAddPinned(string rawTitle, string rawUrl, out string error)
        {
            error = "";
            if (!UrlHelper.TryNormalizeSiteUrl(rawUrl, out var url))
            {
                error = "Enter a valid web address, for example https://example.com.";
                return false;
            }
            if (pinned.Any(a => UrlHelper.NormalizeForCompare(a.Url) == UrlHelper.NormalizeForCompare(url)))
            {
                error = "That app is already pinned.";
                return false;
            }
            if (pinned.Count >= BrowserSettings.MaxPinnedApps)
            {
                error = $"You can pin up to {BrowserSettings.MaxPinnedApps} apps.";
                return false;
            }
            var title = rawTitle.Trim();
            if (title.Length == 0)
                title = UrlHelper.GetDisplayHost(url);
            if (title.Length > 80)
                title = title[..80];
            pinned.Add(new PinnedApp { Title = title, Url = url });
            return true;
        }

        void ShowPinnedError(string error)
        {
            pinnedError.Text = error;
            pinnedError.Visibility = Visibility.Visible;
        }

        var nameBox = Fluent.TextBox("Name (optional)");
        var urlBox = Fluent.TextBox("https://example.com");
        var addButton = Fluent.SecondaryButton("Add", (_, _) =>
        {
            if (TryAddPinned(nameBox.Text, urlBox.Text, out var error))
            {
                nameBox.Text = "";
                urlBox.Text = "";
                pinnedError.Visibility = Visibility.Collapsed;
                RenderPinned();
            }
            else
            {
                ShowPinnedError(error);
            }
        }, glyph: "\uE710");
        addButton.VerticalAlignment = VerticalAlignment.Center;

        var addRow = new Grid { ColumnSpacing = 8 };
        addRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        addRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.3, GridUnitType.Star) });
        addRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(nameBox, 0);
        addRow.Children.Add(nameBox);
        Grid.SetColumn(urlBox, 1);
        addRow.Children.Add(urlBox);
        Grid.SetColumn(addButton, 2);
        addRow.Children.Add(addButton);

        var activeTab = _activeTab;
        var canPinCurrent = activeTab is { Kind: BrowserTabKind.Web } && UrlHelper.IsHttpUrl(activeTab.Url);
        var pinCurrent = Fluent.SecondaryButton("Pin current page", (_, _) =>
        {
            var tab = _activeTab;
            if (tab is not { Kind: BrowserTabKind.Web } || !UrlHelper.IsHttpUrl(tab.Url))
                return;
            var title = string.IsNullOrWhiteSpace(tab.Title) || tab.Title is "New tab" or "Loading…" ? "" : tab.Title;
            if (TryAddPinned(title, tab.Url, out var error))
            {
                pinnedError.Visibility = Visibility.Collapsed;
                RenderPinned();
            }
            else
            {
                ShowPinnedError(error);
            }
        }, glyph: "\uE718");
        pinCurrent.IsEnabled = canPinCurrent;
        pinCurrent.HorizontalAlignment = HorizontalAlignment.Left;

        RenderPinned();

        // Dialog layout.
        var content = new StackPanel { Spacing = 14, Width = 460 };
        content.Children.Add(DialogSectionTitle("Toolbar and sidebar buttons"));
        content.Children.Add(Fluent.Caption("Tick Toolbar, Sidebar, or both for each button. Back, Forward, Reload, the address bar, and the menu always stay on the toolbar.", wrap: true));
        content.Children.Add(itemsPanel);
        content.Children.Add(Fluent.Divider());

        content.Children.Add(DialogSectionTitle("Sidebar"));
        content.Children.Add(DialogRow("Show sidebar", "Hide the sidebar completely when you do not need it.", showSidebarToggle));
        content.Children.Add(DialogRow("Sidebar position", "Place the sidebar on the left or on the right side of the window.", sideCombo));
        content.Children.Add(Fluent.Divider());

        content.Children.Add(DialogSectionTitle("Pinned apps"));
        content.Children.Add(Fluent.Caption("Pinned apps appear at the top of the sidebar. Right-click a pinned app in the sidebar to remove it.", wrap: true));
        content.Children.Add(pinCurrent);
        content.Children.Add(addRow);
        content.Children.Add(pinnedError);
        content.Children.Add(pinnedPanel);

        var scroll = new ScrollViewer
        {
            Content = content,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            VerticalScrollMode = ScrollMode.Auto,
            HorizontalScrollMode = ScrollMode.Disabled,
            MaxHeight = 470
        };

        var dialog = new ContentDialog
        {
            XamlRoot = xamlRoot,
            RequestedTheme = _root.RequestedTheme,
            Title = "Customize toolbar and sidebar",
            Content = scroll,
            PrimaryButtonText = "Save",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Primary
        };

        ContentDialogResult result;
        try
        {
            result = await dialog.ShowAsync();
        }
        catch
        {
            return;
        }
        if (result != ContentDialogResult.Primary)
            return;

        var updated = SettingsStore.Clone(_services.Settings.Current);
        updated.ToolbarItems = BrowserItemIds.ToolbarChoices.Where(id => toolbarChecks[id].IsChecked == true).ToList();
        updated.SidebarItems = BrowserItemIds.All.Where(id => sidebarChecks[id].IsChecked == true).ToList();
        updated.ShowSidebar = showSidebarToggle.IsOn;
        updated.SidebarPosition = sideCombo.SelectedItem as string ?? BrowserSettings.DefaultSidebarPosition;
        updated.PinnedApps = pinned.Select(a => a.Clone()).ToList();

        try
        {
            await _services.Settings.SaveAsync(updated);
            OnSettingsChanged();
            ShowNotice("Toolbar and sidebar updated", NoticeKind.Success);
        }
        catch (Exception ex)
        {
            ShowNotice("Could not save the customization: " + ex.Message, NoticeKind.Error);
        }
    }

    private static TextBlock DialogSectionTitle(string text)
    {
        var title = Fluent.Strong(text, 14, Palette.TextPrimary);
        title.Margin = new Thickness(0, 2, 0, 0);
        return title;
    }

    private static Grid DialogRow(string title, string description, FrameworkElement control)
    {
        var grid = new Grid { ColumnSpacing = 12 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var text = new StackPanel { Spacing = 1, VerticalAlignment = VerticalAlignment.Center };
        text.Children.Add(Fluent.Text(title, 13, FontWeights.SemiBold, Palette.TextPrimary));
        text.Children.Add(Fluent.Caption(description, wrap: true));
        grid.Children.Add(text);

        control.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(control, 1);
        grid.Children.Add(control);
        return grid;
    }
}
