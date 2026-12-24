using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using PBrowser.Core.Models;
using PBrowser.Core.Services;
using PBrowser.Ui;

namespace PBrowser.Views.Pages;

/// <summary>The categories shown in the left column of the Settings tab.</summary>
public enum SettingsSection
{
    Profiles,
    Import,
    Privacy,
    Performance,
    Appearance,
    SearchEngines,
    OnStartup,
    Languages,
    About,
    Flags
}

/// <summary>
/// Chrome-style settings view, hosted as a Settings tab: categories on the left,
/// options on the right.
/// </summary>
public sealed class SettingsPage : UserControl
{
    private static readonly (SettingsSection Section, string Title, string Glyph)[] Categories =
    {
        (SettingsSection.Profiles, "Profiles", "\uE77B"),
        (SettingsSection.Import, "Import from browsers", "\uE8B5"),
        (SettingsSection.Privacy, "Privacy and security", "\uE72E"),
        (SettingsSection.Performance, "Performance", "\uE945"),
        (SettingsSection.Appearance, "Appearance", "\uE790"),
        (SettingsSection.SearchEngines, "Search engines", "\uE721"),
        (SettingsSection.OnStartup, "On startup", "\uE7E8"),
        (SettingsSection.Languages, "Languages", "\uE774"),
        (SettingsSection.About, "About", "\uE946"),
        (SettingsSection.Flags, "Flags", "\uE943")
    };

    private readonly HubContext _context;
    private readonly SolidColorBrush _transparentBrush = new(Microsoft.UI.Colors.Transparent);
    private readonly Dictionary<SettingsSection, (Button Button, FontIcon Icon, TextBlock Label)> _navButtons = new();
    private readonly Dictionary<SettingsSection, StackPanel> _sectionPanels = new();

    // Profiles
    private readonly StackPanel _profilesPanel = new() { Spacing = 8 };
    private Button _addProfileButton = null!;

    // Privacy and security
    private readonly ToggleSwitch _historyToggle;
    private Button _clearDataButton = null!;
    private Button _resetBrowserButton = null!;

    // Performance
    private readonly ToggleSwitch _memorySaverToggle;
    private readonly ToggleSwitch _autoUpdateToggle;
    private readonly ToggleSwitch _autoUpdateAppToggle;

    // Appearance
    private readonly ComboBox _themeCombo;
    private readonly ToggleSwitch _materialToggle;
    private readonly ToggleSwitch _pageFrameToggle;
    private readonly TextBlock _backdropText;
    private readonly ToggleSwitch _bookmarksToggle;
    private readonly ToggleSwitch _sidebarToggle;
    private readonly ComboBox _sidebarPositionCombo;
    private readonly ComboBox _accentModeCombo;
    private readonly TextBox _accentColorBox;
    private readonly ColorPicker _colorPicker;
    private readonly StackPanel _presetColorsPanel;
    private StackPanel _customColourPanel = null!;
    private Button _customizeButton = null!;

    // Import from other browsers
    private StackPanel _importHost = null!;
    private TextBlock _importStatus = null!;
    private Button _importScanButton = null!;
    private bool _importLoading;

    // Search engines
    private readonly List<(RadioButton Radio, string Engine)> _engineRadios = new();

    // On startup
    private readonly RadioButton _startupNewTabRadio;
    private readonly RadioButton _startupContinueRadio;
    private readonly RadioButton _startupOpenPageRadio;
    private readonly TextBox _startupUrlBox;

    // Languages
    private readonly ComboBox _languageCombo;

    // Flags
    private readonly ToggleSwitch _forceDarkModeToggle;
    private readonly ToggleSwitch _disableHardwareAccelerationToggle;
    private readonly ComboBox _trackingPreventionCombo;
    private readonly ComboBox _scrollBarStyleCombo;
    private readonly List<(ToggleSwitch Toggle, Func<BrowserSettings, bool> Get, Action<BrowserSettings, bool> Set)> _webViewFlagToggles = new();

    // About
    private readonly TextBlock _appVersionText;
    private readonly TextBlock _runtimeText;
    private readonly TextBlock _updateStatusText;
    private readonly TextBlock _appUpdateStatusText;
    private readonly TextBlock _windowsText;
    private readonly TextBlock _dotnetText;
    private readonly TextBlock _architectureText;
    private readonly TextBlock _materialText;
    private readonly TextBlock _dataFolderText;
    private readonly Button _checkUpdatesButton;
    private readonly Button _checkAppUpdatesButton;

    private bool _loading;
    private bool _checkingUpdates;
    private bool _checkingAppUpdates;
    private bool _hasLoaded;
    private SettingsSection? _currentSection;
    private string? _profilesSignature;

    public SettingsPage(HubContext context)
    {
        _context = context;
        var settings = context.Services.Settings.Current;

        _historyToggle = Toggle(settings.SaveHistory);
        _memorySaverToggle = Toggle(settings.MemorySaver);
        _autoUpdateToggle = Toggle(settings.AutoUpdateChromium);
        _autoUpdateAppToggle = Toggle(settings.AutoUpdateApp);
        _themeCombo = Fluent.ComboBox(new[] { "System", "Light", "Dark" }, settings.Theme, 160);
        _materialToggle = Toggle(settings.UseMica);
        _pageFrameToggle = Toggle(settings.ShowPageFrame);
        _backdropText = Fluent.Caption("");
        _bookmarksToggle = Toggle(settings.ShowBookmarksBar);
        _sidebarToggle = Toggle(settings.ShowSidebar);
        _sidebarPositionCombo = Fluent.ComboBox(new[] { "Left", "Right" }, settings.SidebarPosition, 160);
        _accentModeCombo = Fluent.ComboBox(new[] { "System", "Custom" }, settings.UseSystemAccentColor ? "System" : "Custom", 160);
        _accentColorBox = Fluent.TextBox("#0078D4", settings.AccentColor, 14);
        _accentColorBox.Width = 160;
        _accentColorBox.IsEnabled = !settings.UseSystemAccentColor;
        _colorPicker = new ColorPicker
        {
            IsColorSliderVisible = true,
            IsColorChannelTextInputVisible = true,
            IsHexInputVisible = true,
            IsAlphaEnabled = false,
            Color = ParseHexColor(settings.AccentColor)
        };
        _colorPicker.IsEnabled = !settings.UseSystemAccentColor;
        _presetColorsPanel = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Margin = new Thickness(4, 0, 0, 0) };
        foreach (var hex in new[] { "#0078D4", "#107C10", "#D83B01", "#5C2D91", "#00B294", "#FFB900", "#E81123", "#0099BC" })
        {
            var button = new Button
            {
                Width = 32,
                Height = 32,
                Margin = new Thickness(0, 0, 0, 0),
                Background = new SolidColorBrush(ParseHexColor(hex)),
                BorderBrush = Palette.CardStroke,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(6),
                Content = ""
            };
            ToolTipService.SetToolTip(button, hex);
            button.Click += async (_, _) =>
            {
                if (_loading) return;
                _accentColorBox.Text = hex;
                _colorPicker.Color = ParseHexColor(hex);
                await SaveAsync(settings => settings.AccentColor = hex);
            };
            _presetColorsPanel.Children.Add(button);
        }

        var groupName = "pb-settings-" + Guid.NewGuid().ToString("N");
        _startupNewTabRadio = OptionRadio(groupName, "Open the New Tab page", "Start with the search box, quick links, and recent history.");
        _startupContinueRadio = OptionRadio(groupName, "Continue where you left off", "Reopen the web pages from normal windows. Private windows are never restored.");
        _startupOpenPageRadio = OptionRadio(groupName, "Open a specific page", "Open one web address each time PBrowser starts.");
        _startupUrlBox = Fluent.TextBox("https://example.com");
        _startupUrlBox.MaxLength = BrowserSettings.MaxStartupUrlLength;

        _languageCombo = Fluent.ComboBox(
            new[] { "Use Windows display language" }.Concat(LanguageCatalog.All.Select(l => l.Name)),
            "Use Windows display language",
            220);

        _forceDarkModeToggle = Toggle(settings.ForceDarkMode);
        _disableHardwareAccelerationToggle = Toggle(settings.DisableHardwareAcceleration);
        _trackingPreventionCombo = Fluent.ComboBox(
            new[] { "None", "Basic", "Balanced", "Strict" }, settings.TrackingPreventionLevel, 160);
        _scrollBarStyleCombo = Fluent.ComboBox(
            new[] { "Default", "Fluent overlay" },
            settings.ScrollBarStyle == "FluentOverlay" ? "Fluent overlay" : "Default",
            160);

        _appVersionText = Fluent.Caption("");
        _runtimeText = Fluent.Caption("", wrap: true);
        _updateStatusText = Fluent.Caption("", wrap: true);
        _appUpdateStatusText = Fluent.Caption("", wrap: true);
        _windowsText = Fluent.Caption("", wrap: true);
        _dotnetText = Fluent.Caption("", wrap: true);
        _architectureText = Fluent.Caption("");
        _materialText = Fluent.Caption("");
        _dataFolderText = Fluent.Caption("", wrap: true);
        _checkUpdatesButton = Fluent.SecondaryButton("Check for updates", async (_, _) => await CheckForUpdatesAsync(), glyph: "\uE895");
        _checkAppUpdatesButton = Fluent.SecondaryButton("Check for updates", async (_, _) => await CheckForAppUpdatesAsync(), glyph: "\uE895");

