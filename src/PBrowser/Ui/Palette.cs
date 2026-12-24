using System.Globalization;
using Microsoft.UI.Xaml.Media;
using Windows.UI;
using Windows.UI.ViewManagement;

namespace PBrowser.Ui;

/// <summary>
/// Theme-aware brushes for PBrowser's WinUI surfaces. Elements keep a reference
/// to these shared brushes, so switching light/dark updates the whole window.
/// </summary>
public static class Palette
{
    public static readonly SolidColorBrush TextPrimary = new(Color.FromArgb(255, 255, 255, 255));
    public static readonly SolidColorBrush TextSecondary = new(Color.FromArgb(197, 255, 255, 255));
    public static readonly SolidColorBrush TextTertiary = new(Color.FromArgb(138, 255, 255, 255));
    public static readonly SolidColorBrush TextDisabled = new(Color.FromArgb(92, 255, 255, 255));
    public static readonly SolidColorBrush Divider = new(Color.FromArgb(31, 255, 255, 255));
    public static readonly SolidColorBrush CardStroke = new(Color.FromArgb(28, 255, 255, 255));
    public static readonly SolidColorBrush SubtleFill = new(Color.FromArgb(18, 255, 255, 255));
    public static readonly SolidColorBrush SubtleHover = new(Color.FromArgb(23, 255, 255, 255));
    public static readonly SolidColorBrush SubtlePressed = new(Color.FromArgb(15, 255, 255, 255));
    public static readonly SolidColorBrush InputFill = new(Color.FromArgb(22, 255, 255, 255));
    public static readonly SolidColorBrush CardBackground = new(Color.FromArgb(18, 255, 255, 255));
    public static readonly SolidColorBrush CardBackgroundStrong = new(Color.FromArgb(38, 255, 255, 255));
    public static readonly SolidColorBrush PopupBackground = new(Color.FromArgb(255, 43, 43, 43));
    public static readonly AcrylicBrush SurfacePopup = new();
    public static readonly SolidColorBrush SolidBackground = new(Color.FromArgb(255, 32, 32, 32));
    public static readonly SolidColorBrush WindowFallback = new(Color.FromArgb(255, 28, 28, 28));
    public static readonly SolidColorBrush TabActive = new(Color.FromArgb(40, 255, 255, 255));
    public static readonly SolidColorBrush TabHover = new(Color.FromArgb(20, 255, 255, 255));
    public static readonly SolidColorBrush TabStroke = new(Color.FromArgb(31, 255, 255, 255));
    public static readonly SolidColorBrush Accent = new(Color.FromArgb(255, 0, 120, 212));
    public static readonly SolidColorBrush AccentText = new(Color.FromArgb(255, 130, 199, 255));
    public static readonly SolidColorBrush AccentSubtle = new(Color.FromArgb(46, 0, 120, 212));
    public static readonly SolidColorBrush OnAccent = new(Color.FromArgb(255, 255, 255, 255));
    public static readonly SolidColorBrush Danger = new(Color.FromArgb(255, 255, 153, 164));
    public static readonly SolidColorBrush Success = new(Color.FromArgb(255, 108, 203, 95));
    public static readonly SolidColorBrush Warning = new(Color.FromArgb(255, 252, 225, 0));
    public static readonly SolidColorBrush PrivateBackground = new(Color.FromArgb(235, 30, 27, 46));
    public static readonly SolidColorBrush NtpBackground = new(Color.FromArgb(0, 0, 0, 0));
    public static readonly SolidColorBrush OverlayScrim = new(Color.FromArgb(1, 0, 0, 0));

    private static bool _isDark = true;

    static Palette()
    {
        AccentColor = Color.FromArgb(255, 0, 120, 212);
        SurfacePopup.TintOpacity = 0.80;
        ApplyColors();
    }

    public static Color AccentColor { get; private set; }

    public static bool IsDark => _isDark;

    public static event Action? Changed;

    /// <summary>Reads the Windows accent colour. Call on the UI thread.</summary>
    public static void RefreshAccent()
    {
        var next = AccentColor;
        try
        {
            var settings = new UISettings();
            var color = settings.GetColorValue(UIColorType.Accent);
            next = Color.FromArgb(255, color.R, color.G, color.B);
        }
        catch
        {
            // Keep the default accent when the system colour cannot be read.
        }
        if (next.Equals(AccentColor))
            return;
        AccentColor = next;
        ApplyColors();
        Changed?.Invoke();
    }

    /// <summary>Applies either the Windows accent colour or a custom hex colour.</summary>
    public static void ApplyAccentSetting(bool useSystem, string? hex)
    {
        if (useSystem || string.IsNullOrWhiteSpace(hex))
        {
            RefreshAccent();
            return;
        }
        var value = hex!.Trim();
        if (value.StartsWith("#", StringComparison.Ordinal))
            value = value[1..];
        if (value.Length == 6)
            value = "FF" + value;
        if (value.Length != 8)
        {
            RefreshAccent();
            return;
        }
        if (!uint.TryParse(value, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var parsed))
        {
            RefreshAccent();
            return;
        }
        var next = Color.FromArgb(
            (byte)((parsed >> 24) & 0xFF),
            (byte)((parsed >> 16) & 0xFF),
            (byte)((parsed >> 8) & 0xFF),
            (byte)(parsed & 0xFF));
        if (next.Equals(AccentColor))
            return;
        AccentColor = next;
        ApplyColors();
        Changed?.Invoke();
    }

