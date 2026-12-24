using System.Runtime.InteropServices;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using PBrowser.Controls;
using WinRT;

namespace PBrowser;

// Auto-hides the mouse cursor during fullscreen web content, such as a
// fullscreen video, and while the pointer rests on a video in normal view. It
// shows the cursor again on mouse movement, a mouse button, or when the window
// is no longer fullscreen, active, or over the video.
//
// WinUI 3's WebView2 control maps page cursors to InputSystemCursor shapes.
// It has no shape for "hidden", so a page's CSS cursor: none leaves the arrow
// visible. Setting a transparent InputCursor on the control hides it instead.
public sealed partial class MainWindow
{
    private const int FullScreenCursorVkRightButton = 0x02;
    private const int FullScreenCursorVkMiddleButton = 0x04;
    private const long FullScreenCursorIdleMilliseconds = 3000;
    private const int FullScreenCursorPollMilliseconds = 100;
    private const int IdcArrow = 32512;

    private static readonly Guid InputCursorStaticsInteropId = new("ac6f5065-90c4-46ce-beb7-05e138e54117");

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int CreateFromHCursorDelegate(IntPtr instance, IntPtr hCursor, out IntPtr result);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr CreateCursor(
        IntPtr instance, int xHotSpot, int yHotSpot, int width, int height, byte[] andPlane, byte[] xorPlane);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DestroyCursor(IntPtr cursor);

    [DllImport("user32.dll")]
    private static extern IntPtr LoadCursor(IntPtr instance, IntPtr cursorName);

    [DllImport("user32.dll")]
    private static extern IntPtr SetCursor(IntPtr cursor);

    private DispatcherTimer? _fullScreenCursorTimer;
    private PBrowserWebView? _fullScreenCursorWebView;
    private InputCursor? _fullScreenHiddenCursor;
    private InputCursor? _fullScreenCursorBeforeHide;
    private IntPtr _fullScreenHiddenHCursor;
    private bool _fullScreenCursorHidden;
    private bool _fullScreenCursorTriedCreate;
    private CursorPoint _fullScreenCursorLastPoint;
    private bool _fullScreenCursorHadPoint;
    private bool _fullScreenCursorWasMouseDown;
    private long _fullScreenCursorLastActivity;
    private bool _videoHoverActive;

    /// <summary>
    /// Starts or stops cursor hiding to match fullscreen content or a video
    /// under the pointer in normal view.
    /// </summary>
    private void UpdateFullScreenCursorWatcher()
    {
        var webView = _activeTab?.WebView as PBrowserWebView;
        var fullScreenContent = _isFullScreen && _webFullScreen;
        if ((!fullScreenContent && !_videoHoverActive) || webView is null)
        {
            StopFullScreenCursorWatcher();
            return;
        }

        if (_fullScreenCursorTimer is null)
        {
            _fullScreenCursorTimer = new DispatcherTimer
            {
                Interval = TimeSpan.FromMilliseconds(FullScreenCursorPollMilliseconds)
            };
            _fullScreenCursorTimer.Tick += (_, _) => OnFullScreenCursorTick();
        }

        if (!ReferenceEquals(_fullScreenCursorWebView, webView))
        {
            RestoreFullScreenCursor();
            _fullScreenCursorWebView = webView;
            _fullScreenCursorHadPoint = false;
            _fullScreenCursorLastActivity = Environment.TickCount64;
        }

        if (!_fullScreenCursorTimer.IsEnabled)
        {
            _fullScreenCursorHadPoint = false;
            _fullScreenCursorLastActivity = Environment.TickCount64;
            _fullScreenCursorWasMouseDown = IsAnyMouseButtonDown();
            _fullScreenCursorTimer.Start();
        }
    }

    private void StopFullScreenCursorWatcher()
    {
        _fullScreenCursorTimer?.Stop();
        RestoreFullScreenCursor();
        _fullScreenCursorWebView = null;
    }

    /// <summary>
    /// Called when the page reports that the pointer is, or is not, over a
    /// video element. In normal view this starts the idle timer that hides the
    /// cursor over the video, and stops it when the pointer leaves the video.
    /// </summary>
    private void SetVideoHover(BrowserTab tab, bool hover)
    {
        if (!ReferenceEquals(tab, _activeTab))
            return;
        if (_videoHoverActive == hover)
            return;
        _videoHoverActive = hover;
        UpdateFullScreenCursorWatcher();
    }

    private void ClearVideoHover()
    {
        if (!_videoHoverActive)
            return;
        _videoHoverActive = false;
        UpdateFullScreenCursorWatcher();
    }

    private void DisposeFullScreenCursor()
    {
        StopFullScreenCursorWatcher();
        try { _fullScreenHiddenCursor?.Dispose(); } catch { }
        _fullScreenHiddenCursor = null;
        if (_fullScreenHiddenHCursor != IntPtr.Zero)
        {
            DestroyCursor(_fullScreenHiddenHCursor);
            _fullScreenHiddenHCursor = IntPtr.Zero;
        }
    }

    private static bool IsAnyMouseButtonDown() =>
        (GetAsyncKeyState(VkLeftButton) & 0x8000) != 0 ||
        (GetAsyncKeyState(FullScreenCursorVkRightButton) & 0x8000) != 0 ||
        (GetAsyncKeyState(FullScreenCursorVkMiddleButton) & 0x8000) != 0;