        Content = Build();
        WireEvents();
    }

    /// <summary>Raised when the user picks a different category in the left column.</summary>
    public event Action<SettingsSection>? SectionChanged;

    /// <summary>Shows one category in the right pane and updates the selected item in the left column.</summary>
    public void ShowSection(SettingsSection section)
    {
        var wasVisible = Visibility == Visibility.Visible;
        var changed = _currentSection != section;
        _currentSection = section;
        if (changed)
        {
            foreach (var pair in _sectionPanels)
                pair.Value.Visibility = pair.Key == section ? Visibility.Visible : Visibility.Collapsed;

            foreach (var pair in _navButtons)
            {
                var selected = pair.Key == section;
                pair.Value.Button.Background = selected ? Palette.AccentSubtle : _transparentBrush;
                pair.Value.Icon.Foreground = selected ? Palette.AccentText : Palette.TextSecondary;
                pair.Value.Label.Foreground = selected ? Palette.AccentText : Palette.TextPrimary;
                pair.Value.Label.FontWeight = selected ? FontWeights.SemiBold : FontWeights.Normal;
            }
        }
        if (changed || !_hasLoaded || !wasVisible)
            Refresh();
        if (section == SettingsSection.Import && !_importLoading)
            _ = ScanBrowsersAsync();
    }

    public void Refresh()
    {
        if (_loading || _profilesPanel is null)
            return;
        _hasLoaded = true;
        _loading = true;
        try
        {
            var settings = _context.Services.Settings.Current;

            _historyToggle.IsOn = settings.SaveHistory;
            _memorySaverToggle.IsOn = settings.MemorySaver;
            _autoUpdateToggle.IsOn = settings.AutoUpdateChromium;
            _autoUpdateAppToggle.IsOn = settings.AutoUpdateApp;

            if (!Equals(_themeCombo.SelectedItem, settings.Theme))
                _themeCombo.SelectedItem = settings.Theme;
            var accentMode = settings.UseSystemAccentColor ? "System" : "Custom";
            if (!Equals(_accentModeCombo.SelectedItem, accentMode))
                _accentModeCombo.SelectedItem = accentMode;
            if (_accentColorBox.Text != settings.AccentColor)
                _accentColorBox.Text = settings.AccentColor;
            _accentColorBox.IsEnabled = !settings.UseSystemAccentColor;
            var accentColor = ParseHexColor(settings.AccentColor);
            if (!_colorPicker.Color.Equals(accentColor))
                _colorPicker.Color = accentColor;
            _colorPicker.IsEnabled = !settings.UseSystemAccentColor;
            var customVisibility = settings.UseSystemAccentColor ? Visibility.Collapsed : Visibility.Visible;
            if (_customColourPanel.Visibility != customVisibility)
                _customColourPanel.Visibility = customVisibility;
            _materialToggle.IsOn = settings.UseMica;
            _pageFrameToggle.IsOn = settings.ShowPageFrame;
            _bookmarksToggle.IsOn = settings.ShowBookmarksBar;
            _sidebarToggle.IsOn = settings.ShowSidebar;
            if (!Equals(_sidebarPositionCombo.SelectedItem, settings.SidebarPosition))
                _sidebarPositionCombo.SelectedItem = settings.SidebarPosition;
            _backdropText.Text = "Active material: " + _context.GetBackdropStatus();

            foreach (var (radio, engine) in _engineRadios)
                radio.IsChecked = string.Equals(engine, settings.SearchEngine, StringComparison.OrdinalIgnoreCase);

            _startupNewTabRadio.IsChecked = settings.StartupBehavior == BrowserSettings.StartupNewTab;
            _startupContinueRadio.IsChecked = settings.StartupBehavior == BrowserSettings.StartupContinue;
            _startupOpenPageRadio.IsChecked = settings.StartupBehavior == BrowserSettings.StartupOpenPage;
            if (_startupUrlBox.Text != settings.StartupUrl)
                _startupUrlBox.Text = settings.StartupUrl;
            _startupUrlBox.IsEnabled = settings.StartupBehavior == BrowserSettings.StartupOpenPage;

            var languageIndex = LanguageIndex(settings.PreferredLanguage);
            if (_languageCombo.SelectedIndex != languageIndex)
                _languageCombo.SelectedIndex = languageIndex;

            _forceDarkModeToggle.IsOn = settings.ForceDarkMode;
            _disableHardwareAccelerationToggle.IsOn = settings.DisableHardwareAcceleration;
            if (!Equals(_trackingPreventionCombo.SelectedItem, settings.TrackingPreventionLevel))
                _trackingPreventionCombo.SelectedItem = settings.TrackingPreventionLevel;
            var scrollBarStyle = settings.ScrollBarStyle == "FluentOverlay" ? "Fluent overlay" : "Default";
            if (!Equals(_scrollBarStyleCombo.SelectedItem, scrollBarStyle))
                _scrollBarStyleCombo.SelectedItem = scrollBarStyle;
            foreach (var (toggle, get, _) in _webViewFlagToggles)
                toggle.IsOn = get(settings);

            _appVersionText.Text = "Version " + (typeof(App).Assembly.GetName().Version?.ToString(3) ?? "1.0.0");
            _runtimeText.Text = _context.GetRuntimeVersion();
            _updateStatusText.Text = _checkingUpdates ? "Checking for updates…" : _context.GetChromiumUpdateSummary();
            _appUpdateStatusText.Text = _checkingAppUpdates ? "Checking for updates…" : _context.GetAppUpdateSummary();
            _windowsText.Text = RuntimeInformation.OSDescription;
            _dotnetText.Text = RuntimeInformation.FrameworkDescription;
            _architectureText.Text = RuntimeInformation.ProcessArchitecture.ToString();
            _materialText.Text = "Active material: " + _context.GetBackdropStatus();
            _dataFolderText.Text = _context.Services.Paths.Root;

            RefreshProfiles();
        }
        finally
        {
            _loading = false;
        }
    }

    // ------------------------------------------------------------------
    // Layout
    // ------------------------------------------------------------------

    private UIElement Build()
    {
        var root = new Grid();
        root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(236) });
        root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        // Left: categories
        var navPanel = new StackPanel { Spacing = 2 };
        var title = Fluent.Strong("Settings", 20, Palette.TextPrimary);
        title.Margin = new Thickness(10, 4, 0, 12);
        navPanel.Children.Add(title);
        foreach (var category in Categories)
            navPanel.Children.Add(CreateNavButton(category.Section, category.Title, category.Glyph));

        var navScroll = new ScrollViewer
        {
            Content = navPanel,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            VerticalScrollMode = ScrollMode.Auto,
            Padding = new Thickness(14, 20, 10, 20)
        };

        var navHost = new Grid();
        navHost.Children.Add(navScroll);
        navHost.Children.Add(new Border
        {
            Width = 1,
            Background = Palette.Divider,
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Stretch
        });
        root.Children.Add(navHost);

        // Right: options for the selected category
        var sectionHost = new StackPanel
        {
            MaxWidth = 880,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            Margin = new Thickness(40, 26, 40, 48),
            Spacing = 0
        };

        AddSection(sectionHost, SettingsSection.Profiles, BuildProfilesSection());
        AddSection(sectionHost, SettingsSection.Import, BuildImportSection());
        AddSection(sectionHost, SettingsSection.Privacy, BuildPrivacySection());
        AddSection(sectionHost, SettingsSection.Performance, BuildPerformanceSection());
        AddSection(sectionHost, SettingsSection.Appearance, BuildAppearanceSection());
        AddSection(sectionHost, SettingsSection.SearchEngines, BuildSearchEnginesSection());
        AddSection(sectionHost, SettingsSection.OnStartup, BuildStartupSection());
        AddSection(sectionHost, SettingsSection.Languages, BuildLanguagesSection());
        AddSection(sectionHost, SettingsSection.About, BuildAboutSection());
        AddSection(sectionHost, SettingsSection.Flags, BuildFlagsSection());

        var contentScroll = new ScrollViewer
        {
            Content = sectionHost,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            VerticalScrollMode = ScrollMode.Auto,
            HorizontalScrollMode = ScrollMode.Disabled
        };
        Grid.SetColumn(contentScroll, 1);
        root.Children.Add(contentScroll);
        return root;
    }

    private Button CreateNavButton(SettingsSection section, string title, string glyph)
    {
        var icon = Fluent.Icon(glyph, 16, Palette.TextSecondary);
        var label = Fluent.Text(title, 14, FontWeights.Normal, Palette.TextPrimary, ellipsis: true);
        var row = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 12,
            VerticalAlignment = VerticalAlignment.Center
        };
        row.Children.Add(icon);
        row.Children.Add(label);

        var button = new Button
        {
            Content = row,
            Height = 38,
            MinWidth = 0,
            Padding = new Thickness(10, 0, 10, 0),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Left,
            VerticalContentAlignment = VerticalAlignment.Center,
            CornerRadius = new CornerRadius(8),
            BorderThickness = new Thickness(0),
            Background = _transparentBrush
        };
        button.Click += (_, _) =>
        {
            ShowSection(section);
            SectionChanged?.Invoke(section);
        };
        _navButtons[section] = (button, icon, label);
        return button;
    }

    private void AddSection(StackPanel host, SettingsSection section, StackPanel panel)
    {
        panel.Visibility = Visibility.Collapsed;
        _sectionPanels[section] = panel;
        host.Children.Add(panel);
    }

    private static StackPanel Header(string title, string subtitle)
    {
        var panel = new StackPanel { Spacing = 4, Margin = new Thickness(2, 0, 0, 4) };
        panel.Children.Add(Fluent.Strong(title, 26, Palette.TextPrimary));
        panel.Children.Add(Fluent.Caption(subtitle, wrap: true));
        return panel;
    }

    private static StackPanel Group(string title, params UIElement[] rows)
    {
        var group = new StackPanel { Spacing = 8 };
        if (!string.IsNullOrEmpty(title))
        {
            var header = Fluent.Strong(title, 13, Palette.TextSecondary);
            header.Margin = new Thickness(4, 6, 0, 0);
            group.Children.Add(header);
        }

        var body = new StackPanel();
        for (var i = 0; i < rows.Length; i++)
        {
            body.Children.Add(rows[i]);
            if (i < rows.Length - 1)
                body.Children.Add(Fluent.Divider());
        }
        group.Children.Add(Fluent.Card(body, padding: 0, radius: 10));
        return group;
    }

    private static Grid Row(string title, string description, FrameworkElement? control = null, UIElement? footer = null)
    {
        var grid = new Grid { ColumnSpacing = 20, Padding = new Thickness(16, 13, 16, 13) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var text = new StackPanel { Spacing = 3, VerticalAlignment = VerticalAlignment.Center };
        text.Children.Add(Fluent.Text(title, 14, FontWeights.SemiBold, Palette.TextPrimary));
        text.Children.Add(Fluent.Caption(description, wrap: true));
        if (footer is FrameworkElement footerElement)
            text.Children.Add(footerElement);
        grid.Children.Add(text);

        if (control is not null)
        {
            control.VerticalAlignment = VerticalAlignment.Center;
            control.Margin = new Thickness(0);
            Grid.SetColumn(control, 1);
            grid.Children.Add(control);
        }
        return grid;
    }

    private static Grid ValueRow(string title, string description, TextBlock value)
    {
        var grid = new Grid { ColumnSpacing = 20, Padding = new Thickness(16, 13, 16, 13) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var text = new StackPanel { Spacing = 3, VerticalAlignment = VerticalAlignment.Center };
        text.Children.Add(Fluent.Text(title, 14, FontWeights.SemiBold, Palette.TextPrimary));
        text.Children.Add(Fluent.Caption(description, wrap: true));
        grid.Children.Add(text);

        value.VerticalAlignment = VerticalAlignment.Center;
        value.TextAlignment = TextAlignment.Right;
        value.MaxWidth = 380;
        Grid.SetColumn(value, 1);
        grid.Children.Add(value);
        return grid;
    }

    private static ToggleSwitch Toggle(bool isOn) => new()
    {
        IsOn = isOn,
        OnContent = "",
        OffContent = "",
        MinWidth = 0,
        VerticalAlignment = VerticalAlignment.Center
    };

    /// <summary>A full-width radio row with its circle and two-line label centered as one block.</summary>
    private static RadioButton OptionRadio(string groupName, string title, string description)
    {
        var text = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
        text.Children.Add(Fluent.Strong(title, 14, Palette.TextPrimary));
        text.Children.Add(Fluent.Caption(description, wrap: true));

        return new RadioButton
        {
            Content = text,
            GroupName = groupName,
            Tag = title,
            MinWidth = 0,
            Margin = new Thickness(16, 0, 16, 0),
            Padding = new Thickness(8, 12, 0, 12),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            VerticalContentAlignment = VerticalAlignment.Center
        };
    }

    // ------------------------------------------------------------------
    // Profiles
    // ------------------------------------------------------------------

    private StackPanel BuildProfilesSection()
    {
        var panel = new StackPanel { Spacing = 18 };
        panel.Children.Add(Header("Profiles", "Choose who is using PBrowser. Each profile keeps its own cookies, site data, bookmarks, history, and sign-ins."));
        panel.Children.Add(_profilesPanel);

        _addProfileButton = Fluent.SecondaryButton("Add profile", async (_, _) => await AddProfileAsync(), glyph: "\uE710");
        _addProfileButton.HorizontalAlignment = HorizontalAlignment.Left;
        panel.Children.Add(_addProfileButton);

        panel.Children.Add(Fluent.Caption(
            "The active profile is shown in the toolbar. Each profile keeps its own bookmarks and history. Settings are shared on this device. Switching profiles reloads open web tabs with the new profile.",
            wrap: true));
        return panel;
    }

    private void RefreshProfiles()
    {
        var settings = _context.Services.Settings.Current;
        var canAdd = settings.Profiles.Count < BrowserSettings.MaxProfiles;
        if (_addProfileButton.IsEnabled != canAdd)
            _addProfileButton.IsEnabled = canAdd;
        var signature = settings.ActiveProfileId + "|" + string.Join("\u001f",
            settings.Profiles.Select(p => p.Id + "~" + p.Name + "~" + p.ColorIndex + "~" + p.PicturePath));
        if (string.Equals(signature, _profilesSignature, StringComparison.Ordinal))
            return;
        _profilesSignature = signature;
        _profilesPanel.Children.Clear();
        foreach (var profile in settings.Profiles)
        {
            var active = profile.Id.Equals(settings.ActiveProfileId, StringComparison.OrdinalIgnoreCase);
            _profilesPanel.Children.Add(Fluent.Card(BuildProfileRow(profile, active, settings.Profiles.Count), padding: 0, radius: 10));
        }
    }

    private UIElement BuildProfileRow(BrowserProfile profile, bool active, int count)
    {
        var grid = new Grid { ColumnSpacing = 12, Padding = new Thickness(16, 12, 12, 12) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var avatar = Fluent.Avatar(profile.Name, profile.ColorIndex, 40, profile.PicturePath);
        avatar.VerticalAlignment = VerticalAlignment.Center;
        grid.Children.Add(avatar);

        var text = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
        var nameRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        var name = Fluent.Strong(profile.Name, 14, Palette.TextPrimary, ellipsis: true);
        name.MaxWidth = 260;
        nameRow.Children.Add(name);
        if (active)
            nameRow.Children.Add(Fluent.Pill("Active"));
        text.Children.Add(nameRow);
        text.Children.Add(Fluent.Caption(active
            ? "Shown in the toolbar. Open tabs use this profile."
            : "Local profile on this device.", wrap: true));
        Grid.SetColumn(text, 1);
        grid.Children.Add(text);

        var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, VerticalAlignment = VerticalAlignment.Center };
        if (!active)
        {
            var use = Fluent.SecondaryButton("Use", (_, _) => _ = _context.SwitchProfileAsync(profile.Id));
            use.Padding = new Thickness(12, 5, 12, 5);
            use.MinHeight = 30;
            use.VerticalAlignment = VerticalAlignment.Center;
            actions.Children.Add(use);
        }
        actions.Children.Add(Fluent.IconButton("\uE70F", "Rename profile", async (_, _) => await RenameProfileAsync(profile), 13, 32, 32, 6, null, Palette.TextSecondary));
        var delete = Fluent.IconButton("\uE74D", "Delete profile", async (_, _) => await DeleteProfileAsync(profile), 13, 32, 32, 6, null, Palette.TextSecondary);
        delete.IsEnabled = count > 1;
        actions.Children.Add(delete);
        Grid.SetColumn(actions, 2);
        grid.Children.Add(actions);
        return grid;
    }

    /// <summary>Opens the Add profile dialog. Used by the toolbar profile menu.</summary>
    public async Task AddProfileAsync()
    {
        var settings = _context.Services.Settings.Current;
        if (settings.Profiles.Count >= BrowserSettings.MaxProfiles)
        {
            _context.Notify("PBrowser supports up to " + BrowserSettings.MaxProfiles + " profiles.", NoticeKind.Informational);
            return;
        }

        var suggestedColor = 0;
        for (var i = 0; i < BrowserProfile.ColorCount; i++)
        {
            if (settings.Profiles.All(p => p.ColorIndex != i))
            {
                suggestedColor = i;
                break;
            }
        }

        var result = await ShowProfileDialogAsync("Add profile", "Add", "Profile " + (settings.Profiles.Count + 1), suggestedColor, "");
        if (result is null)
            return;

        var newId = Guid.NewGuid().ToString("N");
        var picturePath = "";
        if (result.Value.PicturePath.Length > 0)
        {
            var copied = await CopyProfilePictureAsync(result.Value.PicturePath, newId);
            if (copied is null)
                return;
            picturePath = copied;
        }

        await SaveAsync(updated =>
        {
            if (updated.Profiles.Count < BrowserSettings.MaxProfiles)
            {
                updated.Profiles.Add(new BrowserProfile
                {
                    Id = newId,
                    Name = result.Value.Name,
                    ColorIndex = result.Value.Color,
                    PicturePath = picturePath
                });
            }
            else if (picturePath.Length > 0)
            {
                TryDeleteManagedPicture(picturePath);
            }
        }, "Profile added");
    }

    private async Task RenameProfileAsync(BrowserProfile profile)
    {
        var oldPicturePath = profile.PicturePath ?? "";
        var result = await ShowProfileDialogAsync("Edit profile", "Save", profile.Name, profile.ColorIndex, oldPicturePath);
        if (result is null)
            return;

        var picturePath = oldPicturePath;
        if (!string.Equals(result.Value.PicturePath, oldPicturePath, StringComparison.OrdinalIgnoreCase))
        {
            if (result.Value.PicturePath.Length == 0)
            {
                picturePath = "";
            }
            else
            {
                var copied = await CopyProfilePictureAsync(result.Value.PicturePath, profile.Id);
                if (copied is null)
                    return;
                picturePath = copied;
            }
        }

        await SaveAsync(updated =>
        {
            var match = updated.Profiles.FirstOrDefault(p => p.Id.Equals(profile.Id, StringComparison.OrdinalIgnoreCase));
            if (match is null)
                return;
            match.Name = result.Value.Name;
            match.ColorIndex = result.Value.Color;
            match.PicturePath = picturePath;
        }, "Profile updated");

        if (!string.Equals(picturePath, oldPicturePath, StringComparison.OrdinalIgnoreCase) &&
            _context.Services.Settings.Current.Profiles.Any(p =>
                p.Id.Equals(profile.Id, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(p.PicturePath, picturePath, StringComparison.Ordinal)))
        {
            TryDeleteManagedPicture(oldPicturePath);
        }
    }

    private async Task DeleteProfileAsync(BrowserProfile profile)
    {
        var settings = _context.Services.Settings.Current;
        if (settings.Profiles.Count <= 1)
            return;
        var xamlRoot = _context.GetXamlRoot();
        if (xamlRoot is null)
            return;

        var dialog = new ContentDialog
        {
            XamlRoot = xamlRoot,
            Title = "Delete profile",
            Content = Fluent.Text(
                $"Delete the {profile.Name} profile? Its cookies, site data, bookmarks, and history stay on disk, but PBrowser stops using them. Settings and other profiles are kept.",
                13, null, Palette.TextSecondary, wrap: true),
            PrimaryButtonText = "Delete",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Close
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

        await SaveAsync(updated =>
        {
            if (updated.Profiles.Count <= 1)
                return;
            updated.Profiles.RemoveAll(p => p.Id.Equals(profile.Id, StringComparison.OrdinalIgnoreCase));
            if (updated.Profiles.All(p => !p.Id.Equals(updated.ActiveProfileId, StringComparison.OrdinalIgnoreCase)))
                updated.ActiveProfileId = updated.Profiles[0].Id;
        }, "Profile deleted");
    }

    private async Task<(string Name, int Color, string PicturePath)?> ShowProfileDialogAsync(
        string title, string confirmText, string initialName, int initialColor, string initialPicturePath)
    {
        var xamlRoot = _context.GetXamlRoot();
        if (xamlRoot is null)
            return null;

        var nameBox = Fluent.TextBox("Profile name", initialName);
        nameBox.MaxLength = 40;
        var colorCombo = Fluent.ComboBox(Fluent.ProfileColorNames, Fluent.ProfileColorNames[Math.Clamp(initialColor, 0, Fluent.ProfileColorNames.Length - 1)], 180);
        var selectedPicture = (initialPicturePath ?? "").Trim();

        var modeGroup = "pb-profile-image-" + Guid.NewGuid().ToString("N");
        var letterRadio = new RadioButton
        {
            Content = "Letter",
            GroupName = modeGroup,
            IsChecked = selectedPicture.Length == 0,
            MinWidth = 0
        };
        var pictureRadio = new RadioButton
        {
            Content = "Picture",
            GroupName = modeGroup,
            IsChecked = selectedPicture.Length > 0,
            MinWidth = 0
        };
        var pictureName = Fluent.Caption(
            selectedPicture.Length > 0 ? Path.GetFileName(selectedPicture) : "No picture selected",
            ellipsis: true);
        pictureName.MaxWidth = 220;
        pictureName.VerticalAlignment = VerticalAlignment.Center;

        var preview = new ContentPresenter
        {
            Width = 56,
            Height = 56,
            VerticalAlignment = VerticalAlignment.Center
        };

        void UpdatePreview()
        {
            var name = nameBox.Text.Trim();
            if (name.Length == 0)
                name = initialName;
            var color = Math.Max(0, colorCombo.SelectedIndex);
            var usePicture = pictureRadio.IsChecked == true && selectedPicture.Length > 0;
            preview.Content = Fluent.Avatar(name, color, 56, usePicture ? selectedPicture : null);
        }

        var chooseButton = Fluent.SecondaryButton("Choose picture…", async (_, _) =>
        {
            var picked = await _context.PickProfilePictureAsync();
            if (string.IsNullOrWhiteSpace(picked))
                return;
            try
            {
                if (new FileInfo(picked).Length > 10 * 1024 * 1024)
                {
                    _context.Notify("Choose a picture smaller than 10 MB.", NoticeKind.Warning);
                    return;
                }
            }
            catch
            {
                // The copy step reports a file that cannot be read.
            }
            selectedPicture = picked;
            pictureName.Text = Path.GetFileName(picked);
            pictureRadio.IsChecked = true;
            UpdatePreview();
        });
        letterRadio.Checked += (_, _) => UpdatePreview();
        pictureRadio.Checked += (_, _) => UpdatePreview();
        nameBox.TextChanged += (_, _) => UpdatePreview();
        colorCombo.SelectionChanged += (_, _) => UpdatePreview();

        var modes = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 16 };
        modes.Children.Add(letterRadio);
        modes.Children.Add(pictureRadio);
        var pictureRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        pictureRow.Children.Add(chooseButton);
        pictureRow.Children.Add(pictureName);
        var imageSide = new StackPanel { Spacing = 8, VerticalAlignment = VerticalAlignment.Center };
        imageSide.Children.Add(modes);
        imageSide.Children.Add(pictureRow);
        var imageBox = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12 };
        imageBox.Children.Add(preview);
        imageBox.Children.Add(imageSide);

        var panel = new StackPanel { Spacing = 12, MinWidth = 380 };
        panel.Children.Add(Fluent.FormField("Profile name", nameBox, "Shown in the toolbar and in this list."));
        panel.Children.Add(Fluent.FormField("Profile color", colorCombo));
        panel.Children.Add(Fluent.FormField("Profile image", imageBox, "Use the first letter or choose your own picture."));
        UpdatePreview();

        var dialog = new ContentDialog
        {
            XamlRoot = xamlRoot,
            Title = title,
            Content = panel,
            PrimaryButtonText = confirmText,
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
            return null;
        }
        if (result != ContentDialogResult.Primary)
            return null;

        var name = nameBox.Text.Trim();
        if (name.Length == 0)
        {
            _context.Notify("Enter a name for the profile.", NoticeKind.Warning);
            return null;
        }
        var usePicture = pictureRadio.IsChecked == true;
        if (usePicture && selectedPicture.Length == 0)
        {
            _context.Notify("Choose a picture, or select Letter to use the profile name.", NoticeKind.Warning);
            return null;
        }
        return (name, Math.Max(0, colorCombo.SelectedIndex), usePicture ? selectedPicture : "");
    }

    private async Task<string?> CopyProfilePictureAsync(string sourcePath, string profileId)
    {
        try
        {
            var folder = _context.Services.Paths.ProfilePicturesFolder;
            Directory.CreateDirectory(folder);
            var extension = Path.GetExtension(sourcePath).ToLowerInvariant();
            if (extension.Length == 0 || extension.Length > 8 ||
                extension.Any(ch => !char.IsAsciiLetterOrDigit(ch) && ch != '.'))
            {
                extension = ".png";
            }
            var target = Path.Combine(
                folder,
                "profile-" + profileId + "-" + DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() + extension);
            await using var source = new FileStream(sourcePath, FileMode.Open, FileAccess.Read, FileShare.Read);
            await using var destination = new FileStream(target, FileMode.Create, FileAccess.Write, FileShare.None);
            await source.CopyToAsync(destination);
            return target;
        }
        catch (Exception ex)
        {
            _context.Notify("Could not use that picture: " + ex.Message, NoticeKind.Error);
            return null;
        }
    }

    private void TryDeleteManagedPicture(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return;
        try
        {
            var folder = Path.GetFullPath(_context.Services.Paths.ProfilePicturesFolder)
                .TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
            var full = Path.GetFullPath(path);
            if (full.StartsWith(folder, StringComparison.OrdinalIgnoreCase) && File.Exists(full))
                File.Delete(full);
        }
        catch
        {
            // Old pictures are cleaned up on a best-effort basis.
        }
    }

    // ------------------------------------------------------------------
    // Import from other browsers
    // ------------------------------------------------------------------

    private StackPanel BuildImportSection()
    {
        var panel = new StackPanel { Spacing = 18 };
        panel.Children.Add(Header("Import from other browsers", "PBrowser looks for browsers with data on this PC. Choose a browser and the items to copy into PBrowser."));

        _importStatus = Fluent.Caption("Looking for other browsers…", wrap: true);
        _importHost = new StackPanel { Spacing = 12 };
        _importScanButton = Fluent.SecondaryButton("Scan again", async (_, _) => await ScanBrowsersAsync(), glyph: "\uE72C");
        _importScanButton.HorizontalAlignment = HorizontalAlignment.Left;

        panel.Children.Add(_importStatus);
        panel.Children.Add(_importHost);
        panel.Children.Add(_importScanButton);
        panel.Children.Add(Fluent.Caption(
            "Import copies the selected bookmarks and history into the active profile. Existing items are kept and duplicates are skipped. Nothing is uploaded.",
            wrap: true));
        return panel;
    }

    private async Task ScanBrowsersAsync()
    {
        if (_importLoading || _importHost is null)
            return;
        _importLoading = true;
        _importScanButton.IsEnabled = false;
        _importStatus.Text = "Looking for other browsers…";
        _importHost.Children.Clear();
        try
        {
            var browsers = await Task.Run(() => new BrowserImportDetector().Detect());
            _importHost.Children.Clear();
            if (browsers.Count == 0)
            {
                _importStatus.Text = "No other browsers were found on this PC. PBrowser looks for Chrome, Microsoft Edge, Brave, Opera, Opera GX, Vivaldi, Chromium, and Firefox.";
                return;
            }
            _importStatus.Text = browsers.Count == 1
                ? "Found 1 browser on this PC."
                : $"Found {browsers.Count} browsers on this PC.";
            foreach (var browser in browsers)
                _importHost.Children.Add(BuildBrowserImportCard(browser));
        }
        catch (Exception ex)
        {
            _importStatus.Text = "Could not look for other browsers: " + ex.Message;
        }
        finally
        {
            _importLoading = false;
            _importScanButton.IsEnabled = true;
        }
    }

    private UIElement BuildBrowserImportCard(DetectedBrowser browser)
    {
        var panel = new StackPanel { Spacing = 12 };

        // Browser name and profile picker.
        var header = new Grid { ColumnSpacing = 10 };
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var tile = new Border
        {
            Width = 36,
            Height = 36,
            CornerRadius = new CornerRadius(9),
            Background = Palette.AccentSubtle,
            VerticalAlignment = VerticalAlignment.Center,
            Child = Fluent.Icon("\uE774", 17, Palette.AccentText)
        };
        header.Children.Add(tile);

        var titles = new StackPanel { Spacing = 0, VerticalAlignment = VerticalAlignment.Center };
        titles.Children.Add(Fluent.Strong(browser.Name, 15, Palette.TextPrimary));
        titles.Children.Add(Fluent.Caption(browser.Profiles.Count == 1 ? "1 profile found" : $"{browser.Profiles.Count} profiles found"));
        Grid.SetColumn(titles, 1);
        header.Children.Add(titles);

        var labels = browser.Profiles
            .Select(p => p.IsDefault && browser.Profiles.Count > 1 ? p.Name + " (default)" : p.Name)
            .ToList();
        var profileCombo = Fluent.ComboBox(labels, labels[0], 190);
        profileCombo.Visibility = browser.Profiles.Count > 1 ? Visibility.Visible : Visibility.Collapsed;
        profileCombo.VerticalAlignment = VerticalAlignment.Center;
        ToolTipService.SetToolTip(profileCombo, "Choose the browser profile to import from");
        Grid.SetColumn(profileCombo, 2);
        header.Children.Add(profileCombo);
        panel.Children.Add(header);

        var bookmarksCheck = new CheckBox { Content = "Bookmarks and favorites", MinWidth = 0, VerticalAlignment = VerticalAlignment.Center };
        var historyCheck = new CheckBox { Content = "Browsing history", MinWidth = 0, VerticalAlignment = VerticalAlignment.Center };
        var checks = new StackPanel { Spacing = 2 };
        checks.Children.Add(bookmarksCheck);
        checks.Children.Add(historyCheck);
        panel.Children.Add(checks);

        void ApplyProfile()
        {
            var index = browser.Profiles.Count <= 1 ? 0 : Math.Clamp(profileCombo.SelectedIndex, 0, browser.Profiles.Count - 1);
            var profile = browser.Profiles[index];
            bookmarksCheck.IsEnabled = profile.HasBookmarks;
            bookmarksCheck.IsChecked = profile.HasBookmarks;
            historyCheck.IsEnabled = profile.HasHistory;
            historyCheck.IsChecked = profile.HasHistory;
        }

        profileCombo.SelectionChanged += (_, _) => ApplyProfile();
        ApplyProfile();

        var resultText = Fluent.Caption("", wrap: true);
        resultText.Visibility = Visibility.Collapsed;

        var importButton = Fluent.SecondaryButton("Import", (_, _) => { }, glyph: "\uE8B5");
        importButton.HorizontalAlignment = HorizontalAlignment.Left;
        importButton.Click += async (_, _) => await ImportFromBrowserAsync(
            browser, profileCombo, bookmarksCheck, historyCheck, importButton, resultText);

        var actions = new StackPanel { Spacing = 8 };
        actions.Children.Add(importButton);
        actions.Children.Add(resultText);
        panel.Children.Add(actions);

        return Fluent.Card(panel, padding: 16, radius: 10);
    }

    private async Task ImportFromBrowserAsync(
        DetectedBrowser browser,
        ComboBox profileCombo,
        CheckBox bookmarksCheck,
        CheckBox historyCheck,
        Button importButton,
        TextBlock resultText)
    {
        var index = browser.Profiles.Count <= 1 ? 0 : Math.Clamp(profileCombo.SelectedIndex, 0, browser.Profiles.Count - 1);
        var profile = browser.Profiles[index];
        var wantBookmarks = bookmarksCheck.IsEnabled && bookmarksCheck.IsChecked == true;
        var wantHistory = historyCheck.IsEnabled && historyCheck.IsChecked == true;
        if (!wantBookmarks && !wantHistory)
        {
            _context.Notify("Choose at least one item to import.", NoticeKind.Warning);
            return;
        }

        importButton.IsEnabled = false;
        resultText.Visibility = Visibility.Collapsed;
        try
        {
            var selection = new BrowserImportSelection(wantBookmarks, wantHistory);
            var data = await Task.Run(() => BrowserImportReader.Read(browser, profile, selection));
            var parts = new List<string>();
            var bookmarksAdded = 0;
            var historyAdded = 0;

            if (wantBookmarks)
            {
                bookmarksAdded = data.Bookmarks.Count > 0 ? await _context.Services.Bookmarks.ImportAsync(data.Bookmarks) : 0;
                parts.Add(bookmarksAdded == 1 ? "1 bookmark" : $"{bookmarksAdded} bookmarks");
            }
            if (wantHistory)
            {
                historyAdded = data.History.Count > 0 ? await _context.Services.History.ImportAsync(data.History) : 0;
                parts.Add(historyAdded == 1 ? "1 history page" : $"{historyAdded} history pages");
            }

            var summary = $"Imported from {browser.Name}: " + string.Join(", ", parts) + ".";
            resultText.Text = summary;
            resultText.Visibility = Visibility.Visible;
            _context.Notify(summary, NoticeKind.Success);
            if (bookmarksAdded > 0 || historyAdded > 0)
                _context.SettingsChanged();
        }
        catch (Exception ex)
        {
            var message = "Import failed: " + ex.Message;
            resultText.Text = message;
            resultText.Visibility = Visibility.Visible;
            _context.Notify(message, NoticeKind.Error);
        }
        finally
        {
            importButton.IsEnabled = true;
        }
    }

    // ------------------------------------------------------------------
    // Privacy and security
    // ------------------------------------------------------------------

    private StackPanel BuildPrivacySection()
    {
        var panel = new StackPanel { Spacing = 18 };
        panel.Children.Add(Header("Privacy and security", "Control what PBrowser remembers and remove data from this device."));

        _clearDataButton = Fluent.SecondaryButton("Clear browsing data", async (_, _) => await ShowClearDialogAsync(), glyph: "\uE74D");
        _resetBrowserButton = Fluent.SecondaryButton("Reset browser", async (_, _) => await ShowResetBrowserDialogAsync(), glyph: "\uE74D", danger: true);

        panel.Children.Add(Group("Browsing data",
            Row("Save browsing history", "Visited pages appear in history and on the new tab page. Private windows never save history.", _historyToggle),
            Row("Clear browsing data", "Remove history, download records, and cookies and cached files from PBrowser. Bookmarks, settings, and profiles are kept.", _clearDataButton)));
        panel.Children.Add(Group("Reset browser",
            Row("Reset browser", "Restore default settings and remove all bookmarks, history, downloads, and site data. This cannot be undone.", _resetBrowserButton)));
        panel.Children.Add(Group("Security",
            Row("Private windows", "InPrivate windows use a separate private session. History and cookies are not saved. Downloads still go to disk.")));
        return panel;
    }

    // ------------------------------------------------------------------
    // Performance
    // ------------------------------------------------------------------

    private StackPanel BuildPerformanceSection()
    {
        var panel = new StackPanel { Spacing = 18 };
        panel.Children.Add(Header("Performance", "Choose how PBrowser uses memory and keeps its engine current."));
        panel.Children.Add(Group("Memory",
            Row("Memory Saver", "Suspend tabs that are not active to use less memory. A suspended tab resumes where you left off when you open it again.", _memorySaverToggle)));
        panel.Children.Add(Group("Rendering engine",
            Row("Automatic engine updates", "Check for and install Chromium engine updates in the background. A new engine version takes effect after PBrowser restarts.", _autoUpdateToggle)));
        panel.Children.Add(Group("PBrowser updates",
            Row("Automatic PBrowser updates", "Check GitHub for a newer PBrowser version in the background and install it automatically.", _autoUpdateAppToggle)));
        return panel;
    }

    // ------------------------------------------------------------------
    // Appearance
    // ------------------------------------------------------------------

    private StackPanel BuildAppearanceSection()
    {
        var panel = new StackPanel { Spacing = 18 };
        panel.Children.Add(Header("Appearance", "Change how PBrowser looks and which browser controls it shows."));

        _customizeButton = Fluent.SecondaryButton("Customize", async (_, _) => await _context.CustomizeChromeAsync(), glyph: "\uE70F");

        panel.Children.Add(Group("Theme",
            Row("Theme", "Choose light, dark, or follow the Windows setting.", _themeCombo),
            Row("Mica backdrop", "Use the Windows 11 Mica material behind tabs, the new tab page, and settings. PBrowser falls back to Acrylic or a solid color when Mica is unavailable.", _materialToggle, _backdropText),
            Row("Rounded page frame", "Give the web page rounded corners and a thin frame around it, with a small gap from the window edge. Turn off to let the page fill the window. Full screen always fills the window.", _pageFrameToggle)));
        panel.Children.Add(Group("Accent colour",
            Row("Accent colour", "Use the Windows accent colour or choose your own.", _accentModeCombo),
            Row("Custom colour", "Hex colour such as #0078D4. Used when Accent colour is set to Custom.", _accentColorBox)));
        _customColourPanel = new StackPanel { Spacing = 10, Padding = new Thickness(16, 12, 16, 12) };
        _customColourPanel.Children.Add(Fluent.Caption("Pick a colour or choose a preset. Used when Accent colour is set to Custom."));
        _customColourPanel.Children.Add(_colorPicker);
        _customColourPanel.Children.Add(_presetColorsPanel);
        panel.Children.Add(Group("Colour picker", _customColourPanel));
        panel.Children.Add(Group("Browser controls",
            Row("Bookmarks bar", "Show your bookmarks in a bar under the address bar.", _bookmarksToggle),
            Row("Show sidebar", "Show the sidebar with pinned apps and hub buttons next to the page.", _sidebarToggle),
            Row("Sidebar position", "Place the sidebar on the left or on the right side of the window.", _sidebarPositionCombo),
            Row("Toolbar and sidebar buttons", "Choose which buttons appear on the toolbar and in the sidebar, and pin apps to the sidebar.", _customizeButton)));
        return panel;
    }

    // ------------------------------------------------------------------
    // Search engines
    // ------------------------------------------------------------------

    private StackPanel BuildSearchEnginesSection()
    {
        var panel = new StackPanel { Spacing = 18 };
        panel.Children.Add(Header("Search engines", "The active search engine is used for searches from the address bar, the new tab page, and the Home search box."));

        var body = new StackPanel();
        var groupName = "pb-search-" + Guid.NewGuid().ToString("N");
        var engines = SearchEngines.All;
        for (var i = 0; i < engines.Count; i++)
        {
            var engine = engines[i];
            var engineName = engine.Name;
            var radio = OptionRadio(groupName, engine.Name, UrlHelper.GetDisplayHost(engine.SearchUrlTemplate));
            radio.Tag = engine.Name;
            radio.Checked += async (_, _) =>
            {
                if (_loading)
                    return;
                await SaveAsync(settings => settings.SearchEngine = engineName);
            };
            _engineRadios.Add((radio, engine.Name));
            body.Children.Add(radio);
            if (i < engines.Count - 1)
                body.Children.Add(Fluent.Divider());
        }
        panel.Children.Add(Fluent.Card(body, padding: 0, radius: 10));
        panel.Children.Add(Fluent.Caption("Search suggestions from history and bookmarks are shown in the address bar for every engine.", wrap: true));
        return panel;
    }

    // ------------------------------------------------------------------
    // On startup
    // ------------------------------------------------------------------

    private StackPanel BuildStartupSection()
    {
        var panel = new StackPanel { Spacing = 18 };
        panel.Children.Add(Header("On startup", "Choose what PBrowser opens when it starts."));

        panel.Children.Add(Group("When PBrowser starts",
            _startupNewTabRadio,
            _startupContinueRadio,
            _startupOpenPageRadio));

        var urlRow = Row("Page address", "Enter a full web address, for example https://example.com.", _startupUrlBox);
        _startupUrlBox.Width = 320;
        panel.Children.Add(Group("", urlRow));
        panel.Children.Add(Fluent.Caption("A web address passed on the command line still opens in the first tab. Private windows always start on the New Tab page and are never restored.", wrap: true));
        return panel;
    }

    // ------------------------------------------------------------------
    // Languages
    // ------------------------------------------------------------------

    private StackPanel BuildLanguagesSection()
    {
        var panel = new StackPanel { Spacing = 18 };
        panel.Children.Add(Header("Languages", "Choose the language that websites and the rendering engine receive."));
        panel.Children.Add(Group("Language",
            Row("Preferred language", "Websites receive this language in the Accept-Language header, and WebView2 uses it for its menus and dialogs. It applies after you restart PBrowser.", _languageCombo),
            Row("PBrowser interface", "The PBrowser menus, settings, and messages are in English.")));
        return panel;
    }

    // ------------------------------------------------------------------
    // Flags
    // ------------------------------------------------------------------

    private StackPanel BuildFlagsSection()
    {
        var panel = new StackPanel { Spacing = 18 };
        panel.Children.Add(Header("Flags", "Change how the Chromium engine behaves. Flags are for testing and for fixing problems; keep them off unless you need them."));
        _webViewFlagToggles.Clear();

        void AddToggle(List<UIElement> rows, string title, string description,
            Func<BrowserSettings, bool> get, Action<BrowserSettings, bool> set)
        {
            var toggle = Toggle(get(_context.Services.Settings.Current));
            toggle.Toggled += async (_, _) =>
            {
                if (_loading) return;
                var value = toggle.IsOn;
                await SaveAsync(settings => set(settings, value));
            };
            _webViewFlagToggles.Add((toggle, get, set));
            rows.Add(Row(title, description, toggle));
        }

        panel.Children.Add(Group("Rendering",
            Row("Dark color scheme for websites", "Websites that support dark mode use their dark colors (prefers-color-scheme: dark). Pages without a dark theme stay light. Open pages can change as soon as the flag changes.", _forceDarkModeToggle),
            Row("Disable hardware acceleration", "Render pages with the CPU instead of the graphics card. This takes effect after PBrowser restarts. It uses more CPU and can fix display problems on some PCs.", _disableHardwareAccelerationToggle)));

        var engineRows = new List<UIElement>();
        AddToggle(engineRows, "Browser extensions", "Allow extensions to be installed and used in profiles. Takes effect after PBrowser restarts.",
            settings => settings.BrowserExtensionsEnabled, (settings, value) => settings.BrowserExtensionsEnabled = value);
        AddToggle(engineRows, "Tracking prevention", "Block known trackers with the engine's tracking prevention feature. Takes effect after PBrowser restarts.",
            settings => settings.TrackingPreventionEnabled, (settings, value) => settings.TrackingPreventionEnabled = value);
        engineRows.Add(Row("Tracking prevention level", "Choose how much the engine blocks trackers: None, Basic, Balanced (default), or Strict. Open pages keep the profile level until reloaded.", _trackingPreventionCombo));
        AddToggle(engineRows, "Single sign-on with Windows", "Let sites sign in with the Microsoft account signed in to Windows. Takes effect after PBrowser restarts.",
            settings => settings.SingleSignOnEnabled, (settings, value) => settings.SingleSignOnEnabled = value);
        AddToggle(engineRows, "Custom crash reporting", "When on, crash data stays on this PC and is not sent to Microsoft. Takes effect after PBrowser restarts.",
            settings => settings.CustomCrashReportingEnabled, (settings, value) => settings.CustomCrashReportingEnabled = value);
        engineRows.Add(Row("Scroll bar style", "Choose the default browser scroll bars or the Windows 11 Fluent overlay scroll bars. Takes effect after PBrowser restarts.", _scrollBarStyleCombo));
        panel.Children.Add(Group("Engine (restart required)", engineRows.ToArray()));

        var pageRows = new List<UIElement>();
        AddToggle(pageRows, "Browser shortcut keys inside pages", "Let WebView2 handle its own shortcut keys, such as F5, Ctrl+P, and Ctrl+F. When off, PBrowser handles browser shortcuts.",
            settings => settings.BrowserAcceleratorKeysEnabled, (settings, value) => settings.BrowserAcceleratorKeysEnabled = value);
        AddToggle(pageRows, "Page context menus", "Show the WebView2 context menu when you right-click a page, including Inspect.",
            settings => settings.DefaultContextMenusEnabled, (settings, value) => settings.DefaultContextMenusEnabled = value);
        AddToggle(pageRows, "JavaScript dialogs", "Show alert, confirm, and prompt dialogs from pages.",
            settings => settings.ScriptDialogsEnabled, (settings, value) => settings.ScriptDialogsEnabled = value);
        AddToggle(pageRows, "Built-in error pages", "Show the engine error page when a page fails to load.",
            settings => settings.BuiltInErrorPageEnabled, (settings, value) => settings.BuiltInErrorPageEnabled = value);
        AddToggle(pageRows, "JavaScript", "Allow pages to run JavaScript. Applies to new page loads.",
            settings => settings.ScriptEnabled, (settings, value) => settings.ScriptEnabled = value);
        AddToggle(pageRows, "Web messages", "Allow pages to send messages to PBrowser. The keyboard shortcut and media features use these messages.",
            settings => settings.WebMessageEnabled, (settings, value) => settings.WebMessageEnabled = value);
        AddToggle(pageRows, "Pinch zoom", "Let touch gestures zoom the page.",
            settings => settings.PinchZoomEnabled, (settings, value) => settings.PinchZoomEnabled = value);
        AddToggle(pageRows, "Zoom control", "Allow page zoom with Ctrl+plus, Ctrl+minus, and Ctrl+0.",
            settings => settings.ZoomControlEnabled, (settings, value) => settings.ZoomControlEnabled = value);
        AddToggle(pageRows, "Swipe navigation", "Let touch swipes go back and forward.",
            settings => settings.SwipeNavigationEnabled, (settings, value) => settings.SwipeNavigationEnabled = value);
        AddToggle(pageRows, "Status bar inside pages", "Show the WebView2 link status bar when you hover over a link.",
            settings => settings.StatusBarEnabled, (settings, value) => settings.StatusBarEnabled = value);
        AddToggle(pageRows, "Non-client region support", "Let pages use the app-region CSS style for draggable page areas. Applies to new page loads.",
            settings => settings.NonClientRegionSupportEnabled, (settings, value) => settings.NonClientRegionSupportEnabled = value);
        panel.Children.Add(Group("Page behavior", pageRows.ToArray()));

        var formRows = new List<UIElement>();
        AddToggle(formRows, "General autofill", "Save and fill form entries such as names, addresses, and emails.",
            settings => settings.GeneralAutofillEnabled, (settings, value) => settings.GeneralAutofillEnabled = value);
        AddToggle(formRows, "Password autosave", "Offer to save passwords that you type on pages.",
            settings => settings.PasswordAutosaveEnabled, (settings, value) => settings.PasswordAutosaveEnabled = value);
        AddToggle(formRows, "SmartScreen", "Check pages and downloads against Microsoft Defender SmartScreen.",
            settings => settings.ReputationCheckingRequired, (settings, value) => settings.ReputationCheckingRequired = value);
        AddToggle(formRows, "Service worker WebView APIs", "Give the profile's new service workers access to the chrome.webview APIs.",
            settings => settings.ServiceWorkerWebViewApisEnabled, (settings, value) => settings.ServiceWorkerWebViewApisEnabled = value);
        panel.Children.Add(Group("Forms and security", formRows.ToArray()));

        var devRows = new List<UIElement>();
        AddToggle(devRows, "Developer tools", "Allow developer tools to open from F12, Ctrl+Shift+J, the menu, and the page context menu.",
            settings => settings.DevToolsEnabled, (settings, value) => settings.DevToolsEnabled = value);
        AddToggle(devRows, "Host objects", "Allow pages to access host objects added by the app. PBrowser does not add host objects.",
            settings => settings.HostObjectsAllowed, (settings, value) => settings.HostObjectsAllowed = value);
        panel.Children.Add(Group("Developer", devRows.ToArray()));

        panel.Children.Add(Fluent.Caption("Page flags apply to open web tabs as soon as you change them, except flags that say they apply to new page loads. Engine flags apply after PBrowser restarts. To open this page again, type pbrowser://flags in the address bar.", wrap: true));
        return panel;
    }

    // ------------------------------------------------------------------
    // About
    // ------------------------------------------------------------------

    private StackPanel BuildAboutSection()
    {
        var panel = new StackPanel { Spacing = 18 };
        panel.Children.Add(Header("About", "Version information for PBrowser and the components it uses."));

        var openDataFolderButton = Fluent.SecondaryButton("Open folder", (_, _) => OpenDataFolder(), glyph: "\uE8B7");

        var engineStatus = new StackPanel { Spacing = 2 };
        engineStatus.Children.Add(_runtimeText);
        engineStatus.Children.Add(_updateStatusText);

        var appUpdateStatus = new StackPanel { Spacing = 2 };
        appUpdateStatus.Children.Add(_appUpdateStatusText);
        panel.Children.Add(Group("PBrowser",
            ValueRow("PBrowser", "A Windows-native Chromium browser built with WinUI 3 and the Edge WebView2 engine.", _appVersionText),
            Row("PBrowser updates", "Check GitHub releases for a newer PBrowser version and install it automatically.", _checkAppUpdatesButton, appUpdateStatus),
            Row("Chromium engine", "Pages render with the Chromium-based Microsoft Edge WebView2 runtime.", _checkUpdatesButton, engineStatus),
            ValueRow("Windows", "The version of Windows that PBrowser is running on.", _windowsText),
            ValueRow(".NET runtime", "The .NET runtime that runs PBrowser.", _dotnetText),
            ValueRow("Process architecture", "The CPU architecture of this PBrowser process.", _architectureText),
            ValueRow("Window material", "The backdrop that is active for this window.", _materialText),
            Row("Data folder", "Settings, profiles, history, bookmarks, downloads, and WebView2 data are kept here.", openDataFolderButton, _dataFolderText)));
        return panel;
    }

    // ------------------------------------------------------------------
    // Events and saving
    // ------------------------------------------------------------------

    private static Windows.UI.Color ParseHexColor(string? hex)
    {
        var value = (hex ?? "").Trim();
        if (value.StartsWith("#", StringComparison.Ordinal))
            value = value[1..];
        if (value.Length == 6)
            value = "FF" + value;
        if (value.Length != 8)
            return Windows.UI.Color.FromArgb(255, 0, 120, 212);
        if (!uint.TryParse(value, System.Globalization.NumberStyles.HexNumber, System.Globalization.CultureInfo.InvariantCulture, out var parsed))
            return Windows.UI.Color.FromArgb(255, 0, 120, 212);
        return Windows.UI.Color.FromArgb(
            (byte)((parsed >> 24) & 0xFF),
            (byte)((parsed >> 16) & 0xFF),
            (byte)((parsed >> 8) & 0xFF),
            (byte)(parsed & 0xFF));
    }

    private void WireEvents()
    {
        _historyToggle.Toggled += async (_, _) =>
        {
            if (_loading) return;
            var value = _historyToggle.IsOn;
            await SaveAsync(settings => settings.SaveHistory = value);
        };
        _memorySaverToggle.Toggled += async (_, _) =>
        {
            if (_loading) return;
            var value = _memorySaverToggle.IsOn;
            await SaveAsync(settings => settings.MemorySaver = value);
        };
        _autoUpdateToggle.Toggled += async (_, _) =>
        {
            if (_loading) return;
            var value = _autoUpdateToggle.IsOn;
            await SaveAsync(settings => settings.AutoUpdateChromium = value);
        };
        _autoUpdateAppToggle.Toggled += async (_, _) =>
        {
            if (_loading) return;
            var value = _autoUpdateAppToggle.IsOn;
            await SaveAsync(settings => settings.AutoUpdateApp = value);
        };
        _themeCombo.SelectionChanged += async (_, _) =>
        {
            if (_loading || _themeCombo.SelectedItem is not string theme) return;
            await SaveAsync(settings => settings.Theme = theme);
        };
        _materialToggle.Toggled += async (_, _) =>
        {
            if (_loading) return;
            var value = _materialToggle.IsOn;
            await SaveAsync(settings => settings.UseMica = value);
        };
        _pageFrameToggle.Toggled += async (_, _) =>
        {
            if (_loading) return;
            var value = _pageFrameToggle.IsOn;
            await SaveAsync(settings => settings.ShowPageFrame = value);
        };
        _bookmarksToggle.Toggled += async (_, _) =>
        {
            if (_loading) return;
            var value = _bookmarksToggle.IsOn;
            await SaveAsync(settings => settings.ShowBookmarksBar = value);
        };
        _sidebarToggle.Toggled += async (_, _) =>
        {
            if (_loading) return;
            var value = _sidebarToggle.IsOn;
            await SaveAsync(settings => settings.ShowSidebar = value);
        };
        _sidebarPositionCombo.SelectionChanged += async (_, _) =>
        {
            if (_loading || _sidebarPositionCombo.SelectedItem is not string position) return;
            await SaveAsync(settings => settings.SidebarPosition = position);
        };
        _startupNewTabRadio.Checked += async (_, _) => await SaveStartupBehaviorAsync(BrowserSettings.StartupNewTab);
        _startupContinueRadio.Checked += async (_, _) => await SaveStartupBehaviorAsync(BrowserSettings.StartupContinue);
        _startupOpenPageRadio.Checked += async (_, _) =>
        {
            await SaveStartupBehaviorAsync(BrowserSettings.StartupOpenPage);
            if (!_loading && _startupOpenPageRadio.IsChecked == true)
                _startupUrlBox.Focus(FocusState.Programmatic);
        };
        _startupUrlBox.LostFocus += async (_, _) => await SaveStartupUrlAsync();
        _startupUrlBox.KeyDown += async (_, e) =>
        {
            if (e.Key == Windows.System.VirtualKey.Enter)
            {
                e.Handled = true;
                await SaveStartupUrlAsync();
            }
        };
        _languageCombo.SelectionChanged += async (_, _) =>
        {
            if (_loading) return;
            var index = _languageCombo.SelectedIndex;
            var code = index <= 0 ? LanguageCatalog.SystemCode : LanguageCatalog.All[Math.Min(index - 1, LanguageCatalog.All.Count - 1)].Code;
            await SaveAsync(settings => settings.PreferredLanguage = code);
        };
        _forceDarkModeToggle.Toggled += async (_, _) =>
        {
            if (_loading) return;
            var value = _forceDarkModeToggle.IsOn;
            await SaveAsync(settings => settings.ForceDarkMode = value);
        };
        _disableHardwareAccelerationToggle.Toggled += async (_, _) =>
        {
            if (_loading) return;
            var value = _disableHardwareAccelerationToggle.IsOn;
            await SaveAsync(settings => settings.DisableHardwareAcceleration = value);
        };
        _trackingPreventionCombo.SelectionChanged += async (_, _) =>
        {
            if (_loading || _trackingPreventionCombo.SelectedItem is not string level) return;
            await SaveAsync(settings => settings.TrackingPreventionLevel = level);
        };
        _scrollBarStyleCombo.SelectionChanged += async (_, _) =>
        {
            if (_loading || _scrollBarStyleCombo.SelectedItem is not string style) return;
            var value = style == "Fluent overlay" ? "FluentOverlay" : "Default";
            await SaveAsync(settings => settings.ScrollBarStyle = value);
        };
        _accentModeCombo.SelectionChanged += async (_, _) =>
        {
            if (_loading || _accentModeCombo.SelectedItem is not string mode) return;
            var useSystem = mode == "System";
            await SaveAsync(settings =>
            {
                settings.UseSystemAccentColor = useSystem;
                if (useSystem)
                    settings.AccentColor = "";
                else if (string.IsNullOrWhiteSpace(settings.AccentColor))
                    settings.AccentColor = "#0078D4";
            });
            Palette.ApplyAccentSetting(useSystem, useSystem ? null : _accentColorBox.Text);
            _accentColorBox.IsEnabled = !useSystem;
            _colorPicker.IsEnabled = !useSystem;
            _presetColorsPanel.Opacity = useSystem ? 0.4 : 1.0;
            _customColourPanel.Visibility = useSystem ? Visibility.Collapsed : Visibility.Visible;
            if (!useSystem && string.IsNullOrWhiteSpace(_accentColorBox.Text))
                _accentColorBox.Text = "#0078D4";
        };
        _accentColorBox.LostFocus += async (_, _) =>
        {
            if (_loading) return;
            var hex = _accentColorBox.Text.Trim();
            await SaveAsync(settings => settings.AccentColor = hex);
            Palette.ApplyAccentSetting(_context.Services.Settings.Current.UseSystemAccentColor, _context.Services.Settings.Current.AccentColor);
        };
        _colorPicker.ColorChanged += async (_, _) =>
        {
            if (_loading) return;
            var hex = $"#{_colorPicker.Color.R:X2}{_colorPicker.Color.G:X2}{_colorPicker.Color.B:X2}";
            _accentColorBox.Text = hex;
            await SaveAsync(settings => settings.AccentColor = hex);
            Palette.ApplyAccentSetting(_context.Services.Settings.Current.UseSystemAccentColor, _context.Services.Settings.Current.AccentColor);
        };
    }

    private async Task SaveStartupBehaviorAsync(string behavior)
    {
        if (_loading)
            return;
        _startupUrlBox.IsEnabled = behavior == BrowserSettings.StartupOpenPage;
        if (_context.Services.Settings.Current.StartupBehavior == behavior)
            return;
        await SaveAsync(settings => settings.StartupBehavior = behavior);
    }

    private async Task SaveStartupUrlAsync()
    {
        if (_loading || !_startupUrlBox.IsEnabled)
            return;

        var text = _startupUrlBox.Text.Trim();
        if (text.Length == 0)
        {
            if (_context.Services.Settings.Current.StartupUrl.Length > 0)
                await SaveAsync(settings => settings.StartupUrl = "");
            return;
        }

        if (!UrlHelper.TryNormalizeSiteUrl(text, out var normalized))
        {
            _context.Notify("Enter a full web address, for example https://example.com.", NoticeKind.Warning);
            _startupUrlBox.Text = _context.Services.Settings.Current.StartupUrl;
            return;
        }

        if (string.Equals(_context.Services.Settings.Current.StartupUrl, normalized, StringComparison.OrdinalIgnoreCase))
            return;
        var value = normalized;
        await SaveAsync(settings => settings.StartupUrl = value, "Startup page saved");
    }

    private async Task SaveAsync(Action<BrowserSettings> change, string? notice = null)
    {
        try
        {
            var updated = SettingsStore.Clone(_context.Services.Settings.Current);
            change(updated);
            await _context.Services.Settings.SaveAsync(updated);
            _context.SettingsChanged();
            Refresh();
            if (notice is not null)
                _context.Notify(notice, NoticeKind.Success);
        }
        catch (Exception ex)
        {
            _context.Notify("Could not save settings: " + ex.Message, NoticeKind.Error);
            Refresh();
        }
    }

    private async Task CheckForUpdatesAsync()
    {
        if (_checkingUpdates)
            return;
        _checkingUpdates = true;
        _checkUpdatesButton.IsEnabled = false;
        _updateStatusText.Text = "Checking for updates…";
        try
        {
            await _context.CheckForChromiumUpdatesAsync();
        }
        catch (Exception ex)
        {
            _context.Notify("Could not check for Chromium engine updates: " + ex.Message, NoticeKind.Error);
        }
        finally
        {
            _checkingUpdates = false;
            _checkUpdatesButton.IsEnabled = true;
            Refresh();
        }
    }

    private async Task CheckForAppUpdatesAsync()
    {
        if (_checkingAppUpdates)
            return;
        _checkingAppUpdates = true;
        _checkAppUpdatesButton.IsEnabled = false;
        _appUpdateStatusText.Text = "Checking for updates…";
        try
        {
            await _context.CheckForAppUpdatesAsync();
        }
        catch (Exception ex)
        {
            _context.Notify("Could not check for PBrowser updates: " + ex.Message, NoticeKind.Error);
        }
        finally
        {
            _checkingAppUpdates = false;
            _checkAppUpdatesButton.IsEnabled = true;
            Refresh();
        }
    }

    private async Task ShowClearDialogAsync()
    {
        var xamlRoot = _context.GetXamlRoot();
        if (xamlRoot is null)
            return;

        var history = new CheckBox { Content = "Browsing history", IsChecked = true };
        var downloads = new CheckBox { Content = "Download records (downloaded files stay on disk)", IsChecked = true };
        var siteData = new CheckBox { Content = "Cookies and cached site data", IsChecked = true };

        var panel = new StackPanel { Spacing = 12, MinWidth = 360 };
        panel.Children.Add(Fluent.Text("Choose what to remove. Bookmarks, settings, and profiles are kept.", 13, null, Palette.TextSecondary, wrap: true));
        panel.Children.Add(history);
        panel.Children.Add(downloads);
        panel.Children.Add(siteData);

        var dialog = new ContentDialog
        {
            XamlRoot = xamlRoot,
            Title = "Clear browsing data",
            Content = panel,
            PrimaryButtonText = "Clear data",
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

        var clearHistory = history.IsChecked == true;
        var clearDownloads = downloads.IsChecked == true;
        var clearSiteData = siteData.IsChecked == true;
        if (!clearHistory && !clearDownloads && !clearSiteData)
        {
            _context.Notify("Nothing was selected, so nothing was cleared.", NoticeKind.Informational);
            return;
        }

        try
        {
            await _context.ClearBrowsingDataAsync(clearHistory, clearDownloads, clearSiteData);
            _context.Notify("Selected browsing data cleared", NoticeKind.Success);
        }
        catch (Exception ex)
        {
            _context.Notify("Could not clear browsing data: " + ex.Message, NoticeKind.Error);
        }
    }

    private async Task ShowResetBrowserDialogAsync()
    {
        var xamlRoot = _context.GetXamlRoot();
        if (xamlRoot is null)
            return;

        var dialog = new ContentDialog
        {
            XamlRoot = xamlRoot,
            Title = "Reset browser?",
            Content = "This removes all bookmarks, history, downloads, site data, and settings. This cannot be undone.",
            PrimaryButtonText = "Reset",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Close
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

        try
        {
            foreach (var profile in _context.Services.Settings.Current.Profiles.ToList())
            {
                await _context.Services.GetBookmarks(profile.Id).ClearAsync();
                await _context.Services.GetHistory(profile.Id).ClearAsync();
            }
            await _context.Services.Downloads.ClearAsync();
            _context.Services.SitePermissions.ClearAll();
            _context.Services.Sessions.Clear();
            _context.Services.Favicons.ClearAll();
            _context.Services.ExtensionFolders.ClearAll();
            await _context.Services.Settings.ResetAsync();
            await _context.ClearBrowsingDataAsync(true, true, true);
            _context.Notify("Browser reset. Restart PBrowser to finish.", NoticeKind.Success);
        }
        catch (Exception ex)
        {
            _context.Notify("Could not reset browser: " + ex.Message, NoticeKind.Error);
        }
    }

    private void OpenDataFolder()
    {
        try
        {
            Directory.CreateDirectory(_context.Services.Paths.Root);
            Process.Start(new ProcessStartInfo("explorer.exe", $"\"{_context.Services.Paths.Root}\"") { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            _context.Notify("Could not open the data folder: " + ex.Message, NoticeKind.Error);
        }
    }

    private static int LanguageIndex(string? code)
    {
        var normalized = LanguageCatalog.Normalize(code);
        if (normalized.Length == 0)
            return 0;
        for (var i = 0; i < LanguageCatalog.All.Count; i++)
        {
            if (LanguageCatalog.All[i].Code == normalized)
                return i + 1;
        }
        return 0;
    }
}
