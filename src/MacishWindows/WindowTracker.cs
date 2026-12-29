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

    /// <summary>Members that are showing or minimized. Others, such as those on another virtual desktop, keep their place.</summary>
    public List<IntPtr> Open { get; private set; } = new();

    public void Update(HashSet<IntPtr> open) => Open = Windows.Where(open.Contains).ToList();


    public void MoveToFront(IntPtr hwnd)
    {
        Windows.Remove(hwnd);
        Windows.Insert(0, hwnd);
    }
}

/// <summary>
/// Tracks app windows on one monitor. The group in use is the "stage"; the rest wait in the
/// sidebar, in <see cref="Waiting"/>. Waiting windows are minimized, so if this app ever stops,
/// they can still be opened from the taskbar.
/// </summary>
internal sealed class WindowTracker
{
    // Windows need a moment to restore and take focus after we ask them to.
    private const int SettleMilliseconds = 600;
    private const int ReopenMilliseconds = 350; // Some apps close a small window right before opening their real one.

    /// <summary>Windows seen on any monitor, to tell a moved window from a new one.</summary>
    private static readonly HashSet<IntPtr> Known = new();

    private readonly IntPtr _monitor;
    private readonly HashSet<IntPtr> _strays = new();   // Waiting, but not minimized yet.
    private readonly HashSet<IntPtr> _tucked = new();   // Minimized by us.
    private readonly HashSet<IntPtr> _showing = new();  // Not minimized, last time we looked.
    private readonly List<IntPtr> _cleared = new();     // Put away to show the desktop, topmost first.
    private readonly List<WindowGroup> _replaced = new(); // Groups that made way for another one, latest last.
    private WindowGroup? _stage;
    private bool _stageHadFocus;
    private long _closedAt; // When the stage's last window was closed, or zero.
    private bool _started;
    private long _settledAt; // Compared with Environment.TickCount64.

    public WindowTracker(IntPtr monitor) => _monitor = monitor;

    public List<WindowGroup> Waiting { get; } = new();

    private IEnumerable<WindowGroup> AllGroups => _stage is null ? Waiting : Waiting.Append(_stage);

    /// <param name="oneGroupAtATime">Whether to put away every window that isn't on stage.</param>
    public void Refresh(bool oneGroupAtATime)
    {
        List<IntPtr> open = FindWindows(_monitor); // Topmost first.
        var openSet = open.ToHashSet();
        bool settled = Environment.TickCount64 >= _settledAt;

        if (_stage is not null && _stage.Windows.Count > 0 && _stage.Windows.All(IsClosed))
        {
            if (_closedAt == 0)
                _closedAt = Environment.TickCount64;
        }
        else if (_stage is not null)
        {
            _closedAt = 0;
        }

        foreach (WindowGroup group in AllGroups)
            group.Windows.RemoveAll(HasLeft);
        Waiting.RemoveAll(group => group.Windows.Count == 0);
        if (_stage?.Windows.Count == 0)
            _stage = null;

        foreach (IntPtr hwnd in open.Where(hwnd => FindGroup(hwnd) is null).ToList())
        {
            bool nothingInView = _stage is null || IsDesktopShown;
            if (_started && !nothingInView && BelongsOnStage(hwnd, _stage!))
                _stage!.Windows.Insert(0, hwnd);
            else if (_started && nothingInView && Known.Contains(hwnd) && !Native.IsIconic(hwnd))
                PutOnStage(new WindowGroup(hwnd)); // Dragged over to a monitor with nothing in view.
            else
                Waiting.Add(new WindowGroup(hwnd));
        }
        Known.UnionWith(open);

        // Focus on another monitor or the desktop leaves the stage as it is.
        IntPtr foreground = Native.GetForegroundWindow();
        if (settled && openSet.Contains(foreground) && !Native.IsIconic(foreground))
            Focus(foreground);

        if (!_started && _stage is null && open.FirstOrDefault(hwnd => !Native.IsIconic(hwnd)) is var top && top != IntPtr.Zero)
            Focus(top);
        foreach (WindowGroup group in AllGroups)
            group.Update(openSet);
        if (_stage?.Open.Count > 0)
            _stageHadFocus = IsStage(foreground);

        if (_started && oneGroupAtATime)
            StageOpenedWindow(open, settled);
        else
            _showing.UnionWith(open.Where(hwnd => !Native.IsIconic(hwnd)));
        _started = true;

        // A minimized group isn't on stage, so give it a card to come back from. While the desktop is
        // shown it keeps its place instead, and the next click on the wallpaper brings it back.
        if (settled && !IsDesktopShown && _stage is not null && _stage.Open.All(Native.IsIconic))
        {
            Waiting.Insert(0, _stage);
            _stage = null;
        }

        if (settled && open.Any(hwnd => !Native.IsIconic(hwnd)))
            IsDesktopShown = false; // Something was opened, such as a card or a taskbar button.

        if (oneGroupAtATime)
        {
            ReopenLast(open);
            TuckAway();
        }
    }

