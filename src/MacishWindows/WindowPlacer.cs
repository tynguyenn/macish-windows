using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace MacishWindows;

/// <summary>
/// Moves windows to their app's saved spot when they're dragged to another monitor, and gives them their
/// earlier size back when they return. Ctrl skips it.
/// </summary>
internal sealed class WindowPlacer
{
    private const int DelayMilliseconds = 80; // Lets Windows finish the drag, and the sidebar take the window if it was dropped there.

    /// <summary>How windows were on a monitor, before they left it for a saved spot on another one.</summary>
    private static readonly Dictionary<(IntPtr Window, IntPtr Monitor), Earlier> Before = new();

    private readonly AppSettings _settings;
    private readonly WindowDragWatcher _drags;

    /// <summary>Has to be made before the sidebars, to hear about a drop while they still hold the window.</summary>
    public WindowPlacer(AppSettings settings, WindowDragWatcher drags)
    {
        _settings = settings;
        _drags = drags;
        _drags.Dropped += OnDropped;
    }

    /// <summary>Where a window dropped on a monitor should go. Null to leave it alone.</summary>
    public static Native.RECT? FindPlace(AppSettings settings, IntPtr hwnd, IntPtr monitor)
    {
        if (SpotEditor.Window == hwnd) // It's being shown where to go.
            return null;
        if (!settings.PlaceWindows || Native.IsKeyDown(Native.VK_CONTROL) || !CanResize(hwnd) || GetApp(hwnd) is not string app)
            return null;
        return settings.FindSpot(app, Native.GetMonitorId(monitor))?.On(Native.GetMonitorInfo(monitor).Work);
    }

    /// <summary>Notes how a window was, right before it goes to a saved spot on another monitor.</summary>
    public static void Remember(IntPtr hwnd, IntPtr monitor, Native.RECT place, bool maximized)
    {
        foreach (var closed in Before.Keys.Where(key => !Native.IsWindow(key.Window)).ToList())
            Before.Remove(closed);
        Before[(hwnd, monitor)] = new Earlier(place.Width, place.Height, maximized);
    }

    /// <summary>How a window was when it left this monitor. Null if it wasn't here, or should be left alone.</summary>
    public static Earlier? TakeEarlier(AppSettings settings, IntPtr hwnd, IntPtr monitor)
    {
        if (!Before.Remove((hwnd, monitor), out Earlier earlier) || !settings.PlaceWindows || Native.IsKeyDown(Native.VK_CONTROL))
            return null;
        return earlier;
    }

    /// <summary>Changes a window's size around the mouse, and keeps it on the monitor.</summary>
    public static Native.RECT Resize(Native.RECT place, Earlier size, Native.POINT mouse, IntPtr monitor)
    {
        Native.RECT work = Native.GetMonitorInfo(monitor).Work;
        double held = Math.Clamp((mouse.X - place.Left) / (double)Math.Max(place.Width, 1), 0, 1);
        int left = mouse.X - (int)Math.Round(held * size.Width);
        var resized = new Native.RECT
        {
            Left = Math.Max(Math.Min(left, work.Right - size.Width), work.Left),
            Top = Math.Max(Math.Min(place.Top, work.Bottom - size.Height), work.Top),
        };
        resized.Right = resized.Left + size.Width;
        resized.Bottom = resized.Top + size.Height;
        return resized;
    }

    /// <summary>The spot a window is in now.</summary>
    public static AppSpot? Measure(IntPtr hwnd, string name)
    {
        if (GetApp(hwnd) is not string app)
            return null;
        IntPtr monitor = Native.GetHomeMonitor(hwnd);
        Native.RECT work = Native.GetMonitorInfo(monitor).Work;
        bool maximized = Native.GetPlacement(hwnd).ShowCmd == Native.SW_SHOWMAXIMIZED;
        Native.RECT place = maximized ? work : GetNormalPlace(hwnd);
        if (work.Width <= 0 || work.Height <= 0)
            return null;
        return new AppSpot
        {
            App = app,
            Name = name,
            Monitor = Native.GetMonitorId(monitor),
            Left = Share(place.Left - work.Left, work.Width),
            Top = Share(place.Top - work.Top, work.Height),
            Width = Share(place.Width, work.Width),
            Height = Share(place.Height, work.Height),
        };
    }