    public static void SetDark(bool dark)
    {
        if (_isDark == dark)
            return;
        _isDark = dark;
        ApplyColors();
        Changed?.Invoke();
    }

    private static void ApplyColors()
    {
        if (_isDark)
        {
            TextPrimary.Color = C(255, 255, 255, 255);
            TextSecondary.Color = C(197, 255, 255, 255);
            TextTertiary.Color = C(140, 255, 255, 255);
            TextDisabled.Color = C(92, 255, 255, 255);
            Divider.Color = C(31, 255, 255, 255);
            CardStroke.Color = C(28, 255, 255, 255);
            SubtleFill.Color = C(18, 255, 255, 255);
            SubtleHover.Color = C(23, 255, 255, 255);
            SubtlePressed.Color = C(15, 255, 255, 255);
            InputFill.Color = C(26, 255, 255, 255);
            CardBackground.Color = C(18, 255, 255, 255);
            CardBackgroundStrong.Color = C(38, 255, 255, 255);
            PopupBackground.Color = C(255, 43, 43, 43);
            SurfacePopup.TintColor = C(255, 40, 40, 40);
            SurfacePopup.FallbackColor = C(255, 43, 43, 43);
            SolidBackground.Color = C(255, 32, 32, 32);
            WindowFallback.Color = C(255, 28, 28, 28);
            TabActive.Color = C(40, 255, 255, 255);
            TabHover.Color = C(20, 255, 255, 255);
            TabStroke.Color = C(31, 255, 255, 255);
            AccentText.Color = Mix(AccentColor, C(255, 255, 255, 255), 0.35);
            AccentSubtle.Color = WithAlpha(AccentColor, 48);
            Danger.Color = C(255, 255, 153, 164);
            Success.Color = C(255, 108, 203, 95);
            Warning.Color = C(255, 252, 225, 0);
            PrivateBackground.Color = C(236, 30, 27, 46);
            OverlayScrim.Color = C(80, 0, 0, 0);
        }
        else
        {
            TextPrimary.Color = C(255, 26, 26, 26);
            TextSecondary.Color = C(255, 90, 90, 90);
            TextTertiary.Color = C(255, 112, 112, 112);
            TextDisabled.Color = C(255, 160, 160, 160);
            Divider.Color = C(20, 0, 0, 0);
            CardStroke.Color = C(24, 0, 0, 0);
            SubtleFill.Color = C(140, 255, 255, 255);
            SubtleHover.Color = C(18, 0, 0, 0);
            SubtlePressed.Color = C(28, 0, 0, 0);
            InputFill.Color = C(196, 255, 255, 255);
            CardBackground.Color = C(170, 255, 255, 255);
            CardBackgroundStrong.Color = C(235, 255, 255, 255);
            PopupBackground.Color = C(255, 249, 249, 249);
            SurfacePopup.TintColor = C(255, 247, 247, 247);
            SurfacePopup.FallbackColor = C(255, 250, 250, 250);
            SolidBackground.Color = C(255, 243, 243, 243);
            WindowFallback.Color = C(255, 243, 243, 243);
            TabActive.Color = C(200, 255, 255, 255);
            TabHover.Color = C(24, 0, 0, 0);
            TabStroke.Color = C(24, 0, 0, 0);
            AccentText.Color = Mix(AccentColor, C(255, 0, 0, 0), 0.18);
            AccentSubtle.Color = WithAlpha(AccentColor, 38);
            Danger.Color = C(255, 196, 43, 28);
            Success.Color = C(255, 15, 123, 15);
            Warning.Color = C(255, 157, 93, 0);
            PrivateBackground.Color = C(238, 241, 237, 249);
            OverlayScrim.Color = C(48, 0, 0, 0);
        }

        Accent.Color = AccentColor;
        OnAccent.Color = C(255, 255, 255, 255);
        NtpBackground.Color = C(0, 0, 0, 0);
    }

    public static Color WithAlpha(Color color, byte alpha) => Color.FromArgb(alpha, color.R, color.G, color.B);

    public static Color Mix(Color a, Color b, double amountOfB)
    {
        amountOfB = Math.Clamp(amountOfB, 0, 1);
        return Color.FromArgb(
            255,
            (byte)Math.Round(a.R + (b.R - a.R) * amountOfB),
            (byte)Math.Round(a.G + (b.G - a.G) * amountOfB),
            (byte)Math.Round(a.B + (b.B - a.B) * amountOfB));
    }

    private static Color C(byte a, byte r, byte g, byte b) => Color.FromArgb(a, r, g, b);
}
