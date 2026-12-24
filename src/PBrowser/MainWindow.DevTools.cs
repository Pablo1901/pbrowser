using System.Runtime.InteropServices;
using System.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.Web.WebView2.Core;
using PBrowser.Core.Models;
using PBrowser.Ui;
using PBrowser.Views;

namespace PBrowser;

// Docked developer tools: the WebView2 DevTools window is created top-level
// by the runtime, then re-parented as a child window in a right-side pane so
// it sits next to the page like the docked DevTools in Edge.
public sealed partial class MainWindow
{
    private const double DevToolsPaneDefaultWidth = 420;
    private const double DevToolsPaneMinWidth = 280;
    private const double DevToolsPaneMaxWidth = 720;

    private const int HshellWindowCreated = 1;
    private const int HshellWindowDestroyed = 2;

    private const int GwlStyle = -16;
    private const long WsPopup = 0x80000000L;
    private const long WsChild = 0x40000000L;
    private const long WsVisible = 0x10000000L;
    private const long WsClipSiblings = 0x04000000L;
    private const long WsBorder = 0x00800000L;
    private const long WsCaption = 0x00C00000L;
    private const long WsThickFrame = 0x00040000L;
    private const long WsMinimizeBox = 0x00020000L;
    private const long WsMaximizeBox = 0x00010000L;
    private const long WsSysMenu = 0x00080000L;

    private const int SwHide = 0;
    private const uint SwpFrameChanged = 0x0020;
    private const uint SwpShowWindow = 0x0040;
    private const uint SwpNoActivate = 0x0010;
    private const uint WmClose = 0x0010;

    private ColumnDefinition _devToolsColumn = null!;
    private Grid _devToolsPane = null!;
    private Border _devToolsBody = null!;
    private DispatcherTimer _devToolsWatchTimer = null!;
    private IntPtr _devToolsHwnd;
    private IntPtr _devToolsMainWindow;
    private BrowserTab? _devToolsTab;
    private CoreWebView2? _devToolsCore;
    private long _devToolsRequestedAt;
    private uint _shellHookMessage;
    private bool _shellHookRegistered;

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern uint RegisterWindowMessage(string lpString);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool RegisterShellHookWindow(IntPtr hWnd);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeregisterShellHookWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindowVisible(IntPtr hWnd);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern int GetClassName(IntPtr hWnd, StringBuilder lpClassName, int nMaxCount);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern int GetWindowText(IntPtr hWnd, StringBuilder lpString, int nMaxCount);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW", SetLastError = true)]
    private static extern IntPtr GetWindowLongPtr(IntPtr hWnd, int nIndex);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW", SetLastError = true)]
    private static extern IntPtr SetWindowLongPtr(IntPtr hWnd, int nIndex, IntPtr dwNewLong);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr SetParent(IntPtr hWndChild, IntPtr hWndNewParent);

    [DllImport("user32.dll")]
    private static extern IntPtr GetParent(IntPtr hWnd);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowPos(
        IntPtr hWnd, IntPtr hWndInsertAfter, int X, int Y, int cx, int cy, uint uFlags);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool PostMessage(IntPtr hWnd, uint Msg, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);

    private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

    // ------------------------------------------------------------------
    // Pane and hook setup
    // ------------------------------------------------------------------

