using System.Runtime.InteropServices;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using PBrowser.Ui;
using Windows.Foundation;
using Windows.Graphics;

namespace PBrowser;

// Tab dragging in the title-bar tab strip.
//
// The strip is the window's title-bar element (SetTitleBar in MainWindow.cs), so
// the empty parts of the strip (the gaps between tabs, the strip after the last
// tab, and the grip before the caption buttons) are native title bar. Windows
// moves the window there with the same title-bar behavior as other windows:
// dragging, snap, double-click maximize, restore under the pointer, and the
// system menu. The tabs and the "+" button are passthrough regions
// (MainWindow.UpdateTitleBarPassthrough), so they keep normal XAML pointer input.
// This file adds the tab drag behavior on top:
// - A left press on a tab that does not move stays a normal click.
// - Moving past the system drag threshold picks the tab up. While the pointer
//   stays in the strip, the tab moves to the slot under the pointer (reorder).
// - When the pointer moves over another PBrowser window, the tab docks into
//   that window's tab strip at the gap under the pointer (a small insertion
//   line marks the place). Releasing it moves the tab to that window; if this
//   window is then empty, it closes.
// - When the pointer leaves the tab strip and is not over another PBrowser
//   window, the tab is ready to detach. Releasing it opens a new window with
//   that tab at the pointer and removes the tab from this window; if it was
//   the only tab, this window closes.
// The cursor and the button state are polled, so the drag also works when the
// pointer leaves the window. CompositionTarget.Rendering drives the updates once
// per display frame; a slow timer is a watchdog for button release and for a
// stalled frame loop.
public sealed partial class MainWindow
{
    private const int VkLeftButton = 0x01;
    private const int SmCxDrag = 68;
    private const int SmCyDrag = 69;
    private const int TabDragArmPollMilliseconds = 12;
    private const int TabDragWatchdogMilliseconds = 80;
    private const int TabDragRenderStallMilliseconds = 100;
    private const uint GaRoot = 2;

    // Where the first tab sits inside a new window, in DIPs from the window's
    // client origin (tab panel margin, and the tab's top margin). Used to put a
    // torn-off tab under the pointer.
    private const double NewWindowTabOffsetX = 8;
    private const double NewWindowTabOffsetY = 4;

    [StructLayout(LayoutKind.Sequential)]
    private struct CursorPoint
    {
        public int X;
        public int Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ScreenPoint
    {
        public int X;
        public int Y;
    }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetCursorPos(out CursorPoint point);

    [DllImport("user32.dll")]
    private static extern short GetAsyncKeyState(int virtualKey);

    [DllImport("user32.dll")]
    private static extern int GetSystemMetrics(int index);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ClientToScreen(IntPtr hWnd, ref ScreenPoint point);

    [DllImport("user32.dll")]
    private static extern IntPtr WindowFromPoint(ScreenPoint point);

    [DllImport("user32.dll")]
    private static extern IntPtr GetAncestor(IntPtr hwnd, uint flags);

    private DispatcherQueueTimer? _tabDragTimer;
    private BrowserTab? _tabDragTab;
    private CursorPoint _tabDragStartCursor;
    private int _tabDragThreshold;
    private double _tabDragGrabOffsetX;
    private double _tabDragGrabOffsetY;
    private long _tabDragRenderTick;
    private bool _tabDragMoved;
    private bool _tabDragTearOff;
    private bool _tabDragFrameHooked;
    // Set after a tab gesture that must not also activate the tab (a drag, or a
    // click already handled on pointer release). Cleared by the next press or tap.
    private bool _suppressNextTabTap;
    private MainWindow? _tabDropTarget;
    private int _tabDropIndex;
    private Border? _tabDropIndicator;
    private Transition? _tabEntranceTransition;
    private IntPtr _windowHandle;

    private static bool IsLeftButtonDown()
    {
        return (GetAsyncKeyState(VkLeftButton) & 0x8000) != 0;
    }

