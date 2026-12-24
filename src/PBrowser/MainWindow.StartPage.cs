using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using PBrowser.Core.Models;
using PBrowser.Core.Services;
using PBrowser.Ui;
using PBrowser.Views;
using Windows.Storage.Pickers;

namespace PBrowser;

// New tab page customization dialog: which sections show, the weather city, and
// an optional wallpaper. Without a wallpaper the page stays on Mica.
public sealed partial class MainWindow
{
    private async Task ShowNewTabCustomizeDialogAsync()
    {
        var xamlRoot = _root.XamlRoot;
        if (xamlRoot is null)
            return;
        var current = _services.Settings.Current;

        // Sections.
        var quickCheck = new CheckBox { Content = "Quick links", IsChecked = current.NewTabShowQuickLinks, MinWidth = 0, VerticalAlignment = VerticalAlignment.Center };
        var recentCheck = new CheckBox { Content = "Recent history", IsChecked = current.NewTabShowRecent, MinWidth = 0, VerticalAlignment = VerticalAlignment.Center };
        var weatherCheck = new CheckBox { Content = "Weather", IsChecked = current.NewTabShowWeather, MinWidth = 0, VerticalAlignment = VerticalAlignment.Center };
        var newsCheck = new CheckBox { Content = "News", IsChecked = current.NewTabShowNews, MinWidth = 0, VerticalAlignment = VerticalAlignment.Center };
        var checks = new StackPanel { Spacing = 2 };
        checks.Children.Add(quickCheck);
        checks.Children.Add(recentCheck);
        checks.Children.Add(weatherCheck);
        checks.Children.Add(newsCheck);

        // Quick links: layout choice and a custom link list.
        const string layoutOneRow = "1 row of 4";
        const string layoutTwoRows = "2 rows of 8";
        var layoutCombo = Fluent.ComboBox(
            new[] { layoutOneRow, layoutTwoRows },
            current.NewTabQuickLinksLayout == BrowserSettings.QuickLinksOneRow ? layoutOneRow : layoutTwoRows,
            180);

        var customLinks = (current.NewTabQuickLinks ?? new List<QuickLink>())
            .Where(l => l is not null)
            .Select(l => l.Clone())
            .ToList();
        var linksPanel = new StackPanel { Spacing = 2 };
        var linksError = new TextBlock
        {
            Foreground = Palette.Danger,
            FontSize = 12,
            TextWrapping = TextWrapping.Wrap,
            Visibility = Visibility.Collapsed
        };

        void RenderLinks()
        {
            linksPanel.Children.Clear();
            if (customLinks.Count == 0)
            {
                linksPanel.Children.Add(Fluent.Caption("No custom links yet. PBrowser fills quick links from your bookmarks, history, and suggested sites.", wrap: true));
                return;
            }
            for (var index = 0; index < customLinks.Count; index++)
            {
                var entry = customLinks[index];
                var row = new Grid { ColumnSpacing = 6, Padding = new Thickness(0, 2, 0, 2) };
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                var icon = new FaviconView(24);
                icon.SetSite(entry.Title, entry.Url);
                icon.VerticalAlignment = VerticalAlignment.Center;
                Grid.SetColumn(icon, 0);
                row.Children.Add(icon);

                var text = new StackPanel { Spacing = 0, VerticalAlignment = VerticalAlignment.Center };
                text.Children.Add(Fluent.Strong(entry.Title, 13, ellipsis: true));
                text.Children.Add(Fluent.Caption(UrlHelper.GetDisplayHost(entry.Url), ellipsis: true));
                Grid.SetColumn(text, 1);
                row.Children.Add(text);

                var position = index;
                var up = Fluent.IconButton("\uE74A", "Move up", (_, _) =>
                {
                    if (position <= 0 || position >= customLinks.Count)
                        return;
                    (customLinks[position - 1], customLinks[position]) = (customLinks[position], customLinks[position - 1]);
                    RenderLinks();
                }, 11, 24, 24, 5, null, Palette.TextSecondary);
                up.IsEnabled = index > 0;
                Grid.SetColumn(up, 2);
                row.Children.Add(up);

                var down = Fluent.IconButton("\uE74B", "Move down", (_, _) =>
                {
                    if (position < 0 || position >= customLinks.Count - 1)
                        return;
                    (customLinks[position + 1], customLinks[position]) = (customLinks[position], customLinks[position + 1]);
                    RenderLinks();
                }, 11, 24, 24, 5, null, Palette.TextSecondary);
                down.IsEnabled = index < customLinks.Count - 1;
                Grid.SetColumn(down, 3);
                row.Children.Add(down);

                var remove = Fluent.IconButton("\uE74D", "Remove link", (_, _) =>
                {
                    customLinks.Remove(entry);
                    linksError.Visibility = Visibility.Collapsed;
                    RenderLinks();
                }, 11, 24, 24, 5, null, Palette.TextSecondary);
                Grid.SetColumn(remove, 4);
                row.Children.Add(remove);

                linksPanel.Children.Add(row);
            }
        }

        bool TryAddLink(string rawTitle, string rawUrl, out string error)
        {
            error = "";
            if (!UrlHelper.TryNormalizeSiteUrl(rawUrl, out var url))
            {
                error = "Enter a valid web address, for example https://example.com.";
                return false;
            }
            if (customLinks.Any(l => UrlHelper.NormalizeForCompare(l.Url) == UrlHelper.NormalizeForCompare(url)))
            {
                error = "That link is already in the quick links list.";
                return false;
            }
            if (customLinks.Count >= BrowserSettings.MaxQuickLinks)
            {
                error = $"You can add up to {BrowserSettings.MaxQuickLinks} quick links.";
                return false;
            }
            var title = rawTitle.Trim();
            if (title.Length == 0)
                title = UrlHelper.GetDisplayHost(url);
            if (title.Length > 80)
                title = title[..80];
            customLinks.Add(new QuickLink { Title = title, Url = url });
            return true;
        }

        void ShowLinksError(string error)
        {
            linksError.Text = error;
            linksError.Visibility = Visibility.Visible;
        }

        var linkNameBox = Fluent.TextBox("Name (optional)");
        var linkUrlBox = Fluent.TextBox("https://example.com");
        var addLinkButton = Fluent.SecondaryButton("Add", (_, _) =>
        {
            if (TryAddLink(linkNameBox.Text, linkUrlBox.Text, out var error))
            {
                linkNameBox.Text = "";
                linkUrlBox.Text = "";
                linksError.Visibility = Visibility.Collapsed;
                RenderLinks();
            }
            else
            {
                ShowLinksError(error);
            }
        }, glyph: "\uE710");
        addLinkButton.VerticalAlignment = VerticalAlignment.Center;

        var addLinkRow = new Grid { ColumnSpacing = 8 };
        addLinkRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        addLinkRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.3, GridUnitType.Star) });
        addLinkRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(linkNameBox, 0);
        addLinkRow.Children.Add(linkNameBox);
        Grid.SetColumn(linkUrlBox, 1);
        addLinkRow.Children.Add(linkUrlBox);
        Grid.SetColumn(addLinkButton, 2);
        addLinkRow.Children.Add(addLinkButton);

        var activeTab = _activeTab;
        var canAddCurrent = activeTab is { Kind: BrowserTabKind.Web } && UrlHelper.IsHttpUrl(activeTab.Url);
        var addCurrentButton = Fluent.SecondaryButton("Add current page", (_, _) =>
        {
            var tab = _activeTab;
            if (tab is not { Kind: BrowserTabKind.Web } || !UrlHelper.IsHttpUrl(tab.Url))
                return;
            var title = string.IsNullOrWhiteSpace(tab.Title) || tab.Title is "New tab" or "Loading…" ? "" : tab.Title;
            if (TryAddLink(title, tab.Url, out var error))
            {
                linksError.Visibility = Visibility.Collapsed;
                RenderLinks();
            }
            else
            {
                ShowLinksError(error);
            }
        }, glyph: "\uE718");
        addCurrentButton.IsEnabled = canAddCurrent;
        addCurrentButton.HorizontalAlignment = HorizontalAlignment.Left;

        RenderLinks();

        // Weather city.
        var cityBox = Fluent.TextBox("City, for example Berlin", current.NewTabWeatherCity ?? "");
        var weatherUnitCheck = new CheckBox { Content = "Show temperature in Fahrenheit", IsChecked = current.NewTabWeatherFahrenheit, MinWidth = 0, VerticalAlignment = VerticalAlignment.Center };
        var weatherHint = Fluent.Caption(
            current.NewTabWeatherLatitude is not null && current.NewTabWeatherLongitude is not null
                ? "Weather for " + (string.IsNullOrWhiteSpace(current.NewTabWeatherCity) ? "the saved place" : current.NewTabWeatherCity) + "."
                : "Enter a city to show weather. Weather data comes from Open-Meteo.",
            wrap: true);

        // Wallpaper.
        var wallpaperToggle = new ToggleSwitch
        {
            IsOn = current.NewTabWallpaperEnabled && !string.IsNullOrWhiteSpace(current.NewTabWallpaperPath),
            OnContent = "",
            OffContent = "",
            MinWidth = 0
        };
        var wallpaperPath = current.NewTabWallpaperPath ?? "";
        var wallpaperCaption = Fluent.Caption(
            string.IsNullOrWhiteSpace(wallpaperPath)
                ? "No image chosen. The page uses the window's Mica background."
                : "Image: " + System.IO.Path.GetFileName(wallpaperPath),
            wrap: true);
        var chooseImage = Fluent.SecondaryButton("Choose image…", async (_, _) =>
        {
            var picked = await PickWallpaperAsync();
            if (picked is null)
                return;
            wallpaperPath = picked;
            wallpaperCaption.Text = "Image: " + System.IO.Path.GetFileName(picked);
            wallpaperToggle.IsOn = true;
        }, glyph: "\uE8B9");
        var useMica = Fluent.SecondaryButton("Use Mica background", (_, _) => wallpaperToggle.IsOn = false, glyph: "\uE790");
        var wallpaperButtons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        wallpaperButtons.Children.Add(chooseImage);
        wallpaperButtons.Children.Add(useMica);

        var error = new TextBlock
        {
            Foreground = Palette.Danger,
            FontSize = 12,
            TextWrapping = TextWrapping.Wrap,
            Visibility = Visibility.Collapsed
        };

        var content = new StackPanel { Spacing = 14, Width = 440 };
        content.Children.Add(DialogSectionTitle("Sections"));
        content.Children.Add(Fluent.Caption("Turn a section off to remove it from the new tab page.", wrap: true));
        content.Children.Add(checks);
        content.Children.Add(DialogRow("Quick links layout", "Choose one row of 4 links or two rows of 8 links.", layoutCombo));
        content.Children.Add(Fluent.Divider());

        content.Children.Add(DialogSectionTitle("Quick links"));
        content.Children.Add(Fluent.Caption("Add up to 8 links, or leave the list empty to fill quick links from bookmarks and history. Use the arrows to change the order. With one row of 4, only the first 4 links show.", wrap: true));
        content.Children.Add(addCurrentButton);
        content.Children.Add(addLinkRow);
        content.Children.Add(linksError);
        content.Children.Add(linksPanel);
        content.Children.Add(Fluent.Divider());

        content.Children.Add(DialogSectionTitle("Weather"));
        content.Children.Add(cityBox);
        content.Children.Add(weatherHint);
        content.Children.Add(weatherUnitCheck);
        content.Children.Add(Fluent.Divider());

        content.Children.Add(DialogSectionTitle("News feeds"));
        content.Children.Add(Fluent.Caption("One RSS feed URL per line. Leave empty to use the default BBC News feed.", wrap: true));
        var newsFeedsBox = new TextBox
        {
            Text = string.Join("\n", current.NewTabNewsFeeds ?? new List<string>()),
            AcceptsReturn = true,
            TextWrapping = TextWrapping.Wrap,
            Height = 90,
            FontSize = 13,
            Background = Palette.InputFill,
            Foreground = Palette.TextPrimary,
            BorderBrush = Palette.CardStroke,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(10, 8, 10, 8)
        };
        content.Children.Add(newsFeedsBox);
        content.Children.Add(Fluent.Divider());

        content.Children.Add(DialogSectionTitle("Wallpaper"));
        content.Children.Add(Fluent.Caption("Off keeps the Mica background. On shows your image behind the page content.", wrap: true));
        content.Children.Add(DialogRow("Use a wallpaper", "The image is copied into the PBrowser data folder.", wallpaperToggle));
        content.Children.Add(wallpaperButtons);
        content.Children.Add(wallpaperCaption);
        content.Children.Add(error);

        var dialog = new ContentDialog
        {
            XamlRoot = xamlRoot,
            RequestedTheme = _root.RequestedTheme,
            Title = "Customize new tab page",
            Content = new ScrollViewer
            {
                Content = content,
                MaxHeight = 470,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
            },
            PrimaryButtonText = "Save",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Primary
        };

        dialog.PrimaryButtonClick += async (_, args) =>
        {
            var deferral = args.GetDeferral();
            try
            {
                var updated = SettingsStore.Clone(_services.Settings.Current);
                updated.NewTabShowQuickLinks = quickCheck.IsChecked == true;
                updated.NewTabShowRecent = recentCheck.IsChecked == true;
                updated.NewTabShowWeather = weatherCheck.IsChecked == true;
                updated.NewTabShowNews = newsCheck.IsChecked == true;
                updated.NewTabNewsFeeds = newsFeedsBox.Text
                    .Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)
                    .Select(s => s.Trim())
                    .Where(s => s.Length > 0)
                    .ToList();
                updated.NewTabWallpaperEnabled = wallpaperToggle.IsOn && !string.IsNullOrWhiteSpace(wallpaperPath);
                updated.NewTabWallpaperPath = wallpaperPath;
                updated.NewTabQuickLinksLayout = layoutCombo.SelectedIndex == 0
                    ? BrowserSettings.QuickLinksOneRow
                    : BrowserSettings.QuickLinksTwoRows;
                updated.NewTabQuickLinks = customLinks.Select(l => l.Clone()).ToList();

                // A new city is looked up once; its coordinates are saved so the
                // new tab page can load the weather directly.
                var city = cityBox.Text.Trim();
                var cityChanged = !string.Equals(city, updated.NewTabWeatherCity, StringComparison.OrdinalIgnoreCase);
                if (city.Length == 0)
                {
                    updated.NewTabWeatherCity = "";
                    updated.NewTabWeatherLatitude = null;
                    updated.NewTabWeatherLongitude = null;
                }
                else if (cityChanged)
                {
                    WeatherPlace? place = null;
                    try { place = await _services.Weather.FindPlaceAsync(city); } catch { }
                    if (place is null)
                    {
                        error.Text = $"Could not find the city \"{city}\". Check the name and try again.";
                        error.Visibility = Visibility.Visible;
                        args.Cancel = true;
                        return;
                    }
                    updated.NewTabWeatherCity = place.DisplayName;
                    updated.NewTabWeatherLatitude = place.Latitude;
                    updated.NewTabWeatherLongitude = place.Longitude;
                }
                updated.NewTabWeatherFahrenheit = weatherUnitCheck.IsChecked == true;

                await _services.Settings.SaveAsync(updated);
                OnSettingsChanged();
                RefreshNewTabIfVisible();
                ShowNotice("New tab page updated", NoticeKind.Success);
            }
            catch (Exception ex)
            {
                error.Text = "Could not save the new tab settings: " + ex.Message;
                error.Visibility = Visibility.Visible;
                args.Cancel = true;
            }
            finally
            {
                deferral.Complete();
            }
        };

        try
        {
            await dialog.ShowAsync();
        }
        catch
        {
            // The dialog could not open; keep the current settings.
        }
    }

    /// <summary>Lets the user pick a wallpaper image and copies it into the data folder.</summary>
    private async Task<string?> PickWallpaperAsync()
    {
        try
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
            if (file is null)
                return null;

            var folder = _services.Paths.WallpapersFolder;
            Directory.CreateDirectory(folder);
            var extension = Path.GetExtension(file.Name);
            if (string.IsNullOrWhiteSpace(extension))
                extension = ".jpg";
            var target = Path.Combine(
                folder,
                "wallpaper-" + DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() + extension.ToLowerInvariant());
            File.Copy(file.Path, target, overwrite: true);
            return target;
        }
        catch (Exception ex)
        {
            ShowNotice("Could not use that image: " + ex.Message, NoticeKind.Error);
            return null;
        }
    }
}
