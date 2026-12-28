using System;

namespace MacishWindows;

/// <summary>Notices when the user drags any app's window, so it can be dropped on a sidebar.</summary>
internal sealed class WindowDragWatcher : IDisposable
{
    private const uint MoveSizeStart = 0x000A, MoveSizeEnd = 0x000B;

    private readonly Native.WinEventProc _callback; // Kept in a field so it isn't garbage collected while Windows uses it.
    private readonly IntPtr _hook;
    private Native.RECT _shownBounds;

    public WindowDragWatcher()
    {
        _callback = OnMoveSize;
        _hook = Native.SetWinEventHook(MoveSizeStart, MoveSizeEnd, IntPtr.Zero, _callback, 0, 0, 0);
    }

    /// <summary>Raised when a dragged window is let go.</summary>
    public event Action? Dropped;

    /// <summary>The window being moved or resized, or zero.</summary>
    public IntPtr Window { get; private set; }

    /// <summary>Where the window was before the drag, or would be if it weren't maximized.</summary>
    public Native.RECT StartBounds { get; private set; }

    public bool StartedMaximized { get; private set; }

    public IntPtr StartMonitor { get; private set; }

    /// <summary>Whether a sidebar has swapped the window for a small copy. Only one can at a time.</summary>
    public bool IsShrunk { get; set; }

    /// <summary>
    /// Moving shifts two opposite sides of a window. Resizing only shifts one of them,
    /// and a drag canceled with Esc shifts none.
    /// </summary>
    public bool IsMoving
    {
        get
        {
            if (Window == IntPtr.Zero || !Native.GetWindowRect(Window, out Native.RECT now))
                return false;
            return (now.Left != _shownBounds.Left && now.Right != _shownBounds.Right)
                || (now.Top != _shownBounds.Top && now.Bottom != _shownBounds.Bottom);
        }
    }

    public void Dispose() => Native.UnhookWinEvent(_hook);

    private void OnMoveSize(IntPtr hook, uint message, IntPtr hwnd, int objectId, int childId, uint thread, uint time)
    {
        if (message == MoveSizeStart)
        {
            Window = hwnd;
            Native.WINDOWPLACEMENT placement = Native.GetPlacement(hwnd);
            Native.GetWindowRect(hwnd, out _shownBounds);
            StartedMaximized = placement.ShowCmd == Native.SW_SHOWMAXIMIZED;
            StartBounds = StartedMaximized ? placement.NormalPosition : _shownBounds;
            StartMonitor = Native.GetHomeMonitor(hwnd);
        }
        else if (message == MoveSizeEnd && hwnd == Window)
        {
            Dropped?.Invoke();
            Window = IntPtr.Zero;
        }
    }
}