    /// <summary>Where a window is, or would be if it weren't minimized or maximized.</summary>
    public static Native.RECT GetNormalPlace(IntPtr hwnd)
    {
        Native.WINDOWPLACEMENT placement = Native.GetPlacement(hwnd);
        if (!Native.IsIconic(hwnd) && placement.ShowCmd != Native.SW_SHOWMAXIMIZED)
        {
            Native.GetWindowRect(hwnd, out Native.RECT now);
            return now;
        }
        // Measured from the corner of the work area, not of the screen.
        Native.MONITORINFO info = Native.GetMonitorInfo(Native.GetHomeMonitor(hwnd));
        int dx = info.Work.Left - info.Monitor.Left, dy = info.Work.Top - info.Monitor.Top;
        Native.RECT place = placement.NormalPosition;
        return new Native.RECT { Left = place.Left + dx, Top = place.Top + dy, Right = place.Right + dx, Bottom = place.Bottom + dy };
    }

    public static bool CanResize(IntPtr hwnd) =>
        (Native.GetWindowLongPtr(hwnd, Native.GWL_STYLE).ToInt64() & Native.WS_THICKFRAME) != 0;

    private static double Share(int part, int whole) => Math.Round((double)part / whole, 5);

    /// <summary>What saved spots know the window's app by.</summary>
    public static string? GetApp(IntPtr hwnd)
    {
        string? path = Native.GetProcessPath(hwnd);
        return StoreApp.IsHost(path) ? StoreApp.GetAppId(hwnd) : Path.GetFileName(path);
    }

    private async void OnDropped()
    {
        IntPtr hwnd = _drags.Window, from = _drags.StartMonitor;
        if (!_drags.IsMoving || _drags.IsShrunk || !WindowTracker.IsAppWindow(hwnd))
            return; // Resized, or let go at a sidebar.
        IntPtr monitor = Native.MonitorFromWindow(hwnd, Native.MONITOR_DEFAULTTONEAREST);
        if (monitor == from || SpotEditor.Window == hwnd)
            return;
        Native.GetCursorPos(out Native.POINT mouse);
        Native.RECT startPlace = _drags.StartBounds;
        bool startedMaximized = _drags.StartedMaximized;
        Native.RECT? spot = FindPlace(_settings, hwnd, monitor);
        Earlier? earlier = TakeEarlier(_settings, hwnd, monitor);
        if (spot is null && earlier is null)
            return;

        await Task.Delay(DelayMilliseconds);
        if (!Native.IsWindow(hwnd) || Native.IsIconic(hwnd) || _drags.Window == hwnd)
            return;
        bool maximized = Native.GetPlacement(hwnd).ShowCmd == Native.SW_SHOWMAXIMIZED; // Dropped at the top of the screen.
        if (spot is Native.RECT place)
        {
            Remember(hwnd, from, startPlace, startedMaximized);
            if (maximized)
                Native.ShowWindowAsync(hwnd, Native.SW_RESTORE);
            MoveTo(hwnd, place);
        }
        else if (earlier is Earlier size && !maximized)
        {
            Native.GetWindowRect(hwnd, out Native.RECT now);
            MoveTo(hwnd, Resize(now, size, mouse, monitor));
            if (size.Maximized)
                Native.ShowWindowAsync(hwnd, Native.SW_SHOWMAXIMIZED);
        }
    }

    private static void MoveTo(IntPtr hwnd, Native.RECT place) =>
        Native.SetWindowPos(hwnd, IntPtr.Zero, place.Left, place.Top, place.Width, place.Height,
            Native.SWP_NOZORDER | Native.SWP_NOACTIVATE | Native.SWP_ASYNCWINDOWPOS);

    /// <summary>A window's size when it isn't maximized, and whether it was.</summary>
    public readonly record struct Earlier(int Width, int Height, bool Maximized);
}
