using Microsoft.UI;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using PBrowser.Core.Services;
using Windows.UI;
using Brush = Microsoft.UI.Xaml.Media.Brush;
using FontWeight = Windows.UI.Text.FontWeight;

namespace PBrowser.Ui;

/// <summary>Small builders that keep the code-only WinUI views consistent.</summary>
public static class Fluent
{
    // Segoe Fluent Icons ships with Windows 11. Windows 10 has the same core glyphs in MDL2 Assets.
    public static FontFamily IconFont { get; } = new(
        Environment.OSVersion.Version.Build >= 22000 ? "Segoe Fluent Icons" : "Segoe MDL2 Assets");

    private static readonly Color[] TileColors =
    {
        Color.FromArgb(255, 0, 120, 212),
        Color.FromArgb(255, 118, 96, 190),
        Color.FromArgb(255, 3, 131, 135),
        Color.FromArgb(255, 202, 80, 16),
        Color.FromArgb(255, 73, 130, 5),
        Color.FromArgb(255, 194, 57, 179),
        Color.FromArgb(255, 0, 99, 177),
        Color.FromArgb(255, 143, 75, 0)
    };

    public static FontIcon Icon(string glyph, double size = 16, Brush? foreground = null) => new()
    {
        Glyph = glyph,
        FontSize = size,
        FontFamily = IconFont,
        Foreground = foreground ?? Palette.TextPrimary,
        HorizontalAlignment = HorizontalAlignment.Center,
        VerticalAlignment = VerticalAlignment.Center
    };

    public static TextBlock Text(
        string text,
        double size = 14,
        FontWeight? weight = null,
        Brush? foreground = null,
        bool wrap = false,
        bool ellipsis = false)
    {
        var block = new TextBlock
        {
            Text = text,
            FontSize = size,
            FontWeight = weight ?? FontWeights.Normal,
            Foreground = foreground ?? Palette.TextPrimary,
            TextWrapping = wrap ? TextWrapping.Wrap : TextWrapping.NoWrap,
            VerticalAlignment = VerticalAlignment.Center
        };
        if (ellipsis && !wrap)
            block.TextTrimming = TextTrimming.CharacterEllipsis;
        return block;
    }

    public static TextBlock Strong(string text, double size = 14, Brush? foreground = null, bool wrap = false, bool ellipsis = false) =>
        Text(text, size, FontWeights.SemiBold, foreground, wrap, ellipsis);

    public static TextBlock Caption(string text, bool wrap = false, bool ellipsis = false) =>
        Text(text, 12, FontWeights.Normal, Palette.TextSecondary, wrap, ellipsis);

    public static Border Divider(double marginTop = 0, double marginBottom = 0) => new()
    {
        Height = 1,
        Background = Palette.Divider,
        HorizontalAlignment = HorizontalAlignment.Stretch,
        Margin = new Thickness(0, marginTop, 0, marginBottom)
    };

    public static Border Card(UIElement child, double padding = 16, double radius = 8, Brush? background = null, Brush? border = null) => new()
    {
        Child = child,
        Padding = new Thickness(padding),
        CornerRadius = new CornerRadius(radius),
        Background = background ?? Palette.CardBackground,
        BorderBrush = border ?? Palette.CardStroke,
        BorderThickness = new Thickness(1),
        HorizontalAlignment = HorizontalAlignment.Stretch
    };

    public static Button IconButton(
        string glyph,
        string tooltip,
        RoutedEventHandler onClick,
        double iconSize = 16,
        double width = 34,
        double height = 34,
        double radius = 6,
        Brush? background = null,
        Brush? foreground = null)
    {
        var button = new Button
        {
            Content = Icon(glyph, iconSize, foreground ?? Palette.TextPrimary),
            Width = width,
            Height = height,
            MinWidth = 0,
            MinHeight = 0,
            Padding = new Thickness(0),
            Background = background ?? new SolidColorBrush(Color.FromArgb(0, 0, 0, 0)),
            BorderThickness = new Thickness(0),
            CornerRadius = new CornerRadius(radius),
            HorizontalContentAlignment = HorizontalAlignment.Center,
            VerticalContentAlignment = VerticalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };
        if (!string.IsNullOrEmpty(tooltip))
            ToolTipService.SetToolTip(button, tooltip);
        button.Click += onClick;
        return button;
    }

