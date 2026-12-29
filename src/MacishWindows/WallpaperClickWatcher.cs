using System;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Threading;
using Accessibility;

namespace MacishWindows;

/// <summary>Notices clicks on empty wallpaper, but not on desktop icons, and presses anywhere.</summary>
internal sealed class WallpaperClickWatcher : IDisposable
{
    private const int ClickSlop = 4; // Pixels the mouse can move before it's a drag, which selects icons.

    private readonly Dispatcher _app = Dispatcher.CurrentDispatcher;
    private readonly Native.MouseHookProc _callback; // Kept in a field so it isn't garbage collected while Windows uses it.
    private readonly TaskCompletionSource<Dispatcher> _hookThread = new();
    private IntPtr _desktop; // The desktop window the mouse was pressed on, or zero.
    private Native.POINT _pressed;
    private long _lastClick = long.MinValue / 2;

    public WallpaperClickWatcher()
    {
        _callback = OnMouse;
        // Every mouse movement waits for this hook, so it gets a thread that's never busy with anything else.
        new Thread(RunHook) { IsBackground = true, Priority = ThreadPriority.AboveNormal, Name = "Mouse hook" }.Start();
    }

    /// <summary>Raised on the app's own thread for every press of the left button, on anything. Comes before <see cref="Clicked"/>.</summary>
    public event Action<Native.POINT>? Pressed;

    /// <summary>Raised on the app's own thread, with the place on the wallpaper that was clicked.</summary>
    public event Action<Native.POINT>? Clicked;

    public void Dispose() => _hookThread.Task.Result.InvokeShutdown();

    private void RunHook()
    {
        IntPtr hook = Native.SetWindowsHookEx(Native.WH_MOUSE_LL, _callback, Native.GetModuleHandle(null), 0);
        _hookThread.SetResult(Dispatcher.CurrentDispatcher);
        Dispatcher.Run();
        Native.UnhookWindowsHookEx(hook);
    }

    private IntPtr OnMouse(int code, IntPtr message, ref Native.MOUSEHOOK mouse)
    {
        if (code >= 0 && message == Native.WM_LBUTTONDOWN)
        {
            Native.POINT press = _pressed = mouse.Point;
            _app.BeginInvoke(() => Pressed?.Invoke(press));
            _desktop = FindDesktop(mouse.Point);
        }
        else if (code >= 0 && message == Native.WM_LBUTTONUP && _desktop != IntPtr.Zero)
        {
            IntPtr desktop = _desktop;
            Native.POINT point = _pressed;
            _desktop = IntPtr.Zero;
            bool still = Math.Abs(mouse.Point.X - point.X) <= ClickSlop && Math.Abs(mouse.Point.Y - point.Y) <= ClickSlop;
            long now = Environment.TickCount64;
            // The second half of a double-click would undo the first.
            if (still && now - _lastClick > Native.GetDoubleClickTime())
            {
                _lastClick = now;
                Task.Run(() => Report(desktop, point));
            }
        }
        return Native.CallNextHookEx(IntPtr.Zero, code, message, ref mouse);
    }

    private void Report(IntPtr desktop, Native.POINT point)
    {
        if (!IsOnIcon(desktop, point))
            _app.BeginInvoke(() => Clicked?.Invoke(point));
    }

    private static IntPtr FindDesktop(Native.POINT point)
    {
        IntPtr hwnd = Native.WindowFromPoint(point);
        return Native.GetClassName(Native.GetAncestor(hwnd, Native.GA_ROOT)) is "Progman" or "WorkerW" ? hwnd : IntPtr.Zero;
    }

    /// <summary>Asks the desktop itself, because other apps' invisible overlays can cover the whole screen.</summary>
    private static bool IsOnIcon(IntPtr desktop, Native.POINT point)
    {
        if (Native.GetClassName(desktop) != "SysListView32")
            return false; // The icons are hidden.
        const int self = 0; // The list of icons, rather than something in it.
        Guid type = typeof(IAccessible).GUID;
        try
        {
            return Native.AccessibleObjectFromWindow(desktop, Native.OBJID_CLIENT, ref type, out object found) != 0
                || ((IAccessible)found).accHitTest(point.X, point.Y) is not self;
        }
        catch (Exception e) when (e is COMException or ArgumentException or InvalidCastException)
        {
            return true; // Can't tell, so do nothing.
        }
    }
}