    /// <summary>
    /// Once the last window on stage is closed, brings back the group it replaced instead of leaving the
    /// monitor empty. Not after minimizing or putting away a window, because that's done to get rid of it.
    /// </summary>
    private void ReopenLast(List<IntPtr> open)
    {
        _replaced.RemoveAll(group => !Waiting.Contains(group));
        if (_closedAt == 0 || Environment.TickCount64 - _closedAt < ReopenMilliseconds)
            return;
        _closedAt = 0;
        if (IsDesktopShown || open.Any(hwnd => !Native.IsIconic(hwnd)))
            return; // Something else is there by now.
        if (_replaced.LastOrDefault(group => group.Open.Count > 0) is not WindowGroup last)
            return;
        if (_stageHadFocus)
        {
            Activate(last);
            return;
        }
        // It closed by itself, while another monitor was in use. Don't take the focus away from there.
        PutOnStage(last);
        foreach (IntPtr hwnd in last.Open.Where(Native.IsIconic))
            Native.ShowWindowAsync(hwnd, Native.GetRestoreCommand(hwnd));
        _settledAt = Environment.TickCount64 + SettleMilliseconds;
    }

    /// <summary>Whether a window is gone, or hidden in the tray. On another virtual desktop, it still counts as visible.</summary>
    private static bool IsClosed(IntPtr hwnd) => !Native.IsWindow(hwnd) || !Native.IsWindowVisible(hwnd);

    /// <summary>
    /// Puts a window that just opened on stage, even if it didn't take focus. That covers new windows,
    /// and ones that come back from the tray or the taskbar.
    /// </summary>
    private void StageOpenedWindow(List<IntPtr> open, bool settled)
    {
        List<IntPtr> showing = open.Where(hwnd => !Native.IsIconic(hwnd)).ToList();
        _showing.IntersectWith(showing);
        List<IntPtr> opened = showing.Where(hwnd => !_showing.Contains(hwnd) && (IsDesktopShown || !IsStage(hwnd))).ToList();
        if (!settled)
        {
            _showing.UnionWith(showing.Except(opened)); // Look at the others once things calm down.
            return;
        }
        _showing.UnionWith(showing);

        // If one already has focus, it's on stage. And nothing should push aside a game.
        IntPtr foreground = Native.GetForegroundWindow();
        if (opened.Count == 0 || opened.Contains(foreground) || Native.IsFullscreen(foreground, _monitor))
            return;
        Activate(FindGroup(opened[0])!);
    }
    /// <summary>Whether the desktop was cleared by <see cref="SetDesktopShown"/> and nothing has been opened since.</summary>
    public bool IsDesktopShown { get; private set; }

    /// <summary>Puts every window away to show the desktop, or brings the same ones back.</summary>
    public void SetDesktopShown(bool shown)
    {
        if (shown == IsDesktopShown)
            return;
        if (shown)
            ShowDesktop();
        else
            LeaveDesktop();
        _settledAt = Environment.TickCount64 + SettleMilliseconds;
    }

    private void ShowDesktop()
    {
        IsDesktopShown = true;
        _cleared.Clear();
        _cleared.AddRange(FindWindows(_monitor).Where(hwnd => !Native.IsIconic(hwnd))); // Topmost first.
        foreach (IntPtr hwnd in _cleared)
        {
            Native.ShowWindowAsync(hwnd, Native.SW_SHOWMINNOACTIVE);
            _tucked.Add(hwnd);
        }
    }

    private void LeaveDesktop()
    {
        IsDesktopShown = false;
        List<IntPtr> back = _cleared.Where(hwnd => Native.IsWindow(hwnd) && FindGroup(hwnd) is not null).ToList();
        _cleared.Clear();
        _tucked.ExceptWith(back);
        if (back.Count == 0)
            return;
        foreach (IntPtr hwnd in back.Skip(1).Where(Native.IsIconic))
            Native.ShowWindowAsync(hwnd, Native.GetRestoreCommand(hwnd));
        Activate(FindGroup(back[0])!);
        StackBehind(back[0], back.Skip(1)); // Each app restores in its own time, so set the order here.
    }
    /// <summary>Whether any window on this monitor covers part of the given area.</summary>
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