    private IntPtr GetWindowHandle()
    {
        if (_windowHandle == IntPtr.Zero)
            _windowHandle = WinRT.Interop.WindowNative.GetWindowHandle(this);
        return _windowHandle;
    }

    // ------------------------------------------------------------------
    // Tab pointer input (attached in BuildTabVisual)
    // ------------------------------------------------------------------

    private void TabDrag_PointerPressed(BrowserTab tab, Border root, PointerRoutedEventArgs e)
    {
        if (_isClosing || _tabDragTab is not null)
            return;
        if (e.Pointer.PointerDeviceType != PointerDeviceType.Mouse)
            return;

        var point = e.GetCurrentPoint(root);
        if (!point.Properties.IsLeftButtonPressed)
            return;
        // The close button keeps its own click and does not start a tab drag.
        if (IsButtonSource(e.OriginalSource as DependencyObject, root))
            return;
        if (!GetCursorPos(out var cursor))
            return;

        _suppressNextTabTap = false;
        _tabDragTab = tab;
        _tabDragMoved = false;
        _tabDragTearOff = false;
        _tabDragStartCursor = cursor;
        // Use a threshold of at least 8 DIPs. The system minimum is only a few
        // pixels, so small hand movement during a click could start a drag and
        // swallow the click on a high-density display.
        var scale = _root.XamlRoot?.RasterizationScale ?? 1.0;
        if (scale <= 0)
            scale = 1.0;
        _tabDragThreshold = Math.Max(8, (int)Math.Round(Math.Max(GetSystemMetrics(SmCxDrag), GetSystemMetrics(SmCyDrag)) * scale));
        _tabDragGrabOffsetX = point.Position.X;
        _tabDragGrabOffsetY = point.Position.Y;

        EnsureTabDragTimer();
        _tabDragTimer!.Interval = TimeSpan.FromMilliseconds(TabDragArmPollMilliseconds);
        _tabDragTimer.Start();

        // The event stays unhandled: a press that does not move is still a tab click.
    }

    private void TabDrag_PointerReleased(BrowserTab tab, PointerRoutedEventArgs e)
    {
        if (!ReferenceEquals(_tabDragTab, tab))
            return;
        // Take the release position into account before the tab is dropped, so a
        // release outside the strip always detaches it and a release over another
        // window docks it there.
        if (_tabDragMoved && GetCursorPos(out var cursor))
            UpdateTabDragForPointer(tab, cursor);
        var moved = _tabDragMoved;
        FinishTabDrag();

        // A press that did not move past the drag threshold is a normal tab
        // click. Activate it here as well as in Tapped, so a fast click that the
        // poll timer ends before the release event still opens the tab.
        if (!moved && !_isClosing && _tabs.Contains(tab))
        {
            _suppressNextTabTap = true;
            ActivateTab(tab);
        }
    }

    // ------------------------------------------------------------------
    // Tab drag loop
    // ------------------------------------------------------------------

    // The drag does not capture the pointer: the tab root is removed and put back
    // in the strip on every reorder, and leaving the visual tree drops pointer
    // capture. The cursor and button state are polled instead, so the drag keeps
    // working across reorders and outside the window. A tab click that follows a
    // drag is swallowed with _suppressNextTabTap for that one gesture only.
    private void EnsureTabDragTimer()
    {
        if (_tabDragTimer is not null)
            return;
        _tabDragTimer = _root.DispatcherQueue.CreateTimer();
        _tabDragTimer.Interval = TimeSpan.FromMilliseconds(TabDragArmPollMilliseconds);
        _tabDragTimer.IsRepeating = true;
        _tabDragTimer.Tick += (_, _) => TabDragTick();
    }

