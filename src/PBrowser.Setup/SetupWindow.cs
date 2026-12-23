using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shell;
using Microsoft.Win32;

namespace PBrowser.Setup;

/// <summary>
/// Modern Mica-style setup window. Uses the built-in WPF Fluent theme and its
/// DWM Mica backdrop on Windows 11 22H2+, with a solid fallback on older Windows.
/// </summary>
internal sealed class SetupWindow : Window
{
    private static readonly FontFamily UiFont = new("Segoe UI Variable Text, Segoe UI");
    private static readonly FontFamily IconFont = new("Segoe Fluent Icons, Segoe MDL2 Assets");

    private readonly string _version = InstallEngine.Version;
    private readonly bool _payloadAvailable = InstallEngine.HasEmbeddedPayload;
    private readonly bool _isDark;
    private readonly SolidColorBrush _textPrimary;
    private readonly SolidColorBrush _textSecondary;
    private readonly SolidColorBrush _textTertiary;
    private readonly SolidColorBrush _card;
    private readonly SolidColorBrush _stroke;
    private readonly SolidColorBrush _input;
    private readonly SolidColorBrush _windowFallback;
    private readonly SolidColorBrush _accent;
    private readonly SolidColorBrush _danger;
    private readonly SolidColorBrush _warning;

    private readonly Grid _pageHost = new();
    private Grid _pageWelcome = null!;
    private Grid _pageProgress = null!;
    private Grid _pageDone = null!;
    private Grid _pageError = null!;

    private TextBox _pathBox = null!;
    private CheckBox _desktopCheck = null!;
    private CheckBox _launchCheck = null!;
    private CheckBox _doneLaunchCheck = null!;
    private TextBlock _welcomeNote = null!;
    private TextBlock _progressStatus = null!;
    private TextBlock _progressPercent = null!;
    private ProgressBar _progressBar = null!;
    private TextBlock _doneTitle = null!;
    private TextBlock _doneText = null!;
    private TextBlock _donePath = null!;
    private TextBlock _doneWarnings = null!;
    private TextBlock _errorText = null!;

    private Button _installButton = null!;
    private Button _browseButton = null!;
    private Button _cancelWelcomeButton = null!;
    private Button _cancelProgressButton = null!;
    private Button _backButton = null!;
    private Button _closeErrorButton = null!;
    private Button _finishButton = null!;

    private CancellationTokenSource? _cts;
    private InstallResult? _result;
    private bool _isBusy;
    private bool _closeRequested;

    public SetupWindow()
    {
        _isDark = Native.IsDarkTheme();
        _textPrimary = MakeBrush(255,
            _isDark ? (byte)255 : (byte)26,
            _isDark ? (byte)255 : (byte)26,
            _isDark ? (byte)255 : (byte)26);
        _textSecondary = MakeBrush(255,
            _isDark ? (byte)197 : (byte)90,
            _isDark ? (byte)255 : (byte)90,
            _isDark ? (byte)255 : (byte)90);
        _textTertiary = MakeBrush(255,
            _isDark ? (byte)140 : (byte)112,
            _isDark ? (byte)255 : (byte)112,
            _isDark ? (byte)255 : (byte)112);
        _card = _isDark ? MakeBrush(26, 255, 255, 255) : MakeBrush(190, 255, 255, 255);
        _stroke = _isDark ? MakeBrush(34, 255, 255, 255) : MakeBrush(28, 0, 0, 0);
        _input = _isDark ? MakeBrush(34, 255, 255, 255) : MakeBrush(225, 255, 255, 255);
        _windowFallback = _isDark ? MakeBrush(255, 32, 32, 32) : MakeBrush(255, 243, 243, 243);
        _accent = MakeBrush(255, 0, 120, 212);
        _danger = _isDark ? MakeBrush(255, 255, 153, 164) : MakeBrush(255, 196, 43, 28);
        _warning = _isDark ? MakeBrush(255, 252, 225, 0) : MakeBrush(255, 157, 93, 0);

        Title = "PBrowser Setup";
        Width = 860;
        Height = 590;
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        AllowsTransparency = false;
        Background = Brushes.Transparent;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        UseLayoutRounding = true;
        SnapsToDevicePixels = true;
        FontFamily = UiFont;
        TextOptions.SetTextFormattingMode(this, TextFormattingMode.Display);
        try
        {
            // Use the same 64 px logo as the title bar, so the window and
            // taskbar icon show the current logo at a crisp size.
            Icon = new BitmapImage(new Uri("pack://application:,,,/PBrowserSetup;component/Assets/PBrowserIcon64.png"));
        }
        catch
        {
            // The executable icon is still used when the bitmap cannot be loaded.
        }

        // GlassFrameThickness must stay -1 so DWM keeps drawing Mica behind
        // the transparent window and keeps the native shadow and rounded frame.
        WindowChrome.SetWindowChrome(this, new WindowChrome
        {
            CaptionHeight = 0,
            ResizeBorderThickness = new Thickness(0),
            GlassFrameThickness = new Thickness(-1),
            NonClientFrameEdges = NonClientFrameEdges.None,
            CornerRadius = new CornerRadius(0),
            UseAeroCaptionButtons = false
        });

        SourceInitialized += (_, _) => Native.ApplyWindowAttributes(this);
        Content = BuildRoot();
        Loaded += OnLoaded;
    }

