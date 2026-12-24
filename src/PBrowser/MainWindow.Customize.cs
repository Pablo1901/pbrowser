using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media.Imaging;
using PBrowser.Core.Models;
using PBrowser.Core.Services;
using PBrowser.Ui;
using PBrowser.Views;
using Windows.Foundation;
using Windows.Graphics;
using HubSection = PBrowser.Views.HubSection;

namespace PBrowser;

// Toolbar and sidebar customization: which optional buttons are shown, where
// they live (toolbar and/or sidebar), sidebar side and visibility, pinned apps,
// and the extensions menu.
public sealed partial class MainWindow
{
    private IReadOnlyList<BrowserExtensionItem> _knownExtensions = Array.Empty<BrowserExtensionItem>();
    private bool _loadingExtensionChrome;
    private Button? _extensionsToolbarButton;
    private Button? _extensionsRailButton;
    private Popup? _extensionsPopup;
    private FrameworkElement? _extensionsPlacement;
    private ExtensionPinTarget _extensionsTarget;
    private static readonly TimeSpan PopupToggleWindow = TimeSpan.FromMilliseconds(500);
    private ExtensionPopupWindow? _extensionPopupWindow;
    private DownloadsPopupWindow? _downloadsPopupWindow;
    private HistoryPopupWindow? _historyPopupWindow;
    private FrameworkElement? _extensionPopupAnchor;
    private FrameworkElement? _extensionPopupToggleAnchor;
    private DateTimeOffset _extensionPopupToggleAt;
    private Button? _downloadsToolbarButton;
    private Button? _downloadsRailButton;
    private FrameworkElement? _downloadsPopupAnchor;
    private FrameworkElement? _downloadsPopupToggleAnchor;
    private DateTimeOffset _downloadsPopupToggleAt;
    private FrameworkElement? _historyPopupAnchor;
    private FrameworkElement? _historyPopupToggleAnchor;
    private DateTimeOffset _historyPopupToggleAt;

    private enum ExtensionPinTarget
    {
        Toolbar,
        Sidebar
    }
    private static readonly (string Id, string Title, string Glyph, string Tooltip, HubSection? Section, bool AllowToolbar)[] ChromeItems =
    {
        (BrowserItemIds.NewTab, "New tab", "\uE710", "New tab (Ctrl+T)", null, false),
        (BrowserItemIds.Home, "Home", "\uE80F", "Home", null, true),
        (BrowserItemIds.Bookmarks, "Bookmarks", "\uE734", "Bookmarks (Ctrl+Shift+O)", HubSection.Bookmarks, true),
        (BrowserItemIds.History, "History", "\uE81C", "History (Ctrl+H)", HubSection.History, true),
        (BrowserItemIds.Downloads, "Downloads", "\uE896", "Downloads (Ctrl+J)", HubSection.Downloads, true),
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
        if (_rail is null || _toolbarItemsPanel is null || _toolbarRightItemsPanel is null)
            return;

        ApplySidebarSide();
        RebuildToolbarItems();
        RebuildSidebar();
        UpdateChromeVisibility();
        UpdateNavigationButtons();
        UpdateRailState();
        _ = RefreshPinnedExtensionInfoAsync();
    }