    private void TabDragTick()
    {
        if (_tabDragTab is null)
        {
            _tabDragTimer?.Stop();
            return;
        }
        if (!IsLeftButtonDown())
        {
            FinishTabDrag();
            return;
        }
        // Before the drag starts, this timer polls for the drag threshold. After
        // that, frame callbacks do the updates; this timer only ends the drag or
        // steps in when the frame callbacks have stopped.
        if (_tabDragMoved
            && Environment.TickCount64 - _tabDragRenderTick < TabDragRenderStallMilliseconds)
            return;
        UpdateTabDrag();
    }

    /// <summary>Updates the tab drag once per display frame while it is active.</summary>
    private void TabDragFrame(object? sender, object e)
    {
        if (_tabDragTab is null)
            return;
        _tabDragRenderTick = Environment.TickCount64;
        UpdateTabDrag();
    }

    private void HookTabDragFrames()
    {
        if (_tabDragFrameHooked)
            return;
        _tabDragFrameHooked = true;
        _tabDragRenderTick = Environment.TickCount64;
        if (_tabDragTimer is not null)
            _tabDragTimer.Interval = TimeSpan.FromMilliseconds(TabDragWatchdogMilliseconds);
        CompositionTarget.Rendering += TabDragFrame;
    }

    private void UnhookTabDragFrames()
    {
        if (!_tabDragFrameHooked)
            return;
        _tabDragFrameHooked = false;
        CompositionTarget.Rendering -= TabDragFrame;
        if (_tabDragTimer is not null)
            _tabDragTimer.Interval = TimeSpan.FromMilliseconds(TabDragArmPollMilliseconds);
    }

    private void UpdateTabDrag()
    {
        var tab = _tabDragTab;
        if (tab is null)
            return;
        if (!IsLeftButtonDown())
        {
            FinishTabDrag();
            return;
        }
        if (!GetCursorPos(out var cursor))
            return;

        if (!_tabDragMoved)
        {
            var deltaX = cursor.X - _tabDragStartCursor.X;
            var deltaY = cursor.Y - _tabDragStartCursor.Y;
            if (Math.Abs(deltaX) < _tabDragThreshold && Math.Abs(deltaY) < _tabDragThreshold)
                return;

            _tabDragMoved = true;

            if (tab.Root is { } dragRoot)
                dragRoot.Opacity = 0.65;
            // The dragged tab changes slots while it moves. Skip the new-tab
            // entrance slide during the drag, so it does not replay on every slot
            // change; the reposition transition stays on so tabs glide into place.
            if (_tabEntranceTransition is not null)
                _tabPanel.ChildrenTransitions.Remove(_tabEntranceTransition);
            HookTabDragFrames();
        }

        UpdateTabDragForPointer(tab, cursor);
    }

    private void UpdateTabDragForPointer(BrowserTab tab, CursorPoint cursor)
    {
        if (!TryGetPointerInRoot(cursor, out var pointerX, out var pointerY))
            return;

        // Over another PBrowser window: mark the gap in that window's tab strip
        // where the tab will be placed when it is released.
        var dropWindow = FindTabDropWindow(cursor);
        if (dropWindow is not null)
            SetTabDropTarget(dropWindow, dropWindow.GetTabDropIndexAtScreenX(cursor.X));
        else
            SetTabDropTarget(null, 0);

        // Leaving the tab strip (below it, above it, or beside the window) arms
        // the tear-off; the tab restores itself when the pointer comes back.
        var overOtherWindow = dropWindow is not null;
        var tearOff = !overOtherWindow && (pointerY < 0
            || pointerY > _tabRow.ActualHeight
            || pointerX < 0
            || pointerX > _root.ActualWidth);
        if (tearOff != _tabDragTearOff)
        {
            _tabDragTearOff = tearOff;
            if (tab.Root is { } dragRoot)
                dragRoot.Opacity = tearOff ? 0.4 : 0.65;
        }
        if (tearOff || overOtherWindow)
            return;

        // Reorder: put the tab in the slot under the dragged tab's center.
        var tabWidth = tab.Root?.ActualWidth ?? 0;
        var draggedCenterX = pointerX - _tabDragGrabOffsetX + tabWidth / 2;
        var desiredIndex = 0;
        foreach (var other in _tabs)
        {
            if (ReferenceEquals(other, tab) || other.Root is not { } otherRoot || otherRoot.XamlRoot is null)
                continue;
            var bounds = otherRoot.TransformToVisual(_root).TransformBounds(
                new Rect(0, 0, otherRoot.ActualWidth, otherRoot.ActualHeight));
            if (bounds.X + bounds.Width / 2 < draggedCenterX)
                desiredIndex++;
        }
        var currentIndex = _tabs.IndexOf(tab);
        if (currentIndex >= 0 && desiredIndex != currentIndex)
            MoveTabToIndex(tab, desiredIndex);
    }

