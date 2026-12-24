using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using PBrowser.Core.Services;
using PBrowser.Dialogs;
using PBrowser.Ui;

namespace PBrowser.Views.Pages;

/// <summary>
/// Manages Chromium extensions through the WebView2 profile API: installs from
/// the Chrome Web Store or Microsoft Edge Add-ons, or from an unpacked folder.
/// </summary>
public sealed class ExtensionsPage : UserControl
{
    private readonly HubContext _context;
    private readonly StackPanel _listPanel = new() { Spacing = 6 };
    private readonly TextBlock _countText = Fluent.Caption("");
    private readonly Button _loadButton;
    private readonly Border _storeCard;
    private readonly ComboBox _storeCombo;
    private readonly TextBox _storeInput;
    private readonly Button _storeButton;
    private readonly TextBlock _storeStatus;
    private int _loadRequest;
    private bool _settingStoreFromLink;
    private bool _installingStore;
    private bool _hasLoaded;
    private string? _listSignature;

    public ExtensionsPage(HubContext context)
    {
        _context = context;
        _loadButton = Fluent.PrimaryButton("Load unpacked extension", async (_, _) => await LoadExtensionAsync(), glyph: "\uE710");

        _storeCombo = Fluent.ComboBox(new[] { "Chrome Web Store", "Microsoft Edge Add-ons" }, "Chrome Web Store", 200);
        _storeCombo.VerticalAlignment = VerticalAlignment.Center;
        _storeCombo.SelectionChanged += (_, _) =>
        {
            if (!_settingStoreFromLink)
                ShowStoreStatus("", Palette.TextSecondary);
        };

        _storeInput = Fluent.TextBox("Store link or extension ID");
        _storeInput.VerticalAlignment = VerticalAlignment.Center;
        _storeInput.TextChanged += (_, _) => SyncStoreFromInput();
        _storeInput.KeyDown += async (_, e) =>
        {
            if (e.Key == Windows.System.VirtualKey.Enter)
            {
                e.Handled = true;
                await InstallFromStoreAsync();
            }
        };

        _storeButton = Fluent.PrimaryButton("Install", async (_, _) => await InstallFromStoreAsync(), glyph: "\uE896");
        _storeButton.VerticalAlignment = VerticalAlignment.Center;

        _storeStatus = Fluent.Caption("", wrap: true);
        _storeStatus.Visibility = Visibility.Collapsed;

        _storeCard = BuildStoreCard();
        Content = Build();
        Refresh();
    }