    private void RebuildToolbarItems()
    {
        if (_toolbarItemsPanel is null || _toolbarRightItemsPanel is null)
            return;

        _toolbarItemsPanel.Children.Clear();
        _toolbarRightItemsPanel.Children.Clear();
        _homeButton = null;
        _extensionsToolbarButton = null;
        _downloadsToolbarButton = null;

        var settings = _services.Settings.Current;
        foreach (var id in settings.ToolbarItems)
        {
            var meta = FindChromeItem(id);
            if (meta is null || !meta.Value.AllowToolbar)
                continue;

            Button button;
            if (id == BrowserItemIds.Extensions)
            {
                button = CreateExtensionsToolbarButton();
                _extensionsToolbarButton = button;
            }
            else if (id == BrowserItemIds.Home)
            {
                button = Fluent.ToolbarButton(meta.Value.Glyph, meta.Value.Tooltip, (_, _) => GoHome());
                AddMiddleClick(button, NewTab);
                _homeButton = button;
            }
            else if (id == BrowserItemIds.Settings)
            {
                button = Fluent.ToolbarButton(meta.Value.Glyph, meta.Value.Tooltip, (_, _) => OpenSettingsTab());
            }
            else if (id == BrowserItemIds.Downloads)
            {
                button = CreateDownloadsToolbarButton(meta.Value.Glyph, meta.Value.Tooltip);
            }
            else if (id == BrowserItemIds.History)
            {
                button = CreateHistoryToolbarButton(meta.Value.Glyph, meta.Value.Tooltip);
            }
            else if (meta.Value.Section is HubSection section)
            {
                button = Fluent.ToolbarButton(meta.Value.Glyph, meta.Value.Tooltip, (_, _) => OpenHub(section));
            }
            else
            {
                continue;
            }
            if (id == BrowserItemIds.Home)
                _toolbarItemsPanel.Children.Add(button);
            else
                _toolbarRightItemsPanel.Children.Add(button);
        }

        if (settings.PinnedToolbarExtensions is not null)
        {
            foreach (var extensionId in settings.PinnedToolbarExtensions)
                _toolbarRightItemsPanel.Children.Add(CreatePinnedExtensionToolbarButton(extensionId));
        }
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
        _extensionsRailButton = null;
        _downloadsRailButton = null;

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
            else if (id == BrowserItemIds.Extensions)
            {
                _extensionsRailButton = CreateExtensionsRailButton();
                items.Children.Add(_extensionsRailButton);
            }
            else if (id == BrowserItemIds.Downloads)
            {
                items.Children.Add(CreateDownloadsRailButton(meta.Value.Glyph, meta.Value.Tooltip));
            }
            else if (id == BrowserItemIds.History)
            {
                items.Children.Add(CreateHistoryRailButton(meta.Value.Glyph, meta.Value.Tooltip));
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

        if (settings.PinnedSidebarExtensions is not null)
        {
            foreach (var extensionId in settings.PinnedSidebarExtensions)
                items.Children.Add(CreatePinnedExtensionRailButton(extensionId));
        }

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
    // Extensions panel, pinned buttons, and popup windows
    // ------------------------------------------------------------------

    private string GetExtensionDisplayName(string extensionId)
    {
        var match = FindKnownExtension(extensionId);
        return match is not null && !string.IsNullOrWhiteSpace(match.Name) ? match.Name : "Extension";
    }

    private BrowserExtensionItem? FindKnownExtension(string extensionId) =>
        _knownExtensions.FirstOrDefault(e => e.Id.Equals(extensionId, StringComparison.OrdinalIgnoreCase));

    private BrowserExtensionItem ExtensionOrFallback(string extensionId) =>
        FindKnownExtension(extensionId) ?? new BrowserExtensionItem(extensionId, "Extension", true);

    private Button CreateExtensionsToolbarButton()
    {
        Button? button = null;
        button = Fluent.ToolbarButton("\uEA86", "Extensions", (_, _) =>
        {
            if (button is not null)
                ShowExtensionsPanel(ExtensionPinTarget.Toolbar, button);
        }, 16, null, 36, 34);
        return button;
    }

    private Button CreateExtensionsRailButton()
    {
        Button? button = null;
        button = CreateRailButton("\uEA86", "Extensions", () =>
        {
            if (button is not null)
                ShowExtensionsPanel(ExtensionPinTarget.Sidebar, button);
        });
        return button;
    }

    private Button CreateDownloadsToolbarButton(string glyph, string tooltip)
    {
        Button? button = null;
        button = Fluent.ToolbarButton(glyph, tooltip, (_, _) =>
        {
            if (button is not null)
                OpenDownloadsPopup(button);
        });
        _downloadsToolbarButton = button;
        return button;
    }

    private Button CreateDownloadsRailButton(string glyph, string tooltip)
    {
        Button? button = null;
        button = CreateRailButton(glyph, tooltip, () =>
        {
            if (button is not null)
                OpenDownloadsPopup(button);
        });
        _downloadsRailButton = button;
        return button;
    }

    private Button CreateHistoryToolbarButton(string glyph, string tooltip)
    {
        Button? button = null;
        button = Fluent.ToolbarButton(glyph, tooltip, (_, _) =>
        {
            if (button is not null)
                OpenHistoryPopup(button);
        });
        return button;
    }

    private Button CreateHistoryRailButton(string glyph, string tooltip)
    {
        Button? button = null;
        button = CreateRailButton(glyph, tooltip, () =>
        {
            if (button is not null)
                OpenHistoryPopup(button);
        });
        return button;
    }

    private static FrameworkElement CreateExtensionButtonIcon(string? iconPath, double size)
    {
        var host = new Grid { Width = size, Height = size };
        var fallback = Fluent.Icon("\uEA86", Math.Max(12, size - 4), Palette.TextSecondary);
        host.Children.Add(fallback);
        if (!string.IsNullOrWhiteSpace(iconPath))
        {
            try
            {
                if (File.Exists(iconPath))
                {
                    var bitmap = new BitmapImage { DecodePixelWidth = Math.Max(32, (int)Math.Round(size * 2)) };
                    bitmap.UriSource = new Uri(Path.GetFullPath(iconPath));
                    var image = new Image
                    {
                        Width = size,
                        Height = size,
                        Stretch = Microsoft.UI.Xaml.Media.Stretch.Uniform,
                        Source = bitmap
                    };
                    image.ImageFailed += (_, _) =>
                    {
                        image.Visibility = Visibility.Collapsed;
                        fallback.Visibility = Visibility.Visible;
                    };
                    fallback.Visibility = Visibility.Collapsed;
                    host.Children.Add(image);
                }
            }
            catch
            {
                // Keep the puzzle piece when the icon file cannot be read.
            }
        }
        return host;
    }

    private Button CreatePinnedExtensionToolbarButton(string extensionId)
    {
        var extension = ExtensionOrFallback(extensionId);
        var icon = CreateExtensionButtonIcon(extension.IconPath, 18);
        Button? button = null;
        button = Fluent.ToolbarButton(icon, extension.Name, (_, _) =>
        {
            if (button is not null)
                OpenExtensionPopup(extensionId, button);
        }, 36, 34);
        if (!extension.IsEnabled)
        {
            button.Opacity = 0.45;
            ToolTipService.SetToolTip(button, extension.Name + " (disabled)");
        }
        return button;
    }

    private Button CreatePinnedExtensionRailButton(string extensionId)
    {
        var extension = ExtensionOrFallback(extensionId);
        var icon = CreateExtensionButtonIcon(extension.IconPath, 22);
        Button? button = null;
        button = CreateRailButton(icon, extension.Name, () =>
        {
            if (button is not null)
                OpenExtensionPopup(extensionId, button);
        });
        if (!extension.IsEnabled)
        {
            button.Opacity = 0.45;
            ToolTipService.SetToolTip(button, extension.Name + " (disabled)");
        }
        return button;
    }

    private void ShowExtensionsPanel(ExtensionPinTarget target, FrameworkElement placement)
    {
        if (_isClosing || _root.XamlRoot is null)
            return;
        var popup = EnsureExtensionsPopup();
        if (popup.IsOpen && ReferenceEquals(_extensionsPlacement, placement) && _extensionsTarget == target)
        {
            CloseExtensionsPanel();
            return;
        }
        _extensionsTarget = target;
        _extensionsPlacement = placement;
        RenderExtensionsPanel();
        popup.XamlRoot = _root.XamlRoot;
        popup.IsOpen = true;
        PositionExtensionsPopup();
        _ = RefreshPinnedExtensionInfoAsync();
    }

    private Popup EnsureExtensionsPopup()
    {
        if (_extensionsPopup is not null)
            return _extensionsPopup;
        var popup = new Popup { IsLightDismissEnabled = true, IsTabStop = false };
        popup.Closed += (_, _) => { _extensionsPlacement = null; };
        _root.Children.Add(popup);
        _extensionsPopup = popup;
        return popup;
    }

    private void CloseExtensionsPanel()
    {
        _extensionsPlacement = null;
        if (_extensionsPopup is { IsOpen: true } popup)
        {
            try { popup.IsOpen = false; } catch { }
        }
    }

    private void RenderExtensionsPanel()
    {
        if (_extensionsPopup is null)
            return;
        var border = BuildExtensionsPanel(_extensionsTarget);
        border.RequestedTheme = _root.RequestedTheme;
        _extensionsPopup.Child = border;
    }

    private void PositionExtensionsPopup()
    {
        if (_extensionsPopup is null || !_extensionsPopup.IsOpen || _extensionsPlacement is null)
            return;
        try
        {
            if (_root.XamlRoot is null || _extensionsPlacement.ActualWidth <= 0)
                return;
            const double panelWidth = 360;
            var bounds = _extensionsPlacement.TransformToVisual(_root).TransformBounds(
                new Rect(0, 0, _extensionsPlacement.ActualWidth, _extensionsPlacement.ActualHeight));
            var maxX = Math.Max(8, _root.ActualWidth - panelWidth - 8);
            var x = Math.Clamp(bounds.X + bounds.Width / 2 - panelWidth / 2, 8, maxX);
            _extensionsPopup.XamlRoot = _root.XamlRoot;
            _extensionsPopup.HorizontalOffset = x;
            _extensionsPopup.VerticalOffset = bounds.Y + bounds.Height + 6;
        }
        catch
        {
            // Keep the last popup position.
        }
    }

    private Border BuildExtensionsPanel(ExtensionPinTarget target)
    {
        var panel = new StackPanel { Spacing = 0 };
        var header = Fluent.Text("Extensions", 13, FontWeights.SemiBold, Palette.TextPrimary);
        header.Margin = new Thickness(16, 14, 16, 10);
        panel.Children.Add(header);
        panel.Children.Add(Fluent.Divider());

        var list = new StackPanel { Spacing = 0 };
        if (_knownExtensions.Count == 0)
        {
            var empty = Fluent.Caption("No extensions installed");
            empty.Margin = new Thickness(16, 14, 16, 16);
            list.Children.Add(empty);
        }
        else
        {
            foreach (var extension in _knownExtensions)
                list.Children.Add(CreateExtensionPanelRow(extension, target));
        }
        var scroll = new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            VerticalScrollMode = ScrollMode.Auto,
            MaxHeight = 380,
            Padding = new Thickness(6, 4, 6, 4),
            Content = list
        };
        panel.Children.Add(scroll);
        panel.Children.Add(Fluent.Divider());
        panel.Children.Add(CreateExtensionPanelLink("\uEA86", "Manage extensions", () =>
        {
            CloseExtensionsPanel();
            OpenHub(HubSection.Extensions);
        }));
        panel.Children.Add(CreateExtensionPanelLink("\uE719", "Get extensions for Microsoft Edge", () =>
        {
            CloseExtensionsPanel();
            OpenNewTab("https://microsoftedge.microsoft.com/addons/Microsoft-Edge-Extensions-Home", background: false);
        }));

        return new Border
        {
            Width = 360,
            Background = Palette.SurfacePopup,
            BorderBrush = Palette.CardStroke,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(12),
            Child = panel
        };
    }

    private Button CreateExtensionPanelLink(string glyph, string text, Action onClick)
    {
        var content = new Grid { ColumnSpacing = 12 };
        content.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(24) });
        content.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var icon = Fluent.Icon(glyph, 16, Palette.TextSecondary);
        icon.HorizontalAlignment = HorizontalAlignment.Center;
        content.Children.Add(icon);
        var label = Fluent.Text(text, 13, FontWeights.Normal, Palette.TextPrimary, ellipsis: true);
        Grid.SetColumn(label, 1);
        content.Children.Add(label);
        var button = new Button
        {
            Content = content,
            Background = _transparentBrush,
            BorderThickness = new Thickness(0),
            CornerRadius = new CornerRadius(0),
            Padding = new Thickness(14, 10, 14, 10),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            VerticalContentAlignment = VerticalAlignment.Center,
            MinHeight = 0
        };
        button.Click += (_, _) => onClick();
        return button;
    }

    private Grid CreateExtensionPanelRow(BrowserExtensionItem extension, ExtensionPinTarget target)
    {
        var row = new Grid { ColumnSpacing = 2, Margin = new Thickness(0, 1, 0, 1) };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(34) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(34) });

        var main = new Button
        {
            Background = _transparentBrush,
            BorderThickness = new Thickness(0),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(10, 7, 8, 7),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            VerticalContentAlignment = VerticalAlignment.Center,
            MinHeight = 0
        };
        var content = new Grid { ColumnSpacing = 12 };
        content.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(30) });
        content.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var icon = CreateExtensionButtonIcon(extension.IconPath, 30);
        icon.VerticalAlignment = VerticalAlignment.Center;
        content.Children.Add(icon);
        var labels = new StackPanel { Spacing = 1, VerticalAlignment = VerticalAlignment.Center };
        labels.Children.Add(Fluent.Text(extension.Name, 14, FontWeights.Normal, Palette.TextPrimary, ellipsis: true));
        var subtitle = !extension.IsEnabled
            ? "Disabled"
            : string.IsNullOrWhiteSpace(extension.AccessSummary) ? "Enabled" : extension.AccessSummary;
        labels.Children.Add(Fluent.Caption(subtitle, ellipsis: true));
        Grid.SetColumn(labels, 1);
        content.Children.Add(labels);
        main.Content = content;
        main.Click += (_, _) =>
        {
            FrameworkElement? anchor = _extensionsPlacement;
            anchor ??= target == ExtensionPinTarget.Toolbar ? _extensionsToolbarButton : _extensionsRailButton;
            CloseExtensionsPanel();
            if (anchor is not null)
                OpenExtensionPopup(extension.Id, anchor);
        };
        Grid.SetColumn(main, 0);
        row.Children.Add(main);

        var pinned = IsExtensionPinned(extension.Id, target);
        var targetName = target == ExtensionPinTarget.Toolbar ? "toolbar" : "sidebar";
        var pinButton = Fluent.IconButton(
            "\uE718",
            pinned ? $"Unpin from {targetName}" : $"Pin to {targetName}",
            async (_, _) => await ToggleExtensionPinnedAsync(extension.Id, target),
            15, 32, 32, 6,
            pinned ? Palette.AccentSubtle : null,
            pinned ? Palette.AccentText : Palette.TextSecondary);
        Grid.SetColumn(pinButton, 1);
        row.Children.Add(pinButton);

        Button? moreButton = null;
        moreButton = Fluent.IconButton("\uE712", "More options", (_, _) =>
        {
            if (moreButton is not null)
                ShowExtensionRowMenu(extension, moreButton);
        }, 14, 32, 32, 6, null, Palette.TextSecondary);
        Grid.SetColumn(moreButton, 2);
        row.Children.Add(moreButton);
        return row;
    }

    private void ShowExtensionRowMenu(BrowserExtensionItem extension, FrameworkElement placement)
    {
        var menu = new MenuFlyout();
        var settings = new MenuFlyoutItem
        {
            Text = "Extension settings",
            Icon = Fluent.Icon("\uE713", 14, Palette.TextPrimary),
            IsEnabled = extension.IsEnabled
        };
        settings.Click += (_, _) =>
        {
            CloseExtensionsPanel();
            OpenExtensionSettingsInTab(extension);
        };
        menu.Items.Add(settings);
        var openTab = new MenuFlyoutItem
        {
            Text = "Open in a tab",
            Icon = Fluent.Icon("\uE8A7", 14, Palette.TextPrimary),
            IsEnabled = extension.IsEnabled
        };
        openTab.Click += (_, _) =>
        {
            CloseExtensionsPanel();
            OpenExtensionInTab(extension.Id);
        };
        menu.Items.Add(openTab);
        menu.ShowAt(placement);
    }

    private bool IsExtensionPinned(string extensionId, ExtensionPinTarget target)
    {
        var list = target == ExtensionPinTarget.Toolbar
            ? _services.Settings.Current.PinnedToolbarExtensions
            : _services.Settings.Current.PinnedSidebarExtensions;
        return list.Any(id => id.Equals(extensionId, StringComparison.OrdinalIgnoreCase));
    }

    private async Task ToggleExtensionPinnedAsync(string extensionId, ExtensionPinTarget target)
    {
        try
        {
            var updated = SettingsStore.Clone(_services.Settings.Current);
            var list = target == ExtensionPinTarget.Toolbar
                ? updated.PinnedToolbarExtensions
                : updated.PinnedSidebarExtensions;
            var index = list.FindIndex(id => id.Equals(extensionId, StringComparison.OrdinalIgnoreCase));
            if (index >= 0)
            {
                list.RemoveAt(index);
            }
            else
            {
                if (list.Count >= BrowserSettings.MaxPinnedExtensions)
                {
                    ShowNotice($"You can pin up to {BrowserSettings.MaxPinnedExtensions} extensions to the {target.ToString().ToLowerInvariant()}.", NoticeKind.Warning);
                    return;
                }
                list.Add(extensionId.ToLowerInvariant());
            }
            await _services.Settings.SaveAsync(updated);
            OnSettingsChanged();
            _extensionsPlacement = target == ExtensionPinTarget.Toolbar
                ? (_extensionsToolbarButton ?? _extensionsRailButton)
                : (_extensionsRailButton ?? _extensionsToolbarButton);
            if (_extensionsPopup is { IsOpen: true })
            {
                RenderExtensionsPanel();
                PositionExtensionsPopup();
            }
        }
        catch (Exception ex)
        {
            ShowNotice("Could not update pinned extensions: " + ex.Message, NoticeKind.Error);
        }
    }

    private void OpenExtensionSettingsInTab(BrowserExtensionItem extension)
    {
        if (!extension.IsEnabled)
        {
            ShowNotice($"{extension.Name} is disabled. Enable it to open its settings.", NoticeKind.Informational);
            return;
        }
        var folder = ExtensionManifest.FindInstalledFolder(
            _services.Paths.ExtensionsFolder,
            extension.Id,
            _services.ExtensionFolders.GetFolder(extension.Id));
        var pages = folder is null ? ExtensionManifest.ExtensionPages.Empty : ExtensionManifest.ReadPages(folder);
        var page = !string.IsNullOrWhiteSpace(pages.OptionsPage) ? pages.OptionsPage : pages.PopupPage;
        if (string.IsNullOrWhiteSpace(page) || !ExtensionStoreLinks.IsValidExtensionId(extension.Id))
        {
            ShowNotice($"{extension.Name} has no settings page.", NoticeKind.Informational);
            return;
        }
        OpenNewTab($"chrome-extension://{extension.Id.Trim().ToLowerInvariant()}/{page}", background: false);
    }

    /// <summary>Opens the extension popup or options page in a normal tab.</summary>
    private void OpenExtensionInTab(string extensionId)
    {
        var info = FindKnownExtension(extensionId);
        if (info is not null && !info.IsEnabled)
        {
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
            ShowNotice($"{GetExtensionDisplayName(extensionId)} has no popup page.", NoticeKind.Informational);
            return;
        }
        OpenNewTab(url, background: false);
    }

    /// <summary>Opens an extension popup page in a small window below the anchor button.</summary>
    private void OpenExtensionPopup(string extensionId, FrameworkElement anchor)
    {
        var info = FindKnownExtension(extensionId);
        if (info is not null && !info.IsEnabled)
        {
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
            ShowNotice($"{GetExtensionDisplayName(extensionId)} has no popup page.", NoticeKind.Informational);
            return;
        }

        if (_extensionPopupWindow is not null && ReferenceEquals(_extensionPopupAnchor, anchor))
        {
            CloseExtensionPopup();
            _extensionPopupToggleAnchor = null;
            return;
        }
        if (IsRecentPopupToggle(anchor, _extensionPopupToggleAnchor, _extensionPopupToggleAt))
        {
            _extensionPopupToggleAnchor = null;
            return;
        }
        _extensionPopupToggleAnchor = null;
        CloseExtensionPopup();
        try
        {
            var scale = _root.XamlRoot?.RasterizationScale ?? 1.0;
            var anchorRect = GetPopupAnchorScreenRect(anchor);
            var popup = new ExtensionPopupWindow(_services, extensionId, url, anchorRect, scale, _root.ActualTheme,
                link => OpenNewTab(link, background: false));
            _extensionPopupWindow = popup;
            _extensionPopupAnchor = anchor;
            popup.Closed += (_, _) =>
            {
                if (ReferenceEquals(_extensionPopupWindow, popup))
                {
                    _extensionPopupWindow = null;
                    if (ReferenceEquals(_extensionPopupAnchor, anchor))
                    {
                        _extensionPopupAnchor = null;
                        if (IsCursorOverScreenRect(anchorRect))
                        {
                            _extensionPopupToggleAnchor = anchor;
                            _extensionPopupToggleAt = DateTimeOffset.UtcNow;
                        }
                    }
                }
            };
            popup.Activate();
            _ = popup.InitializeAsync();
        }
        catch (Exception ex)
        {
            ShowNotice("Could not open the extension popup: " + ex.Message, NoticeKind.Error);
        }
    }

    private void CloseExtensionPopup()
    {
        var popup = _extensionPopupWindow;
        _extensionPopupWindow = null;
        _extensionPopupAnchor = null;
        if (popup is not null)
        {
            try { popup.Close(); } catch { }
        }
    }

    private static bool IsCursorOverScreenRect(RectInt32 rect)
    {
        if (!GetCursorPos(out var cursor))
            return false;
        return cursor.X >= rect.X && cursor.X < rect.X + rect.Width &&
               cursor.Y >= rect.Y && cursor.Y < rect.Y + rect.Height;
    }

    private static bool IsRecentPopupToggle(
        FrameworkElement anchor,
        FrameworkElement? toggleAnchor,
        DateTimeOffset toggleAt)
    {
        if (!ReferenceEquals(anchor, toggleAnchor))
            return false;
        var elapsed = DateTimeOffset.UtcNow - toggleAt;
        return elapsed >= TimeSpan.Zero && elapsed < PopupToggleWindow;
    }

    /// <summary>Opens or re-focuses the downloads window when a download starts.</summary>
    private void ShowDownloadsPopupForDownload()
    {
        if (_isClosing || _root.XamlRoot is null)
            return;
        if (_downloadsPopupWindow is not null)
        {
            _downloadsPopupWindow.PlayEntranceAnimation();
            return;
        }
        FrameworkElement? anchor = null;
        foreach (var candidate in new FrameworkElement?[] { _downloadsToolbarButton, _downloadsRailButton, _menuButton })
        {
            if (candidate is not null && candidate.ActualWidth > 0 && candidate.ActualHeight > 0)
            {
                anchor = candidate;
                break;
            }
        }
        anchor ??= _downloadsToolbarButton ?? _downloadsRailButton ?? _menuButton;
        if (anchor is null)
            return;
        OpenDownloadsPopup(anchor, toggle: false);
    }

    /// <summary>Opens the recent downloads window below the pinned button.</summary>
    private void OpenDownloadsPopup(FrameworkElement anchor, bool toggle = true)
    {
        if (_isClosing || _root.XamlRoot is null)
            return;
        if (toggle && _downloadsPopupWindow is not null && ReferenceEquals(_downloadsPopupAnchor, anchor))
        {
            CloseDownloadsPopup();
            _downloadsPopupToggleAnchor = null;
            return;
        }
        if (toggle && IsRecentPopupToggle(anchor, _downloadsPopupToggleAnchor, _downloadsPopupToggleAt))
        {
            _downloadsPopupToggleAnchor = null;
            return;
        }
        if (toggle)
            _downloadsPopupToggleAnchor = null;
        CloseDownloadsPopup();
        try
        {
            var scale = _root.XamlRoot?.RasterizationScale ?? 1.0;
            var anchorRect = GetPopupAnchorScreenRect(anchor);
            var popup = new DownloadsPopupWindow(
                _services,
                anchorRect,
                scale,
                _root.ActualTheme,
                () => OpenHub(HubSection.Downloads),
                (message, kind) => ShowNotice(message, kind));
            _downloadsPopupWindow = popup;
            _downloadsPopupAnchor = anchor;
            popup.Closed += (_, _) =>
            {
                if (ReferenceEquals(_downloadsPopupWindow, popup))
                {
                    _downloadsPopupWindow = null;
                    if (ReferenceEquals(_downloadsPopupAnchor, anchor))
                    {
                        _downloadsPopupAnchor = null;
                        if (IsCursorOverScreenRect(anchorRect))
                        {
                            _downloadsPopupToggleAnchor = anchor;
                            _downloadsPopupToggleAt = DateTimeOffset.UtcNow;
                        }
                    }
                }
            };
            popup.Activate();
            popup.PlayEntranceAnimation();
        }
        catch (Exception ex)
        {
            ShowNotice("Could not open the downloads window: " + ex.Message, NoticeKind.Error);
        }
    }

    private void CloseDownloadsPopup()
    {
        var popup = _downloadsPopupWindow;
        _downloadsPopupWindow = null;
        _downloadsPopupAnchor = null;
        if (popup is not null)
        {
            try { popup.Close(); } catch { }
        }
    }

    /// <summary>Opens the recent history window below the pinned button.</summary>
    private void OpenHistoryPopup(FrameworkElement anchor)
    {
        if (_isClosing || _root.XamlRoot is null)
            return;
        if (_historyPopupWindow is not null && ReferenceEquals(_historyPopupAnchor, anchor))
        {
            CloseHistoryPopup();
            _historyPopupToggleAnchor = null;
            return;
        }
        if (IsRecentPopupToggle(anchor, _historyPopupToggleAnchor, _historyPopupToggleAt))
        {
            _historyPopupToggleAnchor = null;
            return;
        }
        _historyPopupToggleAnchor = null;
        CloseHistoryPopup();
        try
        {
            var scale = _root.XamlRoot?.RasterizationScale ?? 1.0;
            var anchorRect = GetPopupAnchorScreenRect(anchor);
            var popup = new HistoryPopupWindow(
                _services,
                anchorRect,
                scale,
                _root.ActualTheme,
                () => OpenHub(HubSection.History),
                url => NavigateInActiveTab(url));
            _historyPopupWindow = popup;
            _historyPopupAnchor = anchor;
            popup.Closed += (_, _) =>
            {
                if (ReferenceEquals(_historyPopupWindow, popup))
                {
                    _historyPopupWindow = null;
                    if (ReferenceEquals(_historyPopupAnchor, anchor))
                    {
                        _historyPopupAnchor = null;
                        if (IsCursorOverScreenRect(anchorRect))
                        {
                            _historyPopupToggleAnchor = anchor;
                            _historyPopupToggleAt = DateTimeOffset.UtcNow;
                        }
                    }
                }
            };
            popup.Activate();
        }
        catch (Exception ex)
        {
            ShowNotice("Could not open the history window: " + ex.Message, NoticeKind.Error);
        }
    }

    private void CloseHistoryPopup()
    {
        var popup = _historyPopupWindow;
        _historyPopupWindow = null;
        _historyPopupAnchor = null;
        if (popup is not null)
        {
            try { popup.Close(); } catch { }
        }
    }

    private RectInt32 GetPopupAnchorScreenRect(FrameworkElement element)
    {
        var scale = _root.XamlRoot?.RasterizationScale ?? 1.0;
        var bounds = element.TransformToVisual(_root).TransformBounds(
            new Rect(0, 0, element.ActualWidth, element.ActualHeight));
        var origin = default(ScreenPoint);
        if (!ClientToScreen(GetWindowHandle(), ref origin))
            return new RectInt32(0, 0, 1, 1);
        return new RectInt32(
            origin.X + (int)Math.Round(bounds.X * scale),
            origin.Y + (int)Math.Round(bounds.Y * scale),
            Math.Max(1, (int)Math.Round(element.ActualWidth * scale)),
            Math.Max(1, (int)Math.Round(element.ActualHeight * scale)));
    }

    /// <summary>Loads the extension list and updates pinned buttons and the panel.</summary>
    private async Task RefreshPinnedExtensionInfoAsync()
    {
        if (_loadingExtensionChrome)
            return;
        _loadingExtensionChrome = true;
        try
        {
            var loaded = await GetExtensionsAsync();
            var changed = !ExtensionsMatch(loaded, _knownExtensions);
            _knownExtensions = loaded;
            if (changed && !_isClosing && _toolbarItemsPanel is not null && _rail is not null)
            {
                RebuildToolbarItems();
                RebuildSidebar();
                UpdateRailState();
                if (_extensionsPopup is { IsOpen: true })
                {
                    _extensionsPlacement = _extensionsTarget == ExtensionPinTarget.Toolbar
                        ? (_extensionsToolbarButton ?? _extensionsRailButton)
                        : (_extensionsRailButton ?? _extensionsToolbarButton);
                    RenderExtensionsPanel();
                    PositionExtensionsPopup();
                }
            }
        }
        catch
        {
            // Keep the last known list when the extension list is unavailable.
        }
        finally
        {
            _loadingExtensionChrome = false;
        }
    }

    private static bool ExtensionsMatch(IReadOnlyList<BrowserExtensionItem> a, IReadOnlyList<BrowserExtensionItem> b)
    {
        if (a.Count != b.Count)
            return false;
        for (var i = 0; i < a.Count; i++)
        {
            if (!string.Equals(a[i].Id, b[i].Id, StringComparison.OrdinalIgnoreCase) ||
                !string.Equals(a[i].Name, b[i].Name, StringComparison.Ordinal) ||
                a[i].IsEnabled != b[i].IsEnabled ||
                !string.Equals(a[i].IconPath, b[i].IconPath, StringComparison.OrdinalIgnoreCase) ||
                !string.Equals(a[i].AccessSummary, b[i].AccessSummary, StringComparison.Ordinal))
                return false;
        }
        return true;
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
                HorizontalAlignment = HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Center
            };
            var sidebarCheck = new CheckBox
            {
                Content = "Sidebar",
                IsChecked = Has(current.SidebarItems, meta.Id),
                MinWidth = 0,
                HorizontalAlignment = HorizontalAlignment.Left,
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