    /// <summary>Returns the other PBrowser window under the pointer, or null.</summary>
    private MainWindow? FindTabDropWindow(CursorPoint cursor)
    {
        try
        {
            var hwnd = WindowFromPoint(new ScreenPoint { X = cursor.X, Y = cursor.Y });
            if (hwnd == IntPtr.Zero)
                return null;
            // WebView2 and other child windows have their own handles; use the
            // top-level window of the point.
            var root = GetAncestor(hwnd, GaRoot);
            if (root == IntPtr.Zero)
                root = hwnd;
            if (root == GetWindowHandle())
                return null;
            return App.Current.FindWindowByHandle(root);
        }
        catch
        {
            return null;
        }
    }

    private void SetTabDropTarget(MainWindow? target, int index)
    {
        if (!ReferenceEquals(_tabDropTarget, target))
        {
            _tabDropTarget?.HideTabDropIndicator();
            _tabDropTarget = target;
        }
        _tabDropIndex = index;
        target?.ShowTabDropIndicator(index);
    }

    /// <summary>Returns the tab index in this window for a screen X coordinate.</summary>
    internal int GetTabDropIndexAtScreenX(int screenX)
    {
        var x = double.MaxValue / 4;
        var scale = _root.XamlRoot?.RasterizationScale ?? 0;
        if (scale > 0)
        {
            var origin = default(ScreenPoint);
            if (ClientToScreen(GetWindowHandle(), ref origin))
                x = (screenX - origin.X) / scale;
        }

        var index = 0;
        foreach (var tab in _tabs)
        {
            if (tab.Root is not { } root || root.XamlRoot is null)
                continue;
            var bounds = root.TransformToVisual(_root).TransformBounds(
                new Rect(0, 0, root.ActualWidth, root.ActualHeight));
            if (bounds.X + bounds.Width / 2 < x)
                index++;
        }
        return index;
    }

    /// <summary>Shows the insertion line for a tab dropped into this window.</summary>
    internal void ShowTabDropIndicator(int index)
    {
        try
        {
            if (_dragRegion is null || _root.XamlRoot is null || _tabs.Count == 0)
                return;

            var viewport = _tabScroll.TransformToVisual(_dragRegion).TransformBounds(
                new Rect(0, 0, _tabScroll.ActualWidth, _tabScroll.ActualHeight));
            if (viewport.Width <= 0)
                return;

            double gapX;
            var clamped = Math.Clamp(index, 0, _tabs.Count);
            if (clamped < _tabs.Count && _tabs[clamped].Root is { XamlRoot: not null } next)
            {
                var bounds = next.TransformToVisual(_dragRegion).TransformBounds(
                    new Rect(0, 0, next.ActualWidth, next.ActualHeight));
                gapX = bounds.X;
            }
            else if (_tabs[^1].Root is { XamlRoot: not null } last)
            {
                var bounds = last.TransformToVisual(_dragRegion).TransformBounds(
                    new Rect(0, 0, last.ActualWidth, last.ActualHeight));
                gapX = bounds.X + bounds.Width - 1;
            }
            else
            {
                gapX = viewport.X + 6;
            }

            gapX = Math.Clamp(gapX, viewport.X, viewport.X + viewport.Width - 3);
            var indicator = _tabDropIndicator ??= new Border
            {
                Width = 3,
                CornerRadius = new CornerRadius(2),
                Background = Palette.AccentText,
                HorizontalAlignment = HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Stretch,
                IsHitTestVisible = false
            };
            indicator.Margin = new Thickness(Math.Round(gapX), 7, 0, 7);
            if (indicator.Parent is null)
                _dragRegion.Children.Add(indicator);
        }
        catch
        {
            // The indicator is only a visual hint.
        }
    }