    /// <summary>
    /// Icon-only toolbar button. It stays transparent in every visual state
    /// (normal, hover, pressed, disabled); only the icon itself gives feedback.
    /// </summary>
    public static Button ToolbarButton(
        UIElement content,
        string tooltip,
        RoutedEventHandler onClick,
        double width = 36,
        double height = 34)
    {
        var transparent = new SolidColorBrush(Color.FromArgb(0, 0, 0, 0));
        var button = new Button
        {
            Content = content,
            Width = width,
            Height = height,
            MinWidth = 0,
            MinHeight = 0,
            Padding = new Thickness(0),
            Background = transparent,
            BorderThickness = new Thickness(0),
            CornerRadius = new CornerRadius(6),
            HorizontalContentAlignment = HorizontalAlignment.Center,
            VerticalContentAlignment = VerticalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };

        // The default Button style paints a background on hover and press.
        // Local resource overrides keep the button icon-only in every state.
        // Keep the button borderless, but show a square highlight on hover/press.
        foreach (var key in new[]
        {
            "ButtonBorderBrush", "ButtonBorderBrushPointerOver", "ButtonBorderBrushPressed", "ButtonBorderBrushDisabled"
        })
        {
            button.Resources[key] = transparent;
        }
        button.Resources["ButtonBackground"] = transparent;
        button.Resources["ButtonBackgroundDisabled"] = transparent;
        button.Resources["ButtonBackgroundPointerOver"] = Palette.TabHover;
        button.Resources["ButtonBackgroundPressed"] = Palette.TabActive;

        button.PointerExited += (_, _) => { if (button.IsEnabled) content.Opacity = 1.0; };
        button.IsEnabledChanged += (_, _) => { content.Opacity = button.IsEnabled ? 1.0 : 0.4; };

        if (!string.IsNullOrEmpty(tooltip))
            ToolTipService.SetToolTip(button, tooltip);
        button.Click += onClick;
        return button;
    }

    public static Button ToolbarButton(
        FontIcon icon,
        string tooltip,
        RoutedEventHandler onClick,
        double width = 36,
        double height = 34) =>
        ToolbarButton((UIElement)icon, tooltip, onClick, width, height);

    public static Button ToolbarButton(
        string glyph,
        string tooltip,
        RoutedEventHandler onClick,
        double iconSize = 16,
        Brush? foreground = null,
        double width = 36,
        double height = 34) =>
        ToolbarButton(Icon(glyph, iconSize, foreground), tooltip, onClick, width, height);

    /// <summary>Vertically centers the text inside a single-line TextBox.</summary>
    public static void CenterTextBoxText(TextBox box)
    {
        box.VerticalContentAlignment = VerticalAlignment.Center;

        void Apply()
        {
            try
            {
                // The typed-text host (ContentElement) and the placeholder text
                // (PlaceholderTextContentPresenter) are separate parts of the
                // WinUI TextBox template. Neither part binds VerticalContentAlignment,
                // so both stretch from the top unless they are centered directly.
                if (FindDescendant(box, "ContentElement") is ScrollViewer viewer)
                {
                    viewer.VerticalAlignment = VerticalAlignment.Center;
                    viewer.VerticalScrollMode = ScrollMode.Disabled;
                    viewer.VerticalScrollBarVisibility = ScrollBarVisibility.Disabled;
                }

                if (FindDescendant(box, "PlaceholderTextContentPresenter") is FrameworkElement placeholder)
                    placeholder.VerticalAlignment = VerticalAlignment.Center;
            }
            catch
            {
                // Keep the template default when the part cannot be reached.
            }
        }

        box.Loaded += (_, _) =>
        {
            Apply();
            box.DispatcherQueue?.TryEnqueue(Apply);
        };
        // Reapply after a theme refresh, which can reapply the control template.
        box.ActualThemeChanged += (_, _) => box.DispatcherQueue?.TryEnqueue(Apply);
    }