    /// <summary>The windows in use that are showing, topmost first.</summary>
    public IEnumerable<IntPtr> StageWindows => _stage is null ? [] : _stage.Open.Where(hwnd => !Native.IsIconic(hwnd));

    public bool IsStage(IntPtr hwnd) => _stage is not null && _stage.Open.Contains(hwnd);

    /// <summary>Puts a waiting group on stage. The one that was there goes back to the sidebar.</summary>
    public void Activate(WindowGroup group)
    {
        IsDesktopShown = false;
        if (group != _stage)
            PutOnStage(group);
        BringForward(group);
        _settledAt = Environment.TickCount64 + SettleMilliseconds;
    }

    /// <summary>Adds a waiting group to the windows in use, and shows them all.</summary>
    public void AddToStage(WindowGroup group)
    {
        if (_stage is not null && group != _stage && !IsDesktopShown)
        {
            Waiting.Remove(group);
            _stage.Windows.InsertRange(0, group.Windows);
            _stage.Open.InsertRange(0, group.Open);
            group = _stage;
        }
        Activate(group);
    }

    /// <summary>Lets go of a waiting group that is moving to another monitor. The sidebar there picks it up.</summary>
    public void Release(WindowGroup group)
    {
        Waiting.Remove(group);
        _tucked.ExceptWith(group.Windows);
    }

    /// <summary>Lets go of one waiting window, so that it can be opened by itself.</summary>
    /// <param name="join">Whether it opens here, next to the windows in use, or on another monitor.</param>
    public void TakeOut(IntPtr hwnd, bool join)
    {
        WindowGroup? group = FindGroup(hwnd);
        if (group is null || group == _stage)
            return;
        group.Windows.Remove(hwnd);
        group.Open.Remove(hwnd);
        Waiting.RemoveAll(other => other.Windows.Count == 0);
        _tucked.Remove(hwnd);
        if (!join)
            return;
        IsDesktopShown = false;
        if (_stage is null)
        {
            _stage = new WindowGroup(hwnd);
        }
        else
        {
            _stage.Windows.Insert(0, hwnd);
        }
        _stage.Open.Insert(0, hwnd);
        _showing.Add(hwnd);
        _settledAt = Environment.TickCount64 + SettleMilliseconds;
    }

    /// <summary>Takes one window out of its group and gives it its own card.</summary>
    /// <param name="bounds">Where the window should be when it comes back.</param>
    /// <param name="maximized">Whether it should come back maximized.</param>
    public void SendToSidebar(IntPtr hwnd, Native.RECT bounds, bool maximized)
    {
        WindowGroup? group = FindGroup(hwnd);
        group?.Windows.Remove(hwnd);
        group?.Open.Remove(hwnd);
        if (_stage?.Windows.Count == 0)
            _stage = null;
        Waiting.RemoveAll(other => other.Windows.Count == 0);
        Waiting.Insert(0, new WindowGroup(hwnd));

        // Move it back before minimizing. SetWindowPlacement could do both, but Windows doesn't always
        // reopen the window at the position it was given.
        // Wait for the move, or the window could still count as being on the next monitor. A frozen app would
        // make us wait forever, so that one stays where it was dropped.
        if (!Native.IsHungAppWindow(hwnd))
            Native.SetWindowPos(hwnd, IntPtr.Zero, bounds.Left, bounds.Top, bounds.Width, bounds.Height,
                Native.SWP_NOZORDER | Native.SWP_NOACTIVATE);
        if (maximized)
            Native.ShowWindowAsync(hwnd, Native.SW_SHOWMAXIMIZED);
        Native.ShowWindowAsync(hwnd, Native.SW_MINIMIZE);
        _tucked.Add(hwnd);
        _showing.Add(hwnd); // So it doesn't count as just opened, if it's slow to minimize.
        _settledAt = Environment.TickCount64 + SettleMilliseconds;
    }

    /// <summary>Moves all windows from one waiting group into another.</summary>
    public void Combine(WindowGroup from, WindowGroup into)
    {
        into.Windows.AddRange(from.Windows);
        Waiting.Remove(from);
    }

    /// <summary>Gives every window in a waiting group its own card again.</summary>
    public void Separate(WindowGroup group)
    {
        int slot = Waiting.IndexOf(group);
        if (slot < 0 || group.Windows.Count < 2)
            return;
        Waiting.RemoveAt(slot);
        Waiting.InsertRange(slot, group.Windows.Select(hwnd => new WindowGroup(hwnd)));
    }

