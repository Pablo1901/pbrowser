using Microsoft.UI.Composition.SystemBackdrops;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.Graphics;

namespace PBrowser.Ui;

/// <summary>
/// Shared Mica/Acrylic material and placement for the small popup windows
/// (downloads, history, extension popups). Uses the same material as the main
/// window and falls back to the same solid colour when Mica is off or unavailable.
/// </summary>
public static class PopupWindowChrome
{
    public static void ApplyMaterial(Window window, Grid root, bool useMica)
    {
        try
        {
            if (useMica && MicaController.IsSupported())
            {
                window.SystemBackdrop = new MicaBackdrop { Kind = MicaKind.Base };
                root.Background = Palette.NtpBackground;
                return;
            }
            if (useMica && DesktopAcrylicController.IsSupported())
            {
                window.SystemBackdrop = new DesktopAcrylicBackdrop();
                root.Background = Palette.NtpBackground;
                return;
            }
        }
        catch
        {
            // Fall through to the solid colour when the material cannot start.
        }
        try { window.SystemBackdrop = null; } catch { }
        root.Background = Palette.WindowFallback;
    }

    /// <summary>Returns the transparent rounded frame that lets the backdrop show through.</summary>
    public static Border CreateFrame(UIElement child) => new()
    {
        Background = Palette.NtpBackground,
        BorderBrush = Palette.CardStroke,
        BorderThickness = new Thickness(1),
        CornerRadius = new CornerRadius(12),
        Child = child
    };

    public static void ConfigureSmallWindow(Window window)
    {
        try { window.AppWindow.IsShownInSwitchers = false; } catch { }
        try
        {
            if (window.AppWindow.Presenter is OverlappedPresenter presenter)
            {
                presenter.IsResizable = false;
                presenter.IsMaximizable = false;
                presenter.IsMinimizable = false;
                presenter.SetBorderAndTitleBar(true, false);
            }
        }
        catch
        {
            // Keep the default presenter when it cannot be changed.
        }
    }

    public static void MoveToAnchor(Window window, RectInt32 anchor, double scale, int width, int height)
    {
        try
        {
            var center = new PointInt32(
                anchor.X + Math.Max(1, anchor.Width) / 2,
                anchor.Y + Math.Max(1, anchor.Height) / 2);
            var display = DisplayArea.GetFromPoint(center, DisplayAreaFallback.Primary);
            var work = display.WorkArea;
            var gap = (int)Math.Round(6 * scale);
            var margin = (int)Math.Round(8 * scale);

            var x = anchor.X + anchor.Width / 2 - width / 2;
            var y = anchor.Y + anchor.Height + gap;
            x = Math.Clamp(x, work.X + margin, Math.Max(work.X + margin, work.X + work.Width - width - margin));
            if (y + height > work.Y + work.Height - margin)
                y = Math.Max(work.Y + margin, anchor.Y - height - gap);
            y = Math.Clamp(y, work.Y + margin, Math.Max(work.Y + margin, work.Y + work.Height - height - margin));
            window.AppWindow.MoveAndResize(new RectInt32(x, y, Math.Max(1, width), Math.Max(1, height)));
        }
        catch
        {
            // Keep the default window placement.
        }
    }
}