    private static DependencyObject? FindDescendant(DependencyObject root, string name)
    {
        var count = VisualTreeHelper.GetChildrenCount(root);
        for (var i = 0; i < count; i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is FrameworkElement element && element.Name == name)
                return child;
            var nested = FindDescendant(child, name);
            if (nested is not null)
                return nested;
        }
        return null;
    }

    public static Button SecondaryButton(
        string text,
        RoutedEventHandler onClick,
        string? glyph = null,
        bool danger = false,
        Brush? foreground = null)
    {
        var fg = foreground ?? (danger ? Palette.Danger : Palette.TextPrimary);
        var content = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            VerticalAlignment = VerticalAlignment.Center
        };
        if (!string.IsNullOrEmpty(glyph))
            content.Children.Add(Icon(glyph!, 14, fg));
        content.Children.Add(Text(text, 14, FontWeights.Normal, fg));

        var button = new Button
        {
            Content = content,
            Background = Palette.SubtleFill,
            BorderBrush = Palette.CardStroke,
            BorderThickness = new Thickness(1),
            Foreground = fg,
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(14, 8, 14, 8),
            MinHeight = 32,
            MinWidth = 0,
            HorizontalContentAlignment = HorizontalAlignment.Center,
            VerticalContentAlignment = VerticalAlignment.Center
        };
        button.Click += onClick;
        return button;
    }

    public static Button PrimaryButton(string text, RoutedEventHandler onClick, string? glyph = null)
    {
        var content = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            VerticalAlignment = VerticalAlignment.Center
        };
        if (!string.IsNullOrEmpty(glyph))
            content.Children.Add(Icon(glyph!, 14, Palette.OnAccent));
        content.Children.Add(Text(text, 14, FontWeights.SemiBold, Palette.OnAccent));

        var button = new Button
        {
            Content = content,
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(16, 8, 16, 8),
            MinHeight = 32,
            MinWidth = 0,
            HorizontalContentAlignment = HorizontalAlignment.Center,
            VerticalContentAlignment = VerticalAlignment.Center
        };
        if (Application.Current.Resources.TryGetValue("AccentButtonStyle", out var style) && style is Style accentStyle)
            button.Style = accentStyle;
        button.Click += onClick;
        return button;
    }

    public static Border Pill(string text, Brush? background = null, Brush? foreground = null) => new()
    {
        Background = background ?? Palette.AccentSubtle,
        CornerRadius = new CornerRadius(10),
        Padding = new Thickness(8, 2, 8, 2),
        VerticalAlignment = VerticalAlignment.Center,
        Child = Text(text, 11, FontWeights.SemiBold, foreground ?? Palette.AccentText)
    };

    public static Border Tile(string label, string? url = null, double size = 32)
    {
        var key = UrlHelper.GetSiteKey(url);
        if (string.IsNullOrEmpty(key))
            key = label;

        var hash = 0;
        foreach (var ch in key)
            hash = unchecked(hash * 31 + char.ToLowerInvariant(ch));

        var color = TileColors[(hash & 0x7FFFFFFF) % TileColors.Length];
        return new Border
        {
            Width = size,
            Height = size,
            CornerRadius = new CornerRadius(Math.Max(4, size * 0.22)),
            Background = new SolidColorBrush(color),
            VerticalAlignment = VerticalAlignment.Center,
            Child = new TextBlock
            {
                Text = UrlHelper.GetInitial(label, url),
                FontSize = Math.Round(size * 0.42),
                FontWeight = FontWeights.SemiBold,
                Foreground = new SolidColorBrush(Colors.White),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            }
        };
    }

    public static string[] ProfileColorNames { get; } = { "Blue", "Green", "Purple", "Orange", "Pink", "Teal", "Red", "Gray" };

    private static readonly Color[] ProfileColors =
    {
        Color.FromArgb(255, 0, 120, 212),
        Color.FromArgb(255, 16, 137, 62),
        Color.FromArgb(255, 118, 96, 190),
        Color.FromArgb(255, 202, 80, 16),
        Color.FromArgb(255, 194, 57, 179),
        Color.FromArgb(255, 3, 131, 135),
        Color.FromArgb(255, 196, 43, 28),
        Color.FromArgb(255, 96, 94, 92)
    };

    /// <summary>
    /// Round profile avatar. It shows the first letter of the profile name, or
    /// the profile picture when one is set.
    /// </summary>
    public static Border Avatar(string name, int colorIndex, double size = 28, string? picturePath = null)
    {
        var index = ((colorIndex % ProfileColors.Length) + ProfileColors.Length) % ProfileColors.Length;
        var label = (name ?? "").Trim();
        var initial = label.Length > 0 ? char.ToUpperInvariant(label[0]).ToString() : "?";
        var border = new Border
        {
            Width = size,
            Height = size,
            CornerRadius = new CornerRadius(size / 2),
            Background = new SolidColorBrush(ProfileColors[index]),
            VerticalAlignment = VerticalAlignment.Center
        };

        var path = (picturePath ?? "").Trim();
        if (path.Length > 0)
        {
            try
            {
                if (File.Exists(path))
                {
                    var bitmap = new BitmapImage
                    {
                        DecodePixelWidth = Math.Max(1, (int)Math.Round(size * 2))
                    };
                    bitmap.UriSource = new Uri(Path.GetFullPath(path));
                    border.Background = new ImageBrush
                    {
                        ImageSource = bitmap,
                        Stretch = Stretch.UniformToFill
                    };
                    return border;
                }
            }
            catch
            {
                // Fall back to the letter when the picture cannot be loaded.
            }
        }

        border.Child = new TextBlock
        {
            Text = initial,
            FontSize = Math.Round(size * 0.44),
            FontWeight = FontWeights.SemiBold,
            Foreground = new SolidColorBrush(Colors.White),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };
        return border;
    }

    public static Border EmptyTile(string glyph, double size = 48)
    {
        return new Border
        {
            Width = size,
            Height = size,
            CornerRadius = new CornerRadius(size * 0.25),
            Background = Palette.AccentSubtle,
            Child = Icon(glyph, size * 0.42, Palette.AccentText),
            HorizontalAlignment = HorizontalAlignment.Center
        };
    }

    public static StackPanel EmptyState(string glyph, string title, string message, UIElement? action = null)
    {
        var panel = new StackPanel
        {
            Spacing = 10,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(24, 48, 24, 48),
            MaxWidth = 460
        };
        panel.Children.Add(EmptyTile(glyph, 56));
        panel.Children.Add(new TextBlock
        {
            Text = title,
            FontSize = 18,
            FontWeight = FontWeights.SemiBold,
            Foreground = Palette.TextPrimary,
            HorizontalAlignment = HorizontalAlignment.Center,
            TextAlignment = TextAlignment.Center
        });
        panel.Children.Add(new TextBlock
        {
            Text = message,
            FontSize = 13,
            Foreground = Palette.TextSecondary,
            TextWrapping = TextWrapping.Wrap,
            TextAlignment = TextAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center
        });
        if (action is not null)
        {
            if (action is FrameworkElement element)
                element.HorizontalAlignment = HorizontalAlignment.Center;
            panel.Children.Add(action);
        }
        return panel;
    }

    public static TextBox TextBox(string placeholder = "", string text = "", double fontSize = 14)
    {
        return new TextBox
        {
            PlaceholderText = placeholder,
            Text = text,
            FontSize = fontSize,
            Background = Palette.InputFill,
            Foreground = Palette.TextPrimary,
            BorderBrush = Palette.CardStroke,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(10, 7, 10, 7),
            MinHeight = 34
        };
    }

    public static PasswordBox PasswordBox(string placeholder = "")
    {
        return new PasswordBox
        {
            PlaceholderText = placeholder,
            PasswordRevealMode = PasswordRevealMode.Peek,
            Background = Palette.InputFill,
            Foreground = Palette.TextPrimary,
            BorderBrush = Palette.CardStroke,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(10, 7, 10, 7),
            MinHeight = 34
        };
    }

    public static ComboBox ComboBox(IEnumerable<string> options, string selected, double minWidth = 180)
    {
        var box = new ComboBox
        {
            ItemsSource = options.ToList(),
            SelectedItem = selected,
            MinWidth = minWidth,
            HorizontalAlignment = HorizontalAlignment.Left,
            CornerRadius = new CornerRadius(6)
        };
        return box;
    }

    public static Border FormField(string label, UIElement input, string? hint = null)
    {
        var panel = new StackPanel { Spacing = 5 };
        panel.Children.Add(Strong(label, 12, Palette.TextSecondary));
        panel.Children.Add(input);
        if (!string.IsNullOrEmpty(hint))
            panel.Children.Add(Caption(hint!, wrap: true));
        return new Border { Child = panel, HorizontalAlignment = HorizontalAlignment.Stretch };
    }

    public static string FormatBytes(long bytes)
    {
        if (bytes < 0)
            return "";
        string[] units = { "B", "KB", "MB", "GB", "TB" };
        double value = bytes;
        var unit = 0;
        while (value >= 1024 && unit < units.Length - 1)
        {
            value /= 1024;
            unit++;
        }
        return unit == 0 ? $"{bytes} B" : $"{value:0.#} {units[unit]}";
    }

    public static string FormatRelativeTime(DateTimeOffset time)
    {
        var local = time.ToLocalTime();
        var now = DateTimeOffset.Now;
        var delta = now - local;
        if (delta.TotalSeconds < 60)
            return "Just now";
        if (delta.TotalMinutes < 60)
            return $"{(int)delta.TotalMinutes} min ago";
        if (local.Date == now.Date)
            return local.ToString("h:mm tt");
        if (local.Date == now.Date.AddDays(-1))
            return "Yesterday, " + local.ToString("h:mm tt");
        return local.ToString("MMM d, h:mm tt");
    }

    public static string FormatTime(DateTimeOffset time) => time.ToLocalTime().ToString("h:mm tt");
}