    internal void HideTabDropIndicator()
    {
        try
        {
            if (_tabDropIndicator is not null && _dragRegion.Children.Contains(_tabDropIndicator))
                _dragRegion.Children.Remove(_tabDropIndicator);
        }
        catch { }
    }

    private bool TryGetPointerInRoot(CursorPoint cursor, out double x, out double y)
    {
        x = 0;
        y = 0;
        var scale = _root.XamlRoot?.RasterizationScale ?? 0;
        if (scale <= 0)
            return false;
        var hwnd = GetWindowHandle();
        if (hwnd == IntPtr.Zero)
            return false;
        var origin = default(ScreenPoint);
        if (!ClientToScreen(hwnd, ref origin))
            return false;
        x = (cursor.X - origin.X) / scale;
        y = (cursor.Y - origin.Y) / scale;
        return true;
    }

    /// <summary>Moves a tab to a new place in the tab list and in the tab strip.</summary>
    private void MoveTabToIndex(BrowserTab tab, int newIndex)
    {
        var oldIndex = _tabs.IndexOf(tab);
        if (oldIndex < 0 || newIndex < 0 || newIndex >= _tabs.Count || oldIndex == newIndex)
            return;
        if (tab.Root is not { } root)
            return;

        _tabs.RemoveAt(oldIndex);
        _tabs.Insert(newIndex, tab);

        // The "+" button stays the last child of the strip.
        _tabPanel.Children.Remove(root);
        FrameworkElement before = newIndex + 1 < _tabs.Count && _tabs[newIndex + 1].Root is { } next
            ? next
            : _newTabButton;
        var childIndex = _tabPanel.Children.IndexOf(before);
        if (childIndex < 0)
            childIndex = Math.Max(0, _tabPanel.Children.Count - 1);
        _tabPanel.Children.Insert(childIndex, root);
        UpdateTitleBarPassthrough();
    }

    // ------------------------------------------------------------------
    // Drag end: keep the tab in the strip, or detach it to a new window
    // ------------------------------------------------------------------

    private void FinishTabDrag()
    {
        EndTabDrag(detach: true);
    }

    private void CancelTabDrag()
    {
        EndTabDrag(detach: false);
    }

    private void EndTabDrag(bool detach)
    {
        if (_tabDragTab is null)
            return;

        UnhookTabDragFrames();
        _tabDragTimer?.Stop();

        var tab = _tabDragTab;
        var moved = _tabDragMoved;
        var tearOff = detach && _tabDragTearOff;
        var dropTarget = detach ? _tabDropTarget : null;
        var dropIndex = _tabDropIndex;
        _tabDragTab = null;
        _tabDragMoved = false;
        _tabDragTearOff = false;
        _tabDropTarget = null;
        _tabDropIndex = 0;
        HideTabDropTargets();

        if (moved)
        {
            // A drag that starts on a tab must not also activate a tab when the
            // button is released; Tapped from the same gesture arrives next.
            _suppressNextTabTap = true;
        }
        if (tab?.Root is { } root)
            root.Opacity = 1.0;
        if (_tabEntranceTransition is not null && !_tabPanel.ChildrenTransitions.Contains(_tabEntranceTransition))
            _tabPanel.ChildrenTransitions.Insert(0, _tabEntranceTransition);

        if (moved && dropTarget is not null && tab is not null && _tabs.Contains(tab))
            MoveTabToWindow(tab, dropTarget, dropIndex);
        else if (moved && tearOff && tab is not null && _tabs.Contains(tab))
            DetachTabToNewWindow(tab);
    }