    private UIElement Build()
    {
        var root = new Grid();
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        var toolbar = new Grid { ColumnSpacing = 8, Margin = new Thickness(32, 0, 32, 12), MaxWidth = 1040, HorizontalAlignment = HorizontalAlignment.Stretch };
        toolbar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        toolbar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        toolbar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        toolbar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        _loadButton.VerticalAlignment = VerticalAlignment.Center;
        toolbar.Children.Add(_loadButton);

        var refresh = Fluent.SecondaryButton("Refresh", (_, _) => Refresh(), glyph: "\uE72C");
        refresh.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(refresh, 1);
        toolbar.Children.Add(refresh);

        _countText.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(_countText, 3);
        toolbar.Children.Add(_countText);

        Grid.SetRow(toolbar, 0);
        root.Children.Add(toolbar);

        var scroll = new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            VerticalScrollMode = ScrollMode.Auto
        };
        _listPanel.Margin = new Thickness(32, 0, 32, 32);
        _listPanel.MaxWidth = 1040;
        _listPanel.HorizontalAlignment = HorizontalAlignment.Stretch;
        scroll.Content = _listPanel;
        Grid.SetRow(scroll, 1);
        root.Children.Add(scroll);
        return root;
    }

    private Border BuildStoreCard()
    {
        var panel = new StackPanel { Spacing = 10 };

        var headerRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10 };
        headerRow.Children.Add(Fluent.Icon("\uE719", 17, Palette.AccentText));
        headerRow.Children.Add(Fluent.Strong("Install from a store", 14, Palette.TextPrimary));
        panel.Children.Add(headerRow);

        panel.Children.Add(Fluent.Text(
            "Paste a Chrome Web Store or Microsoft Edge Add-ons link, or the extension's 32-letter ID. PBrowser downloads the extension package from the official store update service, extracts it into the PBrowser data folder, and loads it in the WebView2 engine.",
            12, null, Palette.TextSecondary, wrap: true));

        var row = new Grid { ColumnSpacing = 8 };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        Grid.SetColumn(_storeCombo, 0);
        row.Children.Add(_storeCombo);
        Grid.SetColumn(_storeInput, 1);
        row.Children.Add(_storeInput);
        Grid.SetColumn(_storeButton, 2);
        row.Children.Add(_storeButton);
        panel.Children.Add(row);
        panel.Children.Add(_storeStatus);

        return Fluent.Card(panel, padding: 14);
    }

    public void Refresh()
    {
        _ = LoadAsync();
    }

    private void OpenExtensionSettings(BrowserExtensionItem extension)
    {
        try
        {
            if (!extension.IsEnabled)
            {
                _context.Notify($"{extension.Name} is disabled. Enable it to open its settings.", NoticeKind.Informational);
                return;
            }
            var folder = ExtensionManifest.FindInstalledFolder(
                _context.Services.Paths.ExtensionsFolder,
                extension.Id,
                _context.Services.ExtensionFolders.GetFolder(extension.Id));
            var pages = folder is null ? ExtensionManifest.ExtensionPages.Empty : ExtensionManifest.ReadPages(folder);
            var page = !string.IsNullOrWhiteSpace(pages.OptionsPage)
                ? pages.OptionsPage
                : pages.PopupPage;
            if (string.IsNullOrWhiteSpace(page) || !ExtensionStoreLinks.IsValidExtensionId(extension.Id))
            {
                _context.Notify($"{extension.Name} has no settings page.", NoticeKind.Informational);
                return;
            }
            var url = $"chrome-extension://{extension.Id.Trim().ToLowerInvariant()}/{page}";
            _context.OpenNewTab(url);
        }
        catch (Exception ex)
        {
            _context.Notify("Could not open extension settings: " + ex.Message, NoticeKind.Error);
        }
    }

    private async Task LoadAsync()
    {
        var request = ++_loadRequest;
        if (!_hasLoaded)
            _countText.Text = "Loading…";
        try
        {
            var extensions = await _context.GetExtensionsAsync();
            if (request != _loadRequest)
                return;

            var signature = string.Join("\u001e",
                extensions.Select(e => e.Id + "\u001f" + e.Name + "\u001f" + e.IsEnabled + "\u001f" + e.IconPath + "\u001f" + e.AccessSummary));
            if (_hasLoaded && string.Equals(signature, _listSignature, StringComparison.Ordinal))
                return;
            _hasLoaded = true;
            _listSignature = signature;
            var countText = extensions.Count == 0 ? "" : $"{extensions.Count} extension{(extensions.Count == 1 ? "" : "s")}";
            if (_countText.Text != countText)
                _countText.Text = countText;
            _listPanel.Children.Clear();
            _listPanel.Children.Add(_storeCard);
            _listPanel.Children.Add(BuildInfoBanner());

            if (extensions.Count == 0)
            {
                var load = Fluent.PrimaryButton("Load unpacked extension", async (_, _) => await LoadExtensionAsync(), glyph: "\uE710");
                _listPanel.Children.Add(Fluent.EmptyState(
                    "\uEA86",
                    "No extensions loaded",
                    "Install an extension from the Chrome Web Store or Microsoft Edge Add-ons with the store box above, or load an unpacked extension folder that contains a manifest.json file. The PBrowser source tree includes a SampleExtension folder under extensions.",
                    load));
                return;
            }

            foreach (var extension in extensions)
                _listPanel.Children.Add(CreateRow(extension));
        }
        catch (Exception ex)
        {
            if (request != _loadRequest)
                return;
            _hasLoaded = false;
            _listSignature = null;
            _countText.Text = "";
            _listPanel.Children.Clear();
            _listPanel.Children.Add(_storeCard);
            _listPanel.Children.Add(BuildInfoBanner());
            _listPanel.Children.Add(Fluent.EmptyState(
                "\uE783",
                "Extensions are not available",
                "PBrowser could not read the extension list from the WebView2 engine. Update the WebView2 Runtime and try again. Details: " + ex.Message));
        }
    }

    private static Border BuildInfoBanner()
    {
        var grid = new Grid { ColumnSpacing = 10 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var icon = Fluent.Icon("\uE946", 16, Palette.AccentText);
        icon.VerticalAlignment = VerticalAlignment.Top;
        icon.Margin = new Thickness(0, 2, 0, 0);
        grid.Children.Add(icon);

        var text = Fluent.Text(
            "Extensions run through the Chromium-based WebView2 engine and are installed in the active profile. Use the Extensions button on the toolbar or sidebar to open an extension's popup in a small window below the button, or pin an extension to the toolbar or sidebar. Use the gear button on an extension to open its settings in a new tab. Extensions that need a Chrome or Edge sign-in may not work.",
            12, null, Palette.TextSecondary, wrap: true);
        Grid.SetColumn(text, 1);
        grid.Children.Add(text);

        return Fluent.Card(grid, padding: 12, background: Palette.AccentSubtle, border: Palette.CardStroke);
    }

    private static Grid CreateExtensionIcon(string iconPath)
    {
        var host = new Grid { Width = 36, Height = 36, VerticalAlignment = VerticalAlignment.Center };
        var fallback = new Border
        {
            Width = 36,
            Height = 36,
            CornerRadius = new CornerRadius(8),
            Background = Palette.AccentSubtle,
            Visibility = Visibility.Collapsed,
            Child = Fluent.Icon("\uEA86", 17, Palette.AccentText)
        };
        host.Children.Add(fallback);

        if (!string.IsNullOrWhiteSpace(iconPath))
        {
            try
            {
                if (File.Exists(iconPath))
                {
                    var bitmap = new BitmapImage { DecodePixelWidth = 64 };
                    bitmap.UriSource = new Uri(Path.GetFullPath(iconPath));
                    var image = new Image
                    {
                        Width = 32,
                        Height = 32,
                        Stretch = Stretch.Uniform,
                        HorizontalAlignment = HorizontalAlignment.Center,
                        VerticalAlignment = VerticalAlignment.Center,
                        Source = bitmap
                    };
                    image.ImageFailed += (_, _) =>
                    {
                        image.Visibility = Visibility.Collapsed;
                        fallback.Visibility = Visibility.Visible;
                    };
                    host.Children.Add(image);
                    return host;
                }
            }
            catch
            {
                // Use the puzzle piece tile when the icon file cannot be read.
            }
        }

        fallback.Visibility = Visibility.Visible;
        return host;
    }

    private Border CreateRow(BrowserExtensionItem extension)
    {
        var grid = new Grid { ColumnSpacing = 10 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var icon = CreateExtensionIcon(extension.IconPath);
        Grid.SetColumn(icon, 0);
        grid.Children.Add(icon);

        var text = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
        text.Children.Add(Fluent.Text(extension.Name, 14, FontWeights.SemiBold, Palette.TextPrimary, ellipsis: true));
        text.Children.Add(Fluent.Caption("ID: " + extension.Id, ellipsis: true));
        text.Children.Add(Fluent.Caption(extension.IsEnabled
            ? "Enabled • content scripts run on matching pages after a reload"
            : "Disabled • the extension is not running"));
        Grid.SetColumn(text, 1);
        grid.Children.Add(text);

        var controls = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, VerticalAlignment = VerticalAlignment.Center };

        var toggle = new ToggleSwitch
        {
            IsOn = extension.IsEnabled,
            OnContent = "",
            OffContent = "",
            MinWidth = 0,
            VerticalAlignment = VerticalAlignment.Center
        };
        ToolTipService.SetToolTip(toggle, extension.IsEnabled ? "Disable extension" : "Enable extension");
        toggle.Toggled += async (_, _) =>
        {
            try
            {
                await _context.SetExtensionEnabledAsync(extension.Id, toggle.IsOn);
                _context.Notify(toggle.IsOn ? $"{extension.Name} enabled" : $"{extension.Name} disabled", NoticeKind.Success);
            }
            catch (Exception ex)
            {
                _context.Notify("Could not change extension state: " + ex.Message, NoticeKind.Error);
            }
            Refresh();
        };
        controls.Children.Add(toggle);

        var settingsButton = Fluent.IconButton("\uE713", "Extension settings", (_, _) => OpenExtensionSettings(extension), 14, 32, 32);
        controls.Children.Add(settingsButton);

        var remove = Fluent.IconButton("\uE74D", "Remove extension", async (_, _) =>
        {
            var xamlRoot = _context.GetXamlRoot();
            if (xamlRoot is null)
                return;
            var confirmed = await VaultDialogs.ConfirmAsync(
                xamlRoot,
                "Remove extension?",
                $"{extension.Name} will be removed from PBrowser. The extension folder on disk is not deleted.",
                "Remove extension");
            if (!confirmed)
                return;
            try
            {
                await _context.RemoveExtensionAsync(extension.Id);
                _context.Notify($"{extension.Name} removed", NoticeKind.Informational);
            }
            catch (Exception ex)
            {
                _context.Notify("Could not remove extension: " + ex.Message, NoticeKind.Error);
            }
            Refresh();
        }, 14, 32, 32);
        controls.Children.Add(remove);

        Grid.SetColumn(controls, 2);
        grid.Children.Add(controls);
        return Fluent.Card(grid, padding: 10);
    }

    // ------------------------------------------------------------------
    // Store install
    // ------------------------------------------------------------------

    private void SyncStoreFromInput()
    {
        // A pasted store link selects its store in the list.
        var text = _storeInput.Text.Trim();
        if (text.Length == 0 || (!text.Contains("://", StringComparison.Ordinal) && !text.Contains('/')))
            return;
        if (!ExtensionStoreLinks.TryParse(text, ExtensionStore.ChromeWebStore, out var link) || link is null)
            return;
        var index = link.Store == ExtensionStore.EdgeAddons ? 1 : 0;
        if (_storeCombo.SelectedIndex == index)
            return;
        _settingStoreFromLink = true;
        try
        {
            _storeCombo.SelectedIndex = index;
        }
        finally
        {
            _settingStoreFromLink = false;
        }
    }

    private void ShowStoreStatus(string message, Brush foreground)
    {
        _storeStatus.Text = message;
        _storeStatus.Foreground = foreground;
        _storeStatus.Visibility = string.IsNullOrEmpty(message) ? Visibility.Collapsed : Visibility.Visible;
    }

    private async Task InstallFromStoreAsync()
    {
        if (_installingStore)
            return;

        var store = _storeCombo.SelectedIndex == 1 ? ExtensionStore.EdgeAddons : ExtensionStore.ChromeWebStore;
        var input = _storeInput.Text.Trim();
        if (input.Length == 0)
        {
            ShowStoreStatus("Paste a store link or a 32-letter extension ID.", Palette.Danger);
            return;
        }
        if (!ExtensionStoreLinks.TryParse(input, store, out var link) || link is null)
        {
            ShowStoreStatus("That is not a Chrome Web Store or Microsoft Edge Add-ons link, or a valid extension ID.", Palette.Danger);
            return;
        }

        _installingStore = true;
        _storeButton.IsEnabled = false;
        _loadButton.IsEnabled = false;
        ShowStoreStatus($"Downloading from {link.StoreName}…", Palette.TextSecondary);
        try
        {
            // Progress is reported on the UI thread by Progress<T>. The store
            // installer retries a dropped or stalled download by itself.
            var progress = new Progress<ExtensionDownloadProgress>(value =>
            {
                if (!_installingStore)
                    return;
                var received = Fluent.FormatBytes(value.BytesReceived);
                var text = value.TotalBytes > 0
                    ? $"Downloading from {link.StoreName}… {received} of {Fluent.FormatBytes(value.TotalBytes)} ({value.BytesReceived * 100 / value.TotalBytes}%)"
                    : $"Downloading from {link.StoreName}… {received}";
                ShowStoreStatus(text, Palette.TextSecondary);
            });
            var result = await _context.InstallStoreExtensionAsync(link, progress);
            _storeInput.Text = "";
            ShowStoreStatus("", Palette.TextSecondary);
            var name = string.IsNullOrWhiteSpace(result.Name) ? result.ExtensionId : result.Name;
            var version = string.IsNullOrWhiteSpace(result.Version) ? "" : " " + result.Version;
            _context.Notify($"Installed {name}{version} from {ExtensionStoreLinks.GetStoreName(result.Store)}. Reload open pages to apply its content scripts.", NoticeKind.Success);
        }
        catch (Exception ex)
        {
            ShowStoreStatus(ex.Message, Palette.Danger);
            _context.Notify("Could not install the extension from the store: " + ex.Message, NoticeKind.Error);
        }
        finally
        {
            _installingStore = false;
            _storeButton.IsEnabled = true;
            _loadButton.IsEnabled = true;
            Refresh();
        }
    }

    private async Task LoadExtensionAsync()
    {
        try
        {
            var folder = await _context.PickExtensionFolderAsync();
            if (string.IsNullOrWhiteSpace(folder))
                return;

            if (!File.Exists(Path.Combine(folder, "manifest.json")))
            {
                _context.Notify("That folder does not contain a manifest.json file. Choose the top-level folder of an unpacked extension.", NoticeKind.Warning);
                return;
            }

            _loadButton.IsEnabled = false;
            await _context.InstallExtensionAsync(folder);
            _context.Notify("Extension installed. Reload open pages to apply its content scripts.", NoticeKind.Success);
        }
        catch (Exception ex)
        {
            _context.Notify("Could not install extension: " + ex.Message, NoticeKind.Error);
        }
        finally
        {
            _loadButton.IsEnabled = true;
            Refresh();
        }
    }
}
