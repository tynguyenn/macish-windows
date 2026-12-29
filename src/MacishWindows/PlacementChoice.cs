using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows.Media;

namespace MacishWindows;

/// <summary>An open window whose spot can be saved in Settings.</summary>
public sealed record OpenWindowChoice(string Name, string Monitor, ImageSource? Icon, AppSpot Spot, bool IsNew)
{
    /// <param name="known">Names and icons from earlier, because loading them takes a moment.</param>
    internal static List<OpenWindowChoice> FindAll(AppSettings settings, Dictionary<IntPtr, WindowItem> known)
    {
        var windows = new List<IntPtr>();
        Native.EnumWindows((hwnd, _) =>
        {
            Native.GetWindowThreadProcessId(hwnd, out uint process);
            if (process != Environment.ProcessId && WindowTracker.IsAppWindow(hwnd) && WindowPlacer.CanResize(hwnd))
                windows.Add(hwnd);
            return true;
        }, IntPtr.Zero);

        List<MonitorChoice> monitors = MonitorChoice.FindAll(settings);
        var choices = new List<OpenWindowChoice>();
        foreach (IntPtr hwnd in windows)
        {
            if (!known.TryGetValue(hwnd, out WindowItem? item))
                known[hwnd] = item = new WindowItem(hwnd);
            if (WindowPlacer.Measure(hwnd, item.AppName) is not AppSpot spot)
                continue;
            bool isNew = settings.FindSpot(spot.App, spot.Monitor)?.IsNear(spot) != true;
            choices.Add(new OpenWindowChoice(item.AppName, SpotChoice.NameMonitor(settings, monitors, spot.Monitor), item.Icon, spot, isNew));
        }
        return choices.OrderBy(choice => choice.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
    }
}

/// <summary>A saved spot, with a small picture of where it is on its monitor.</summary>
public sealed record SpotChoice(AppSpot Spot, string Monitor, double MapWidth, double X, double Y, double Width, double Height)
{
    public const double MapHeight = 40;
    private const double Border = 2; // Around the picture.

    internal static List<SpotChoice> FindAll(AppSettings settings)
    {
        List<MonitorChoice> monitors = MonitorChoice.FindAll(settings);
        return settings.Spots.OrderBy(spot => spot.Name, StringComparer.CurrentCultureIgnoreCase).Select(spot =>
        {
            MonitorChoice? monitor = Find(settings, monitors, spot.Monitor);
            double height = MapHeight - 2 * Border, width = height * (monitor is null ? 16 / 9.0 : monitor.Width / monitor.Height);
            // Windows can stick out a little, because of their invisible borders.
            double left = Math.Clamp(spot.Left, 0, 1), top = Math.Clamp(spot.Top, 0, 1);
            double right = Math.Clamp(spot.Left + spot.Width, left, 1), bottom = Math.Clamp(spot.Top + spot.Height, top, 1);
            return new SpotChoice(spot, NameMonitor(settings, monitors, spot.Monitor), width + 2 * Border,
                left * width, top * height, (right - left) * width, (bottom - top) * height);
        }).ToList();
    }

    internal static string NameMonitor(AppSettings settings, List<MonitorChoice> monitors, string id) =>
        Find(settings, monitors, id)?.Name ?? "A monitor that isn't connected";

    private static MonitorChoice? Find(AppSettings settings, List<MonitorChoice> monitors, string id) =>
        settings.Monitors.TryGetValue(id, out MonitorSettings? found) ? monitors.FirstOrDefault(monitor => monitor.Settings == found) : null;
}