    private static SolidColorBrush MakeBrush(byte a, byte r, byte g, byte b)
    {
        var brush = new SolidColorBrush(Color.FromArgb(a, r, g, b));
        brush.Freeze();
        return brush;
    }

    private static BitmapImage LoadImage(string resourceName)
    {
        var image = new BitmapImage();
        image.BeginInit();
        image.UriSource = new Uri("pack://application:,,,/PBrowserSetup;component/Assets/" + resourceName, UriKind.Absolute);
        image.CacheOption = BitmapCacheOption.OnLoad;
        image.EndInit();
        image.Freeze();
        return image;
    }

    // ------------------------------------------------------------------
    // Window chrome and layout
    // ------------------------------------------------------------------

    private UIElement BuildRoot()
    {
        var grid = new Grid();

        // Solid background only where the WPF Fluent theme cannot request Mica.
        var fallback = new Border
        {
            Background = _windowFallback,
            Visibility = Native.SupportsMica ? Visibility.Collapsed : Visibility.Visible
        };
        grid.Children.Add(fallback);

        var layout = new Grid();
        layout.RowDefinitions.Add(new RowDefinition { Height = new GridLength(40) });
        layout.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        layout.Children.Add(BuildTitleBar());

        var content = new Grid();
        content.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(292) });
        content.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var hero = BuildHeroPanel();
        hero.Margin = new Thickness(24, 0, 0, 24);
        Grid.SetColumn(hero, 0);
        content.Children.Add(hero);

        _pageHost.Margin = new Thickness(28, 8, 28, 24);
        Grid.SetColumn(_pageHost, 1);
        content.Children.Add(_pageHost);

        _pageWelcome = BuildWelcomePage();
        _pageProgress = BuildProgressPage();
        _pageDone = BuildDonePage();
        _pageError = BuildErrorPage();
        foreach (var page in new[] { _pageWelcome, _pageProgress, _pageDone, _pageError })
        {
            page.Visibility = Visibility.Collapsed;
            _pageHost.Children.Add(page);
        }
        ShowPage(_pageWelcome);

        Grid.SetRow(content, 1);
        layout.Children.Add(content);
        grid.Children.Add(layout);

        return new Border
        {
            Child = grid,
            Background = Brushes.Transparent,
            BorderBrush = _stroke,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(Native.IsWindows11 ? 8 : 0),
            ClipToBounds = true
        };
    }

    private UIElement BuildTitleBar()
    {
        var bar = new Grid { Background = Brushes.Transparent, Height = 40 };
        bar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        bar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        bar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var left = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(16, 0, 0, 0)
        };
        left.Children.Add(new Image
        {
            Source = LoadImage("PBrowserIcon64.png"),
            Width = 18,
            Height = 18,
            VerticalAlignment = VerticalAlignment.Center
        });
        var title = new TextBlock
        {
            Text = "PBrowser Setup",
            FontSize = 12,
            Foreground = _textSecondary,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(9, 0, 0, 0)
        };
        left.Children.Add(title);
        bar.Children.Add(left);

        var close = new Button
        {
            Content = Glyph("\uE8BB", 10, _textSecondary),
            Width = 46,
            Height = 40,
            Padding = new Thickness(0),
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            ToolTip = "Close"
        };
        close.Click += (_, _) => Close();
        Grid.SetColumn(close, 2);
        bar.Children.Add(close);

        bar.MouseLeftButtonDown += (_, e) =>
        {
            if (e.ButtonState == MouseButtonState.Pressed && e.ClickCount == 1)
            {
                try { DragMove(); } catch { }
            }
        };
        return bar;
    }

    private Border BuildHeroPanel()
    {
        var heroBrush = new LinearGradientBrush
        {
            StartPoint = new Point(0, 0),
            EndPoint = new Point(1, 1)
        };
        heroBrush.GradientStops.Add(new GradientStop(
            Color.FromArgb(_isDark ? (byte)0x5C : (byte)0x30, 0x00, 0x78, 0xD4), 0));
        heroBrush.GradientStops.Add(new GradientStop(
            Color.FromArgb(_isDark ? (byte)0x14 : (byte)0x0A, 0x00, 0x2A, 0x54), 1));
        heroBrush.Freeze();

        var panel = new StackPanel
        {
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(24, 0, 24, 0)
        };

        var logo = new Image
        {
            Source = LoadImage("PBrowserLogo.png"),
            Width = 128,
            Height = 128,
            HorizontalAlignment = HorizontalAlignment.Left
        };
        RenderOptions.SetBitmapScalingMode(logo, BitmapScalingMode.HighQuality);
        panel.Children.Add(logo);

        var name = new TextBlock
        {
            Text = "PBrowser",
            FontSize = 32,
            FontWeight = FontWeights.SemiBold,
            Foreground = _textPrimary,
            Margin = new Thickness(0, 18, 0, 0)
        };
        panel.Children.Add(name);

        var tagline = new TextBlock
        {
            Text = "A fast, Chromium-based browser for Windows with Mica, a password manager, and extensions.",
            FontSize = 13.5,
            Foreground = _textSecondary,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 8, 0, 0)
        };
        panel.Children.Add(tagline);

        var versionPill = new Border
        {
            CornerRadius = new CornerRadius(11),
            Background = _isDark ? MakeBrush(40, 255, 255, 255) : MakeBrush(24, 0, 0, 0),
            Padding = new Thickness(10, 4, 10, 4),
            HorizontalAlignment = HorizontalAlignment.Left,
            Margin = new Thickness(0, 18, 0, 0),
            Child = new TextBlock
            {
                Text = "Version " + _version + " · Windows x64",
                FontSize = 11.5,
                Foreground = _textSecondary
            }
        };
        panel.Children.Add(versionPill);

        var features = new StackPanel { Margin = new Thickness(0, 28, 0, 0) };
        features.Children.Add(FeatureRow("Chromium engine (WebView2)"));
        features.Children.Add(FeatureRow("Encrypted local password vault"));
        features.Children.Add(FeatureRow("Unpacked Chromium extensions"));
        panel.Children.Add(features);

        return new Border
        {
            CornerRadius = new CornerRadius(14),
            Background = heroBrush,
            BorderBrush = _stroke,
            BorderThickness = new Thickness(1),
            Child = panel
        };
    }

    private UIElement FeatureRow(string text)
    {
        var row = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Margin = new Thickness(0, 0, 0, 7)
        };
        row.Children.Add(new System.Windows.Shapes.Ellipse
        {
            Width = 6,
            Height = 6,
            Fill = _accent,
            VerticalAlignment = VerticalAlignment.Center
        });
        row.Children.Add(new TextBlock
        {
            Text = text,
            FontSize = 12,
            Foreground = _textSecondary,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(9, 0, 0, 0)
        });
        return row;
    }

    private TextBlock Glyph(string code, double size, Brush foreground) => new()
    {
        Text = code,
        FontFamily = IconFont,
        FontSize = size,
        Foreground = foreground,
        HorizontalAlignment = HorizontalAlignment.Center,
        VerticalAlignment = VerticalAlignment.Center
    };

    private TextBlock Heading(string text) => new()
    {
        Text = text,
        FontSize = 26,
        FontWeight = FontWeights.SemiBold,
        Foreground = _textPrimary,
        TextWrapping = TextWrapping.Wrap
    };

    private TextBlock Body(string text) => new()
    {
        Text = text,
        FontSize = 13,
        Foreground = _textSecondary,
        TextWrapping = TextWrapping.Wrap
    };

    private Button MakeSecondaryButton(string text) => new()
    {
        Content = text,
        MinWidth = 92,
        Padding = new Thickness(16, 8, 16, 8),
        FontSize = 13,
        FontWeight = FontWeights.Normal
    };

    private void ApplyAccentStyle(Button button)
    {
        if (Application.Current?.TryFindResource("AccentButtonStyle") is Style style)
        {
            button.Style = style;
        }
        else
        {
            button.Background = _accent;
            button.Foreground = Brushes.White;
            button.BorderBrush = _accent;
        }
    }

    private static StackPanel Footer(params FrameworkElement[] children)
    {
        var panel = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Bottom
        };
        foreach (var child in children)
            panel.Children.Add(child);
        return panel;
    }

    // ------------------------------------------------------------------
    // Pages
    // ------------------------------------------------------------------

    private Grid BuildWelcomePage()
    {
        var page = new Grid();
        page.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        page.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        page.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        page.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        page.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        page.Children.Add(Heading("Install PBrowser"));

        var subtitle = Body("Choose where PBrowser is installed, then select Install.");
        subtitle.Margin = new Thickness(0, 6, 0, 0);
        Grid.SetRow(subtitle, 1);
        page.Children.Add(subtitle);

        var stack = new StackPanel();
        var cardBody = new StackPanel();
        cardBody.Children.Add(new TextBlock
        {
            Text = "Installation folder",
            FontSize = 12,
            FontWeight = FontWeights.SemiBold,
            Foreground = _textPrimary
        });

        var pathRow = new Grid { Margin = new Thickness(0, 7, 0, 0) };
        pathRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        pathRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        _pathBox = new TextBox
        {
            Text = InstallEngine.DefaultInstallDirectory,
            IsReadOnly = true,
            IsReadOnlyCaretVisible = false,
            FontSize = 13,
            Height = 34,
            Padding = new Thickness(9, 5, 9, 5),
            VerticalContentAlignment = VerticalAlignment.Center,
            Background = _input,
            Foreground = _textPrimary,
            BorderBrush = _stroke,
            BorderThickness = new Thickness(1)
        };
        pathRow.Children.Add(_pathBox);

        _browseButton = MakeSecondaryButton("Browse…");
        _browseButton.MinWidth = 88;
        _browseButton.Margin = new Thickness(8, 0, 0, 0);
        _browseButton.Click += OnBrowseClick;
        Grid.SetColumn(_browseButton, 1);
        pathRow.Children.Add(_browseButton);
        cardBody.Children.Add(pathRow);

        var hint = new TextBlock
        {
            Text = "PBrowser installs for your Windows account. Administrator rights are not required.",
            FontSize = 11.5,
            Foreground = _textTertiary,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 9, 0, 0)
        };
        cardBody.Children.Add(hint);

        stack.Children.Add(new Border
        {
            Background = _card,
            BorderBrush = _stroke,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(18),
            Margin = new Thickness(0, 20, 0, 0),
            Child = cardBody
        });

        _desktopCheck = new CheckBox
        {
            Content = "Create a desktop shortcut",
            IsChecked = true,
            Foreground = _textPrimary,
            FontSize = 13,
            Margin = new Thickness(1, 18, 0, 0)
        };
        stack.Children.Add(_desktopCheck);

        _launchCheck = new CheckBox
        {
            Content = "Launch PBrowser after installing",
            IsChecked = true,
            Foreground = _textPrimary,
            FontSize = 13,
            Margin = new Thickness(1, 12, 0, 0)
        };
        stack.Children.Add(_launchCheck);

        _welcomeNote = new TextBlock
        {
            FontSize = 12,
            Foreground = _textSecondary,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 16, 0, 0),
            Visibility = Visibility.Collapsed
        };
        stack.Children.Add(_welcomeNote);

        Grid.SetRow(stack, 2);
        page.Children.Add(stack);

        _cancelWelcomeButton = MakeSecondaryButton("Cancel");
        _cancelWelcomeButton.Margin = new Thickness(0, 0, 8, 0);
        _cancelWelcomeButton.Click += (_, _) => Close();

        _installButton = new Button
        {
            Content = "Install",
            IsDefault = true,
            MinWidth = 112,
            Padding = new Thickness(18, 8, 18, 8),
            FontSize = 13,
            FontWeight = FontWeights.SemiBold
        };
        ApplyAccentStyle(_installButton);
        _installButton.Click += OnInstallClick;

        var footer = Footer(_cancelWelcomeButton, _installButton);
        Grid.SetRow(footer, 4);
        page.Children.Add(footer);
        return page;
    }

    private Grid BuildProgressPage()
    {
        var page = new Grid();
        page.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        page.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        page.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        page.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        page.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        page.Children.Add(Heading("Installing PBrowser"));

        var subtitle = Body("PBrowser is being set up for your Windows account.");
        subtitle.Margin = new Thickness(0, 6, 0, 0);
        Grid.SetRow(subtitle, 1);
        page.Children.Add(subtitle);

        var statusRow = new Grid();
        statusRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        statusRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        _progressStatus = new TextBlock
        {
            Text = "Preparing installation…",
            FontSize = 13,
            FontWeight = FontWeights.SemiBold,
            Foreground = _textPrimary,
            TextTrimming = TextTrimming.CharacterEllipsis
        };
        statusRow.Children.Add(_progressStatus);

        _progressPercent = new TextBlock
        {
            Text = "0%",
            FontSize = 13,
            Foreground = _textSecondary,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(12, 0, 0, 0)
        };
        Grid.SetColumn(_progressPercent, 1);
        statusRow.Children.Add(_progressPercent);

        var progressBody = new StackPanel();
        progressBody.Children.Add(statusRow);
        _progressBar = new ProgressBar
        {
            Minimum = 0,
            Maximum = 100,
            Value = 0,
            MinHeight = 6,
            Height = 6,
            Margin = new Thickness(0, 14, 0, 0),
            Foreground = _accent,
            Background = _stroke
        };
        progressBody.Children.Add(_progressBar);
        var detail = new TextBlock
        {
            Text = "Keep this window open while the files are copied. You can cancel before the new files are moved into place.",
            FontSize = 12,
            Foreground = _textSecondary,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 12, 0, 0)
        };
        progressBody.Children.Add(detail);

        var card = new Border
        {
            Background = _card,
            BorderBrush = _stroke,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(18),
            Margin = new Thickness(0, 24, 0, 0),
            Child = progressBody
        };
        Grid.SetRow(card, 2);
        page.Children.Add(card);

        _cancelProgressButton = MakeSecondaryButton("Cancel");
        _cancelProgressButton.Click += (_, _) => CancelInstall();
        var footer = Footer(_cancelProgressButton);
        Grid.SetRow(footer, 4);
        page.Children.Add(footer);
        return page;
    }

    private Grid BuildDonePage()
    {
        var page = new Grid();
        page.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        page.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        page.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        page.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        page.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        page.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var badge = new Border
        {
            Width = 58,
            Height = 58,
            CornerRadius = new CornerRadius(29),
            Background = _accent,
            HorizontalAlignment = HorizontalAlignment.Left,
            Child = Glyph("\uE73E", 24, Brushes.White)
        };
        page.Children.Add(badge);

        _doneTitle = Heading("PBrowser is installed");
        _doneTitle.Margin = new Thickness(0, 18, 0, 0);
        Grid.SetRow(_doneTitle, 1);
        page.Children.Add(_doneTitle);

        _doneText = Body("PBrowser is ready to use. You can start it now or later from the Start menu.");
        _doneText.Margin = new Thickness(0, 8, 0, 0);
        Grid.SetRow(_doneText, 2);
        page.Children.Add(_doneText);

        var infoBody = new StackPanel();
        infoBody.Children.Add(new TextBlock
        {
            Text = "Installed to",
            FontSize = 11.5,
            FontWeight = FontWeights.SemiBold,
            Foreground = _textSecondary
        });
        _donePath = new TextBlock
        {
            FontSize = 12.5,
            Foreground = _textPrimary,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 4, 0, 0)
        };
        infoBody.Children.Add(_donePath);
        _doneWarnings = new TextBlock
        {
            FontSize = 12,
            Foreground = _warning,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 10, 0, 0),
            Visibility = Visibility.Collapsed
        };
        infoBody.Children.Add(_doneWarnings);

        var infoCard = new Border
        {
            Background = _card,
            BorderBrush = _stroke,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(16),
            Margin = new Thickness(0, 20, 0, 0),
            Child = infoBody
        };
        Grid.SetRow(infoCard, 3);
        page.Children.Add(infoCard);

        var doneStack = new StackPanel();
        _doneLaunchCheck = new CheckBox
        {
            Content = "Launch PBrowser now",
            IsChecked = true,
            Foreground = _textPrimary,
            FontSize = 13,
            Margin = new Thickness(1, 16, 0, 0)
        };
        doneStack.Children.Add(_doneLaunchCheck);

        _finishButton = new Button
        {
            Content = "Finish",
            IsDefault = true,
            MinWidth = 112,
            Padding = new Thickness(18, 8, 18, 8),
            FontSize = 13,
            FontWeight = FontWeights.SemiBold,
            Margin = new Thickness(0, 16, 0, 0),
            HorizontalAlignment = HorizontalAlignment.Right
        };
        ApplyAccentStyle(_finishButton);
        _finishButton.Click += OnFinishClick;
        doneStack.Children.Add(_finishButton);

        Grid.SetRow(doneStack, 5);
        page.Children.Add(doneStack);
        return page;
    }

    private Grid BuildErrorPage()
    {
        var page = new Grid();
        page.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        page.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        page.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        page.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        page.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var badge = new Border
        {
            Width = 58,
            Height = 58,
            CornerRadius = new CornerRadius(29),
            Background = _isDark ? MakeBrush(44, 255, 153, 164) : MakeBrush(32, 196, 43, 28),
            HorizontalAlignment = HorizontalAlignment.Left,
            Child = Glyph("\uE783", 24, _danger)
        };
        page.Children.Add(badge);

        var heading = Heading("Installation failed");
        heading.Margin = new Thickness(0, 18, 0, 0);
        Grid.SetRow(heading, 1);
        page.Children.Add(heading);

        _errorText = Body("");
        _errorText.Margin = new Thickness(0, 10, 0, 0);
        Grid.SetRow(_errorText, 2);
        page.Children.Add(_errorText);

        _closeErrorButton = MakeSecondaryButton("Close");
        _closeErrorButton.Margin = new Thickness(0, 0, 8, 0);
        _closeErrorButton.Click += (_, _) => Close();

        _backButton = new Button
        {
            Content = "Back",
            IsDefault = true,
            MinWidth = 100,
            Padding = new Thickness(18, 8, 18, 8),
            FontSize = 13,
            FontWeight = FontWeights.SemiBold
        };
        ApplyAccentStyle(_backButton);
        _backButton.Click += (_, _) => ShowWelcomePage(null);

        var footer = Footer(_closeErrorButton, _backButton);
        Grid.SetRow(footer, 4);
        page.Children.Add(footer);
        return page;
    }

    // ------------------------------------------------------------------
    // Behavior
    // ------------------------------------------------------------------

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (!_payloadAvailable)
        {
            _installButton.IsEnabled = false;
            ShowWelcomeNote(
                "This setup file does not contain the PBrowser payload. Build the installer with build-installer.ps1 on Windows.",
                warning: true);
            return;
        }

        if (InstallEngine.TryGetInstalledVersion(out var installedVersion))
        {
            _pathBox.Text = InstallEngine.GetExistingInstallDirectory();
            _installButton.Content = "Update";
            var current = string.IsNullOrWhiteSpace(installedVersion) ? "an earlier version" : installedVersion;
            ShowWelcomeNote(
                $"PBrowser {current} is already installed. Select Update to replace it with version {_version}. Your bookmarks, history, passwords, and settings stay in place.",
                warning: false);
            return;
        }

        _pathBox.Text = InstallEngine.DefaultInstallDirectory;
        _installButton.Focus();
    }

    private void OnBrowseClick(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog
        {
            Title = "Choose an installation folder",
            InitialDirectory = Directory.Exists(_pathBox.Text)
                ? _pathBox.Text
                : Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData)
        };
        if (dialog.ShowDialog(this) == true && !string.IsNullOrWhiteSpace(dialog.FolderName))
            _pathBox.Text = dialog.FolderName;
    }

    private async void OnInstallClick(object sender, RoutedEventArgs e)
    {
        if (_isBusy || !_payloadAvailable)
            return;

        var options = new InstallOptions
        {
            InstallDirectory = _pathBox.Text,
            CreateDesktopShortcut = _desktopCheck.IsChecked == true,
            LaunchAfterInstall = _launchCheck.IsChecked == true
        };

        _closeRequested = false;
        _isBusy = true;
        SetWelcomeEnabled(false);
        _progressBar.Value = 0;
        _progressPercent.Text = "0%";
        _progressStatus.Text = "Preparing installation…";
        _cancelProgressButton.IsEnabled = true;
        ShowPage(_pageProgress);

        _cts?.Dispose();
        _cts = new CancellationTokenSource();
        var progress = new Progress<InstallProgress>(p =>
        {
            _progressBar.Value = p.Percent;
            _progressPercent.Text = p.Percent + "%";
            _progressStatus.Text = p.Status;
        });

        try
        {
            var result = await InstallEngine.InstallAsync(options, progress, _cts.Token);
            _result = result;
            _isBusy = false;

            _doneTitle.Text = $"PBrowser {_version} is installed";
            _donePath.Text = result.InstallDirectory;
            _doneWarnings.Text = result.Warnings.Count == 0
                ? ""
                : "Some optional steps did not finish:\n• " + string.Join("\n• ", result.Warnings);
            _doneWarnings.Visibility = result.Warnings.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
            _doneText.Text = "PBrowser is ready to use. You can start it now or later from the Start menu.";
            _doneText.Foreground = _textSecondary;
            _doneLaunchCheck.IsChecked = options.LaunchAfterInstall;

            ShowPage(_pageDone);
            _finishButton.Focus();
        }
        catch (OperationCanceledException)
        {
            _isBusy = false;
            if (_closeRequested)
            {
                Close();
                return;
            }
            ShowWelcomePage("Installation was cancelled. No changes were made.");
            _installButton.Focus();
        }
        catch (Exception ex)
        {
            _isBusy = false;
            _errorText.Text = ex.Message;
            ShowPage(_pageError);
            _backButton.Focus();
        }
        finally
        {
            _cts?.Dispose();
            _cts = null;
            SetWelcomeEnabled(true);
        }
    }

    private void OnFinishClick(object sender, RoutedEventArgs e)
    {
        if (_result is not null && _doneLaunchCheck.IsChecked == true)
        {
            try
            {
                Process.Start(new ProcessStartInfo(_result.ExecutablePath)
                {
                    WorkingDirectory = _result.InstallDirectory,
                    UseShellExecute = true
                });
            }
            catch (Exception ex)
            {
                _doneText.Text = "PBrowser could not be started: " + ex.Message + "\nYou can start it from the Start menu.";
                _doneText.Foreground = _warning;
                return;
            }
        }
        Close();
    }

    private void CancelInstall()
    {
        if (!_isBusy)
            return;
        _closeRequested = false;
        _cancelProgressButton.IsEnabled = false;
        _progressStatus.Text = "Cancelling…";
        _cts?.Cancel();
    }

    private void SetWelcomeEnabled(bool enabled)
    {
        _pathBox.IsEnabled = enabled;
        _browseButton.IsEnabled = enabled;
        _desktopCheck.IsEnabled = enabled;
        _launchCheck.IsEnabled = enabled;
        _cancelWelcomeButton.IsEnabled = enabled;
        _installButton.IsEnabled = enabled && _payloadAvailable;
    }

    private void ShowWelcomeNote(string? note, bool warning)
    {
        if (string.IsNullOrWhiteSpace(note))
        {
            _welcomeNote.Text = "";
            _welcomeNote.Visibility = Visibility.Collapsed;
            return;
        }
        _welcomeNote.Text = note;
        _welcomeNote.Foreground = warning ? _warning : _textSecondary;
        _welcomeNote.Visibility = Visibility.Visible;
    }

    private void ShowWelcomePage(string? note)
    {
        ShowPage(_pageWelcome);
        ShowWelcomeNote(note, warning: false);
    }

    private void ShowPage(Grid page)
    {
        foreach (UIElement child in _pageHost.Children)
        {
            if (child is Grid grid)
                grid.Visibility = ReferenceEquals(grid, page) ? Visibility.Visible : Visibility.Collapsed;
        }
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        if (_isBusy)
        {
            e.Cancel = true;
            _closeRequested = true;
            _cancelProgressButton.IsEnabled = false;
            _progressStatus.Text = "Cancelling…";
            _cts?.Cancel();
            return;
        }
        base.OnClosing(e);
    }

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            if (_isBusy)
            {
                CancelInstall();
                e.Handled = true;
            }
            else if (_pageProgress.Visibility != Visibility.Visible)
            {
                Close();
                e.Handled = true;
            }
        }
        base.OnPreviewKeyDown(e);
    }
}