    /// <summary>Brings back every window we minimized, behind the ones in use.</summary>
    public void RestoreAll()
    {
        foreach (IntPtr hwnd in _tucked.Where(hwnd => Native.IsWindow(hwnd) && Native.IsIconic(hwnd)))
        {
            Native.ShowWindowAsync(hwnd, Native.GetRestoreCommand(hwnd));
            Native.SetWindowPos(hwnd, Native.HWND_BOTTOM, 0, 0, 0, 0,
                Native.SWP_NOMOVE | Native.SWP_NOSIZE | Native.SWP_NOACTIVATE | Native.SWP_ASYNCWINDOWPOS);
        }
        _tucked.Clear();
        IsDesktopShown = false;
    }

    private static void BringForward(WindowGroup group)
    {
        if (group.Open.Count == 0)
            return;
        IntPtr front = group.Open[0];
        foreach (IntPtr hwnd in group.Open.Skip(1).Where(Native.IsIconic))
            Native.ShowWindowAsync(hwnd, Native.GetRestoreCommand(hwnd));
        if (Native.IsIconic(front))
            Native.ShowWindowAsync(front, Native.SW_RESTORE);
        Native.SetForegroundWindow(front);
        StackBehind(front, group.Open.Skip(1));
    }

    private static void StackBehind(IntPtr above, IEnumerable<IntPtr> windows)
    {
        foreach (IntPtr hwnd in windows)
        {
            Native.SetWindowPos(hwnd, above, 0, 0, 0, 0,
                Native.SWP_NOMOVE | Native.SWP_NOSIZE | Native.SWP_NOACTIVATE | Native.SWP_ASYNCWINDOWPOS);
            above = hwnd;
        }
    }

    /// <summary>Minimizes waiting windows. New ones get one refresh to take focus and claim the stage first.</summary>
    private void TuckAway()
    {
        List<IntPtr> showing = Waiting.SelectMany(group => group.Open).Where(hwnd => !Native.IsIconic(hwnd)).ToList();
        IntPtr foreground = Native.GetForegroundWindow();
        foreach (IntPtr hwnd in showing.Where(_strays.Contains))
        {
            // Windows can refuse to give the new window focus. This passes it on from the old one.
            Native.ShowWindowAsync(hwnd, hwnd == foreground ? Native.SW_MINIMIZE : Native.SW_SHOWMINNOACTIVE);
            _tucked.Add(hwnd);
        }
        _strays.Clear();
        _strays.UnionWith(showing);
    }

    private void Focus(IntPtr hwnd)
    {
        WindowGroup group = FindGroup(hwnd)!;
        group.MoveToFront(hwnd);
        if (group != _stage)
            PutOnStage(group);
    }

    /// <summary>Swaps places: the old stage takes the slot the new one came from.</summary>
    private void PutOnStage(WindowGroup group)
    {
        int slot = Waiting.IndexOf(group);
        if (slot >= 0)
            Waiting.RemoveAt(slot);
        if (_stage is not null)
        {
            Waiting.Insert(Math.Max(slot, 0), _stage);
            _strays.UnionWith(_stage.Windows); // No need to wait before putting these away.
            _replaced.Remove(_stage);
            _replaced.Add(_stage);
        }
        _stage = group;
    }

    private WindowGroup? FindGroup(IntPtr hwnd) => AllGroups.FirstOrDefault(group => group.Windows.Contains(hwnd));

    /// <summary>Whether a window closed or moved to another monitor.</summary>
    private bool HasLeft(IntPtr hwnd) =>
        !Native.IsWindow(hwnd) || (Native.IsWindowVisible(hwnd) && Native.GetHomeMonitor(hwnd) != _monitor);

    /// <summary>
    /// A window dragged over from another monitor joins the windows in use. So does a new window
    /// from the same app, or a sign-in popup would put away the page that opened it.
    /// </summary>
    private static bool BelongsOnStage(IntPtr hwnd, WindowGroup stage)
    {
        if (Native.IsIconic(hwnd))
            return false;
        if (Known.Contains(hwnd))
            return true;
        Native.GetWindowThreadProcessId(hwnd, out uint process);
        if (process == Environment.ProcessId)
            return true; // Our settings window.
        // All Store apps share this process, so it says nothing about them.
        if (StoreApp.IsHost(Native.GetProcessPath(hwnd)))
            return false;
        return stage.Windows.Any(other =>
        {
            Native.GetWindowThreadProcessId(other, out uint otherProcess);
            return otherProcess == process;
        });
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
    public static bool IsAppWindow(IntPtr hwnd)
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