    private void HideTabDropTargets()
    {
        try { _tabDropTarget?.HideTabDropIndicator(); } catch { }
        try { HideTabDropIndicator(); } catch { }
    }

    /// <summary>
    /// Moves a tab into another PBrowser window at the place it was dropped.
    /// The target window adds the tab first, so the tab is never lost when the
    /// target fails to add it.
    /// </summary>
    private void MoveTabToWindow(BrowserTab tab, MainWindow target, int index)
    {
        try
        {
            if (ReferenceEquals(target, this) || _isClosing)
                return;
            var sourceIndex = _tabs.IndexOf(tab);
            if (sourceIndex < 0)
                return;

            target.AcceptDroppedTab(tab.Kind, tab.Url, tab.SettingsSection, index);

            _tabs.RemoveAt(sourceIndex);
            DetachWebView(tab);
            if (tab.Root is not null)
                _tabPanel.Children.Remove(tab.Root);
            UpdateTitleBarPassthrough();
            ScheduleSessionSave();

            if (_tabs.Count == 0)
            {
                Close();
                return;
            }
            if (ReferenceEquals(_activeTab, tab))
            {
                var next = _tabs[Math.Min(sourceIndex, _tabs.Count - 1)];
                ActivateTab(next, focusAddress: next.Kind == BrowserTabKind.NewTab);
            }
            else
            {
                UpdateTabStripAppearance();
            }
        }
        catch (Exception ex)
        {
            CrashReporter.Report("Move tab to window", ex);
        }
    }

    private void DetachTabToNewWindow(BrowserTab tab)
    {
        try
        {
            var index = _tabs.IndexOf(tab);
            if (index < 0)
                return;

            var kind = tab.Kind;
            var url = tab.Url;
            var section = tab.SettingsSection;
            var position = GetDetachedWindowPosition();

            // Open the new window first so the app always has a window. When this
            // was the last tab, this window closes after the new one is open.
            App.Current.CreateWindowForTab(kind, url, section, _isPrivateWindow, position);

            _tabs.RemoveAt(index);
            DetachWebView(tab);
            if (tab.Root is not null)
                _tabPanel.Children.Remove(tab.Root);

            if (_tabs.Count == 0)
            {
                Close();
                return;
            }
            if (ReferenceEquals(_activeTab, tab))
            {
                var next = _tabs[Math.Min(index, _tabs.Count - 1)];
                ActivateTab(next, focusAddress: next.Kind == BrowserTabKind.NewTab);
            }
            else
            {
                UpdateTabStripAppearance();
            }
            UpdateTitleBarPassthrough();
        }
        catch (Exception ex)
        {
            CrashReporter.Report("Detach tab to new window", ex);
        }
    }

    internal bool MatchesWindowHandle(IntPtr hwnd)
    {
        return hwnd != IntPtr.Zero && GetWindowHandle() == hwnd;
    }

    private PointInt32 GetDetachedWindowPosition()
    {
        if (!GetCursorPos(out var cursor))
            return AppWindow.Position;
        var scale = _root.XamlRoot?.RasterizationScale ?? 1.0;
        if (scale <= 0)
            scale = 1.0;
        // Put the new window's first tab under the pointer.
        return new PointInt32(
            cursor.X - (int)Math.Round((_tabDragGrabOffsetX + NewWindowTabOffsetX) * scale),
            cursor.Y - (int)Math.Round((_tabDragGrabOffsetY + NewWindowTabOffsetY) * scale));
    }

    /// <summary>Returns true when the pointer is on a button or other control that keeps its own input.</summary>
    private static bool IsButtonSource(DependencyObject? source, DependencyObject stopAt)
    {
        for (var current = source;
             current is not null && !ReferenceEquals(current, stopAt);
             current = VisualTreeHelper.GetParent(current))
        {
            if (current is ButtonBase)
                return true;
        }
        return false;
    }
}
