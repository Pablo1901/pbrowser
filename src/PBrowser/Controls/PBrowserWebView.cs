using Microsoft.UI.Input;
using Microsoft.UI.Xaml.Controls;

namespace PBrowser.Controls;

/// <summary>
/// WebView2 control that exposes the protected XAML cursor. WebView2 in WinUI 3
/// cannot hide the cursor from the page (CSS cursor: none maps to no cursor
/// shape), so the window sets a transparent cursor here during fullscreen video.
/// </summary>
public sealed class PBrowserWebView : WebView2
{
    public InputCursor? CursorOverride
    {
        get => ProtectedCursor;
        set => ProtectedCursor = value;
    }
}