    private void OnFullScreenCursorTick()
    {
        var webView = _activeTab?.WebView as PBrowserWebView;
        var fullScreenContent = _isFullScreen && _webFullScreen;
        if ((!fullScreenContent && !_videoHoverActive) || webView is null)
        {
            StopFullScreenCursorWatcher();
            return;
        }

        if (!ReferenceEquals(_fullScreenCursorWebView, webView))
        {
            RestoreFullScreenCursor();
            _fullScreenCursorWebView = webView;
            _fullScreenCursorHadPoint = false;
            _fullScreenCursorLastActivity = Environment.TickCount64;
        }

        var now = Environment.TickCount64;
        var moved = false;
        var hasPoint = GetCursorPos(out var point);
        if (hasPoint)
        {
            if (!_fullScreenCursorHadPoint ||
                point.X != _fullScreenCursorLastPoint.X ||
                point.Y != _fullScreenCursorLastPoint.Y)
            {
                moved = true;
            }
            _fullScreenCursorLastPoint = point;
            _fullScreenCursorHadPoint = true;
        }

        var buttonDown = IsAnyMouseButtonDown();
        var buttonPressed = buttonDown && !_fullScreenCursorWasMouseDown;
        _fullScreenCursorWasMouseDown = buttonDown;

        var active = hasPoint &&
            GetForegroundWindow() == GetWindowHandle() &&
            IsCursorInWindow(point);

        if (moved || buttonPressed || !active)
        {
            _fullScreenCursorLastActivity = now;
            RestoreFullScreenCursor();
            return;
        }

        if (!_fullScreenCursorHidden)
        {
            if (now - _fullScreenCursorLastActivity < FullScreenCursorIdleMilliseconds)
                return;
            HideFullScreenCursor(webView);
            return;
        }

        // The page can report a new cursor when its controls hide. Keep the
        // transparent cursor in place while the pointer stays idle.
        if (!ReferenceEquals(webView.CursorOverride, _fullScreenHiddenCursor))
            webView.CursorOverride = _fullScreenHiddenCursor;
        if (_fullScreenHiddenHCursor != IntPtr.Zero)
            SetCursor(_fullScreenHiddenHCursor);
    }

    private bool IsCursorInWindow(CursorPoint point)
    {
        try
        {
            var position = AppWindow.Position;
            var size = AppWindow.Size;
            return point.X >= position.X && point.X < position.X + size.Width &&
                   point.Y >= position.Y && point.Y < position.Y + size.Height;
        }
        catch
        {
            return true;
        }
    }

    private void HideFullScreenCursor(PBrowserWebView webView)
    {
        var hidden = EnsureFullScreenHiddenCursor();
        if (hidden is null)
            return;
        if (!_fullScreenCursorHidden)
            _fullScreenCursorBeforeHide = webView.CursorOverride;
        webView.CursorOverride = hidden;
        if (_fullScreenHiddenHCursor != IntPtr.Zero)
            SetCursor(_fullScreenHiddenHCursor);
        _fullScreenCursorHidden = true;
    }

    private void RestoreFullScreenCursor()
    {
        if (!_fullScreenCursorHidden)
            return;
        _fullScreenCursorHidden = false;
        var webView = _fullScreenCursorWebView;
        if (webView is not null)
        {
            try { webView.CursorOverride = _fullScreenCursorBeforeHide; } catch { }
        }
        _fullScreenCursorBeforeHide = null;
        var arrow = LoadCursor(IntPtr.Zero, (IntPtr)IdcArrow);
        if (arrow != IntPtr.Zero)
            SetCursor(arrow);
    }

    private InputCursor? EnsureFullScreenHiddenCursor()
    {
        if (_fullScreenHiddenCursor is not null || _fullScreenCursorTriedCreate)
            return _fullScreenHiddenCursor;
        _fullScreenCursorTriedCreate = true;
        try
        {
            // A fully transparent 32x32 monochrome cursor: all AND bits set,
            // all XOR bits clear.
            var andMask = new byte[128];
            var xorMask = new byte[128];
            Array.Fill(andMask, (byte)0xFF);
            var hCursor = CreateCursor(IntPtr.Zero, 0, 0, 32, 32, andMask, xorMask);
            if (hCursor == IntPtr.Zero)
                return null;
            var cursor = CreateInputCursorFromHCursor(hCursor);
            if (cursor is null)
            {
                DestroyCursor(hCursor);
                return null;
            }
            _fullScreenHiddenHCursor = hCursor;
            _fullScreenHiddenCursor = cursor;
        }
        catch
        {
            _fullScreenHiddenCursor = null;
            _fullScreenHiddenHCursor = IntPtr.Zero;
        }
        return _fullScreenHiddenCursor;
    }

    private static InputCursor? CreateInputCursorFromHCursor(IntPtr hCursor)
    {
        if (hCursor == IntPtr.Zero)
            return null;
        try
        {
            using var factory = ActivationFactory.Get("Microsoft.UI.Input.InputCursor");
            var iid = InputCursorStaticsInteropId;
            if (Marshal.QueryInterface(factory.ThisPtr, in iid, out var interopPtr) != 0 || interopPtr == IntPtr.Zero)
                return null;
            try
            {
                var vtable = Marshal.ReadIntPtr(interopPtr);
                var create = Marshal.GetDelegateForFunctionPointer<CreateFromHCursorDelegate>(
                    Marshal.ReadIntPtr(vtable, 6 * IntPtr.Size));
                if (create(interopPtr, hCursor, out var cursorAbi) != 0 || cursorAbi == IntPtr.Zero)
                    return null;
                try
                {
                    return MarshalInspectable<InputCursor>.FromAbi(cursorAbi);
                }
                finally
                {
                    Marshal.Release(cursorAbi);
                }
            }
            finally
            {
                Marshal.Release(interopPtr);
            }
        }
        catch
        {
            return null;
        }
    }
}
