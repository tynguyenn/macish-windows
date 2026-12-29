using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows.Media;

namespace MacishWindows;

/// <summary>An open app that can get a saved spot in Settings.</summary>
public sealed record AppChoice(string App, string Name, ImageSource? Icon, IntPtr Window)
{
    /// <summary>Each open app once, with the window that was used last.</summary>
    /// <param name="known">Names and icons from earlier, because loading them takes a moment.</param>
    internal static List<AppChoice> FindAll(Dictionary<IntPtr, WindowItem> known)
    {
        var windows = new List<IntPtr>(); // Topmost first.
        Native.EnumWindows((hwnd, _) =>
        {
            Native.GetWindowThreadProcessId(hwnd, out uint process);
            if (process != Environment.ProcessId && WindowTracker.IsAppWindow(hwnd) && WindowPlacer.CanResize(hwnd))
                windows.Add(hwnd);
            return true;
        }, IntPtr.Zero);

        var choices = new List<AppChoice>();
        foreach (IntPtr hwnd in windows.OrderBy(Native.IsIconic))
        {
            if (WindowPlacer.GetApp(hwnd) is not string app || choices.Any(choice => choice.App.Equals(app, StringComparison.OrdinalIgnoreCase)))
                continue;
            if (!known.TryGetValue(hwnd, out WindowItem? item))
                known[hwnd] = item = new WindowItem(hwnd);
            choices.Add(new AppChoice(app, item.AppName, item.Icon, hwnd));
        }
        return choices.OrderBy(choice => choice.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
    }
}

/// <summary>A saved spot, with a small picture of where it is on its monitor.</summary>
/// <param name="CanChange">Whether its app and monitor are both there.</param>
public sealed record SpotChoice(AppSpot Spot, string MonitorName, bool CanChange, double MapWidth, double X, double Y, double Width, double Height)
{
    public const double MapHeight = 40;
    private const double Border = 2; // Around the picture.

    internal static List<SpotChoice> FindAll(AppSettings settings, List<AppChoice> open)
    {
        List<MonitorChoice> monitors = MonitorChoice.FindAll(settings);
        return settings.Spots.OrderBy(spot => spot.Name, StringComparer.CurrentCultureIgnoreCase).Select(spot =>
        {
            MonitorChoice? monitor = monitors.FirstOrDefault(monitor => monitor.Id == spot.Monitor);
            double height = MapHeight - 2 * Border, width = height * (monitor is null ? 16 / 9.0 : monitor.Width / monitor.Height);
            // Windows can stick out a little, because of their invisible borders.
            double left = Math.Clamp(spot.Left, 0, 1), top = Math.Clamp(spot.Top, 0, 1);
            double right = Math.Clamp(spot.Left + spot.Width, left, 1), bottom = Math.Clamp(spot.Top + spot.Height, top, 1);
            bool canChange = monitor is not null && open.Any(app => app.App.Equals(spot.App, StringComparison.OrdinalIgnoreCase));
            return new SpotChoice(spot, monitor?.Name ?? "A monitor that isn't connected", canChange, width + 2 * Border,
                left * width, top * height, (right - left) * width, (bottom - top) * height);
        }).ToList();
    }
}