    private Grid BuildDevToolsPane()
    {
        var pane = new Grid
        {
            Visibility = Visibility.Collapsed,
            Background = Palette.CardBackground
        };
        pane.RowDefinitions.Add(new RowDefinition { Height = new GridLength(36) });
        pane.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        var header = new Grid { Padding = new Thickness(12, 0, 4, 0) };
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var title = Fluent.Strong("Developer tools", 13, Palette.TextPrimary);
        title.VerticalAlignment = VerticalAlignment.Center;
        header.Children.Add(title);
        var close = Fluent.IconButton("\uE711", "Close developer tools", (_, _) => CloseDockedDevTools(), 11, 28, 28, 6, null, Palette.TextSecondary);
        Grid.SetColumn(close, 1);
        header.Children.Add(close);

        var headerBorder = new Border
        {
            Background = Palette.CardBackground,
            BorderBrush = Palette.Divider,
            BorderThickness = new Thickness(1, 0, 0, 1),
            Child = header
        };
        pane.Children.Add(headerBorder);

        _devToolsBody = new Border { Background = Palette.SolidBackground };
        Grid.SetRow(_devToolsBody, 1);
        pane.Children.Add(_devToolsBody);

        pane.SizeChanged += (_, _) => PositionDevToolsWindow();
        _devToolsBody.SizeChanged += (_, _) => PositionDevToolsWindow();

        _devToolsWatchTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(600) };
        _devToolsWatchTimer.Tick += (_, _) =>
        {
            if (_devToolsHwnd != IntPtr.Zero && !IsWindow(_devToolsHwnd))
                ResetDevToolsPane();
        };
        return pane;
    }

    private void InstallDevToolsHook()
    {
        try
        {
            var hwnd = _windowFrameHwnd != IntPtr.Zero
                ? _windowFrameHwnd
                : WinRT.Interop.WindowNative.GetWindowHandle(this);
            if (hwnd == IntPtr.Zero)
                return;
            _devToolsMainWindow = hwnd;
            _shellHookMessage = RegisterWindowMessage("SHELLHOOK");
            if (_shellHookMessage != 0)
                _shellHookRegistered = RegisterShellHookWindow(hwnd);
        }
        catch
        {
            // Developer tools still opens as a normal window when the shell hook is unavailable.
        }
    }

    private void RemoveDevToolsHook()
    {
        try
        {
            if (_shellHookRegistered && _devToolsMainWindow != IntPtr.Zero)
                DeregisterShellHookWindow(_devToolsMainWindow);
        }
        catch { }
        _shellHookRegistered = false;
        try { _devToolsWatchTimer?.Stop(); } catch { }
    }

    // ------------------------------------------------------------------
    // Opening and closing
    // ------------------------------------------------------------------

    private void OpenDockedDevTools()
    {
        var tab = _activeTab;
        var core = tab is { Kind: BrowserTabKind.Web } ? tab.WebView?.CoreWebView2 : null;
        if (tab is null || core is null)
        {
            ShowNotice("Open a web page to use developer tools.", NoticeKind.Informational);
            return;
        }

        if (_devToolsHwnd != IntPtr.Zero && ReferenceEquals(_devToolsCore, core))
        {
            CloseDockedDevTools();
            return;
        }
        if (_devToolsHwnd != IntPtr.Zero)
            CloseDockedDevTools();

        // A previous DevTools window may still be open as a separate window if
        // the shell hook could not catch it. Dock it before asking the engine
        // for another window, because OpenDevToolsWindow does nothing when its
        // DevTools window already exists.
        if (_devToolsCore is not null && _devToolsHwnd == IntPtr.Zero)
        {
            if (TryDockExistingDevToolsWindow())
                return;
            _devToolsCore = null;
            _devToolsTab = null;
            _devToolsRequestedAt = 0;
        }

        try
        {
            _devToolsTab = tab;
            _devToolsCore = core;
            _devToolsRequestedAt = Environment.TickCount64;
            core.OpenDevToolsWindow();
            // The ShellHook notice catches the new DevTools window and docks
            // it. The low-priority fallback catches a window that was created
            // after the hook notice or when the shell hook is unavailable.
            var queue = _root.DispatcherQueue;
            queue?.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
            {
                if (_devToolsHwnd == IntPtr.Zero && _devToolsRequestedAt != 0)
                    TryDockExistingDevToolsWindow();
            });
        }
        catch (Exception ex)
        {
            _devToolsRequestedAt = 0;
            _devToolsTab = null;
            _devToolsCore = null;
            ShowNotice("Could not open developer tools: " + ex.Message, NoticeKind.Error);
        }
    }

    private void CloseDockedDevTools(bool closeWindow = true)
    {
        var hwnd = _devToolsHwnd;
        _devToolsHwnd = IntPtr.Zero;
        _devToolsTab = null;
        _devToolsCore = null;
        _devToolsRequestedAt = 0;
        try { _devToolsWatchTimer?.Stop(); } catch { }
        try
        {
            _devToolsPane.Visibility = Visibility.Collapsed;
            _devToolsColumn.Width = new GridLength(0);
        }
        catch { }

        if (!closeWindow || hwnd == IntPtr.Zero)
            return;
        try
        {
            if (IsWindow(hwnd))
                PostMessage(hwnd, WmClose, IntPtr.Zero, IntPtr.Zero);
        }
        catch
        {
            // The DevTools window closes with its WebView2 when it cannot be messaged.
        }
    }

    private void ResetDevToolsPane()
    {
        _devToolsHwnd = IntPtr.Zero;
        _devToolsTab = null;
        _devToolsCore = null;
        _devToolsRequestedAt = 0;
        try { _devToolsWatchTimer?.Stop(); } catch { }
        try
        {
            _devToolsPane.Visibility = Visibility.Collapsed;
            _devToolsColumn.Width = new GridLength(0);
        }
        catch { }
    }

    // ------------------------------------------------------------------
    // Shell hook and docking
    // ------------------------------------------------------------------

    private void HandleDevToolsShellMessage(IntPtr wParam, IntPtr lParam)
    {
        var code = wParam.ToInt32();
        if (code == HshellWindowCreated)
            HandleShellWindowCreated(lParam);
        else if (code == HshellWindowDestroyed && lParam == _devToolsHwnd)
            ResetDevToolsPane();
    }

    private void HandleShellWindowCreated(IntPtr hwnd)
    {
        if (_isClosing || hwnd == IntPtr.Zero || _devToolsHwnd != IntPtr.Zero)
            return;
        if (!IsWindowVisible(hwnd))
            return;

        var recentRequest = _devToolsRequestedAt != 0
            && Environment.TickCount64 - _devToolsRequestedAt <= 5000;
        var foreground = GetForegroundWindow();
        var mainWindow = _devToolsMainWindow != IntPtr.Zero ? _devToolsMainWindow : _windowFrameHwnd;
        if (!recentRequest && foreground != mainWindow && foreground != hwnd)
            return;

        if (!string.Equals(GetWindowClass(hwnd), "Chrome_WidgetWin_1", StringComparison.Ordinal))
            return;

        var title = GetWindowTitle(hwnd);
        if (!recentRequest)
        {
            if (title.Length == 0)
                return;
            if (title.IndexOf("devtools", StringComparison.OrdinalIgnoreCase) < 0
                && title.IndexOf("developer tools", StringComparison.OrdinalIgnoreCase) < 0)
                return;
        }

        if (!IsWebView2ProcessWindow(hwnd))
            return;

        DockDevToolsWindow(hwnd);
    }

    private void DockDevToolsWindow(IntPtr hwnd)
    {
        if (!IsWindow(hwnd))
            return;
        var tab = _activeTab;
        var core = tab is { Kind: BrowserTabKind.Web } ? tab.WebView?.CoreWebView2 : null;
        if (tab is null || core is null)
        {
            // No page is showing any more: do not leave an extra DevTools window.
            try { PostMessage(hwnd, WmClose, IntPtr.Zero, IntPtr.Zero); } catch { }
            return;
        }

        var parent = _devToolsMainWindow != IntPtr.Zero ? _devToolsMainWindow : _windowFrameHwnd;
        if (parent == IntPtr.Zero)
            return;

        var oldStyle = IntPtr.Zero;
        try
        {
            ShowWindow(hwnd, SwHide);
            oldStyle = GetWindowLongPtr(hwnd, GwlStyle);
            var style = oldStyle.ToInt64() & 0xFFFFFFFFL;
            style &= ~(WsPopup | WsCaption | WsThickFrame | WsMinimizeBox | WsMaximizeBox | WsSysMenu | WsBorder);
            style |= WsChild | WsVisible | WsClipSiblings;
            SetWindowLongPtr(hwnd, GwlStyle, new IntPtr(style));

            SetParent(hwnd, parent);
            if (GetParent(hwnd) != parent)
                throw new InvalidOperationException("Could not parent the DevTools window.");

            _devToolsHwnd = hwnd;
            _devToolsTab = tab;
            _devToolsCore = core;
            _devToolsRequestedAt = 0;

            _devToolsPane.Visibility = Visibility.Visible;
            var available = _mainRow.ActualWidth > 0 ? _mainRow.ActualWidth : _root.ActualWidth;
            var width = Math.Clamp(available * 0.36, DevToolsPaneMinWidth, DevToolsPaneMaxWidth);
            if (double.IsNaN(width) || width <= 0)
                width = DevToolsPaneDefaultWidth;
            _devToolsColumn.Width = new GridLength(Math.Round(width));
            _mainRow.UpdateLayout();
            _devToolsPane.UpdateLayout();
            PositionDevToolsWindow(frameChanged: true);
            try { _devToolsWatchTimer.Start(); } catch { }
        }
        catch
        {
            // Leave the DevTools window as a normal window if it cannot be docked.
            _devToolsHwnd = IntPtr.Zero;
            _devToolsTab = null;
            _devToolsCore = null;
            try { _devToolsPane.Visibility = Visibility.Collapsed; _devToolsColumn.Width = new GridLength(0); } catch { }
            try
            {
                if (IsWindow(hwnd))
                {
                    if (oldStyle != IntPtr.Zero)
                        SetWindowLongPtr(hwnd, GwlStyle, oldStyle);
                    ShowWindow(hwnd, 5);
                }
            }
            catch { }
        }
    }

    private void PositionDevToolsWindow(bool frameChanged = false)
    {
        if (_devToolsHwnd == IntPtr.Zero)
            return;
        if (!IsWindow(_devToolsHwnd))
        {
            ResetDevToolsPane();
            return;
        }
        if (_devToolsPane.Visibility != Visibility.Visible)
            return;
        if (_devToolsBody.ActualWidth < 1 || _devToolsBody.ActualHeight < 1)
            return;

        try
        {
            var origin = _devToolsBody.TransformToVisual(_root).TransformPoint(new Windows.Foundation.Point(0, 0));
            var scale = _root.XamlRoot?.RasterizationScale ?? 1.0;
            if (scale <= 0)
                scale = 1.0;
            var x = (int)Math.Round(origin.X * scale);
            var y = (int)Math.Round(origin.Y * scale);
            var width = Math.Max(1, (int)Math.Round(_devToolsBody.ActualWidth * scale));
            var height = Math.Max(1, (int)Math.Round(_devToolsBody.ActualHeight * scale));
            var flags = SwpNoActivate | SwpShowWindow;
            if (frameChanged)
                flags |= SwpFrameChanged;
            SetWindowPos(_devToolsHwnd, IntPtr.Zero, x, y, width, height, flags);
        }
        catch
        {
            // Keep the last position until the next layout pass.
        }
    }

    private bool TryDockExistingDevToolsWindow()
    {
        var found = IntPtr.Zero;
        try
        {
            EnumWindows((hwnd, _) =>
            {
                if (hwnd == IntPtr.Zero || hwnd == _devToolsHwnd || !IsWindowVisible(hwnd))
                    return true;
                if (!string.Equals(GetWindowClass(hwnd), "Chrome_WidgetWin_1", StringComparison.Ordinal))
                    return true;
                var style = GetWindowLongPtr(hwnd, GwlStyle).ToInt64();
                if ((style & WsChild) != 0)
                    return true;
                var title = GetWindowTitle(hwnd);
                if (title.IndexOf("devtools", StringComparison.OrdinalIgnoreCase) < 0
                    && title.IndexOf("developer tools", StringComparison.OrdinalIgnoreCase) < 0)
                    return true;
                if (!IsWebView2ProcessWindow(hwnd))
                    return true;
                found = hwnd;
                return false;
            }, IntPtr.Zero);
        }
        catch
        {
            return false;
        }
        if (found == IntPtr.Zero)
            return false;
        DockDevToolsWindow(found);
        return _devToolsHwnd == found;
    }

    private static string GetWindowClass(IntPtr hwnd)
    {
        var buffer = new StringBuilder(256);
        var length = GetClassName(hwnd, buffer, buffer.Capacity);
        return length > 0 ? buffer.ToString(0, length) : "";
    }

    private static string GetWindowTitle(IntPtr hwnd)
    {
        var buffer = new StringBuilder(512);
        var length = GetWindowText(hwnd, buffer, buffer.Capacity);
        return length > 0 ? buffer.ToString(0, length) : "";
    }

    private static bool IsWebView2ProcessWindow(IntPtr hwnd)
    {
        try
        {
            GetWindowThreadProcessId(hwnd, out var processId);
            if (processId == 0)
                return false;
            using var process = System.Diagnostics.Process.GetProcessById((int)processId);
            return process.ProcessName.Equals("msedgewebview2", StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
        }
    }
}
