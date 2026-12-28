using System;
using System.Collections.Generic;
using System.Linq;

namespace MacishWindows;

/// <summary>
/// Tracks app windows on the main monitor. The window in use is the "stage";
/// the rest wait in the sidebar, in <see cref="Waiting"/>.
/// </summary>
internal sealed class WindowTracker
{
    private IntPtr _stage;

    public List<IntPtr> Waiting { get; } = new();

    public void Refresh()
    {
        List<IntPtr> open = FindWindows(Native.GetPrimaryMonitor());
        var openSet = open.ToHashSet();

        // Focus on the side monitor or desktop leaves the stage as it is.
        IntPtr foreground = Native.GetForegroundWindow();
        if (foreground != _stage && openSet.Contains(foreground))
        {
            // Swap places: the old stage takes the slot the new one came from.
            int slot = Waiting.IndexOf(foreground);
            if (slot >= 0)
                Waiting.RemoveAt(slot);
            if (openSet.Contains(_stage))
                Waiting.Insert(Math.Max(slot, 0), _stage);
            _stage = foreground;
        }

        Waiting.RemoveAll(hwnd => !openSet.Contains(hwnd));
        Waiting.AddRange(open.Where(hwnd => hwnd != _stage && !Waiting.Contains(hwnd)).ToList());
        if (!openSet.Contains(_stage))
            _stage = IntPtr.Zero;

        // A minimized window isn't on stage, so give it a card to come back from.
        if (_stage != IntPtr.Zero && Native.IsIconic(_stage))
        {
            Waiting.Insert(0, _stage);
            _stage = IntPtr.Zero;
        }
    }

    /// <summary>Whether any window on the main monitor covers part of the given area.</summary>
    public bool IsCovered(Native.RECT area)
    {
        foreach (IntPtr hwnd in Waiting.Append(_stage))
        {
            if (hwnd == IntPtr.Zero || Native.IsIconic(hwnd))
                continue;
            Native.RECT r = Native.GetVisibleBounds(hwnd);
            if (r.Left < area.Right && r.Right > area.Left && r.Top < area.Bottom && r.Bottom > area.Top)
                return true;
        }
        return false;
    }

    public bool IsStage(IntPtr hwnd) => hwnd != IntPtr.Zero && hwnd == _stage;

    public static void BringForward(IntPtr hwnd)
    {
        if (Native.IsIconic(hwnd))
            Native.ShowWindowAsync(hwnd, Native.SW_RESTORE);
        Native.SetForegroundWindow(hwnd);
    }

    private static List<IntPtr> FindWindows(IntPtr monitor)
    {
        var found = new List<IntPtr>();
        Native.EnumWindows((hwnd, _) =>
        {
            if (IsAppWindow(hwnd) && Native.GetHomeMonitor(hwnd) == monitor)
                found.Add(hwnd);
            return true;
        }, IntPtr.Zero);
        return found;
    }

    /// <summary>Roughly the windows Alt+Tab would show.</summary>
    private static bool IsAppWindow(IntPtr hwnd)
    {
        if (!Native.IsWindowVisible(hwnd) || hwnd == Native.GetShellWindow())
            return false;

        long style = Native.GetWindowLongPtr(hwnd, Native.GWL_EXSTYLE).ToInt64();
        if ((style & (Native.WS_EX_TOOLWINDOW | Native.WS_EX_NOACTIVATE)) != 0)
            return false;
        if (Native.GetWindow(hwnd, Native.GW_OWNER) != IntPtr.Zero && (style & Native.WS_EX_APPWINDOW) == 0)
            return false;

        return !Native.IsCloaked(hwnd) && Native.GetTitle(hwnd).Length > 0;
    }
}
