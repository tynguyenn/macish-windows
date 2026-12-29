using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace MacishWindows;

/// <summary>The files on the desktop, and whether Windows shows them.</summary>
internal static class DesktopIcons
{
    private static readonly string[] Folders =
    {
        Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
        Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory),
    };

    public static List<string> FindShortcuts() => FindAll().Where(ShelfItem.IsShortcut).ToList();

    public static List<string> FindFolders() => FindAll().Where(Directory.Exists).ToList();

    private static IEnumerable<string> FindAll() =>
        Folders.SelectMany(ShelfItem.In).OrderBy(Path.GetFileName, StringComparer.CurrentCultureIgnoreCase);

    /// <summary>The same as right-clicking the desktop and choosing View > Show desktop icons. Windows remembers it.</summary>
    public static bool AreHidden
    {
        get
        {
            IntPtr list = Native.FindWindowEx(FindView(), IntPtr.Zero, "SysListView32", null);
            return list != IntPtr.Zero && !Native.IsWindowVisible(list);
        }
        set
        {
            const uint command = 0x111, abortIfHung = 2;
            const int toggleIcons = 0x7402;
            IntPtr view = FindView();
            if (view != IntPtr.Zero && value != AreHidden)
                Native.SendMessageTimeout(view, command, new IntPtr(toggleIcons), IntPtr.Zero, abortIfHung, 2000, out _);
        }
    }

    /// <summary>Usually in the desktop window itself. Some wallpapers move it to a window of its own.</summary>
    private static IntPtr FindView()
    {
        const string name = "SHELLDLL_DefView";
        IntPtr view = Native.FindWindowEx(Native.GetShellWindow(), IntPtr.Zero, name, null), other = IntPtr.Zero;
        while (view == IntPtr.Zero && (other = Native.FindWindowEx(IntPtr.Zero, other, "WorkerW", null)) != IntPtr.Zero)
            view = Native.FindWindowEx(other, IntPtr.Zero, name, null);
        return view;
    }
}
