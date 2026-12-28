using System;
using System.Collections.Generic;
using System.Linq;

namespace MacishWindows;

/// <summary>Windows that share one card. Most windows are in a group of their own.</summary>
internal sealed class WindowGroup
{
    public WindowGroup(IntPtr hwnd) => Windows.Add(hwnd);

    /// <summary>Every member, most recently used first.</summary>
    public List<IntPtr> Windows { get; } = new();

    /// <summary>Members on the main monitor right now. The others keep their place in the group.</summary>
    public List<IntPtr> Open { get; private set; } = new();

    public void Update(HashSet<IntPtr> open)
    {
        Windows.RemoveAll(hwnd => !Native.IsWindow(hwnd));
        Open = Windows.Where(open.Contains).ToList();
    }

    public void MoveToFront(IntPtr hwnd)
    {
        Windows.Remove(hwnd);
        Windows.Insert(0, hwnd);
    }
}

/// <summary>
/// Tracks app windows on the main monitor. The group in use is the "stage";
/// the rest wait in the sidebar, in <see cref="Waiting"/>.
/// </summary>
internal sealed class WindowTracker
{
    private WindowGroup? _stage;

    public List<WindowGroup> Waiting { get; } = new();

    private IEnumerable<WindowGroup> AllGroups => _stage is null ? Waiting : Waiting.Append(_stage);

    public void Refresh()
    {
        List<IntPtr> open = FindWindows(Native.GetPrimaryMonitor());

        // Focus on the side monitor or desktop leaves the stage as it is.
        IntPtr foreground = Native.GetForegroundWindow();
        if (open.Contains(foreground))
        {
            WindowGroup group = FindGroup(foreground) ?? new WindowGroup(foreground);
            group.MoveToFront(foreground);
            if (group != _stage)
                PutOnStage(group);
        }

        foreach (IntPtr hwnd in open.Where(hwnd => FindGroup(hwnd) is null).ToList())
            Waiting.Add(new WindowGroup(hwnd));

        var openSet = open.ToHashSet();
        foreach (WindowGroup group in AllGroups)
            group.Update(openSet);
        Waiting.RemoveAll(group => group.Windows.Count == 0);

        // A minimized group isn't on stage, so give it a card to come back from.
        if (_stage is not null && _stage.Open.All(Native.IsIconic))
        {
            if (_stage.Windows.Count > 0)
                Waiting.Insert(0, _stage);
            _stage = null;
        }
    }

    /// <summary>Whether any window on the main monitor covers part of the given area.</summary>
    public bool IsCovered(Native.RECT area)
    {
        foreach (IntPtr hwnd in AllGroups.SelectMany(group => group.Open))
        {
            if (Native.IsIconic(hwnd))
                continue;
            Native.RECT r = Native.GetVisibleBounds(hwnd);
            if (r.Left < area.Right && r.Right > area.Left && r.Top < area.Bottom && r.Bottom > area.Top)
                return true;
        }
        return false;
    }

    public bool IsStage(IntPtr hwnd) => _stage is not null && _stage.Open.Contains(hwnd);

    /// <summary>Moves all windows from one group into another.</summary>
    public void Combine(WindowGroup from, WindowGroup into)
    {
        into.Windows.AddRange(from.Windows);
        Waiting.Remove(from);
    }

    /// <summary>Adds a waiting group to the windows in use, and shows them all.</summary>
    public void AddToStage(WindowGroup group)
    {
        if (_stage is not null)
        {
            Waiting.Remove(group);
            _stage.Windows.InsertRange(0, group.Windows);
            _stage.Open.InsertRange(0, group.Open);
            group = _stage;
        }
        BringForward(group);
    }

    /// <summary>Gives every window in the group its own card again.</summary>
    public void Separate(WindowGroup group)
    {
        int slot = Waiting.IndexOf(group);
        if (slot < 0 || group.Windows.Count < 2)
            return;
        Waiting.RemoveAt(slot);
        Waiting.InsertRange(slot, group.Windows.Select(hwnd => new WindowGroup(hwnd)));
    }

    public static void BringForward(WindowGroup group)
    {
        if (group.Open.Count == 0)
            return;
        IntPtr front = group.Open[0];
        foreach (IntPtr hwnd in group.Open.Skip(1).Where(Native.IsIconic))
            Native.ShowWindowAsync(hwnd, Native.SW_SHOWNOACTIVATE);
        if (Native.IsIconic(front))
            Native.ShowWindowAsync(front, Native.SW_RESTORE);
        Native.SetForegroundWindow(front);

        // Stack the rest directly behind it, in order.
        IntPtr above = front;
        foreach (IntPtr hwnd in group.Open.Skip(1))
        {
            Native.SetWindowPos(hwnd, above, 0, 0, 0, 0,
                Native.SWP_NOMOVE | Native.SWP_NOSIZE | Native.SWP_NOACTIVATE | Native.SWP_ASYNCWINDOWPOS);
            above = hwnd;
        }
    }

    private WindowGroup? FindGroup(IntPtr hwnd) => AllGroups.FirstOrDefault(group => group.Windows.Contains(hwnd));

    /// <summary>Swaps places: the old stage takes the slot the new one came from.</summary>
    private void PutOnStage(WindowGroup group)
    {
        int slot = Waiting.IndexOf(group);
        if (slot >= 0)
            Waiting.RemoveAt(slot);
        if (_stage is not null)
            Waiting.Insert(Math.Max(slot, 0), _stage);
        _stage = group;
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
