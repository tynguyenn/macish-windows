using System;
using System.Collections.Generic;
using System.Linq;

namespace MacishWindows;

/// <summary>A connected monitor, and where to draw it on the small map in Settings.</summary>
public sealed record MonitorChoice(string Id, string Name, string Label, MonitorSettings Settings, double X, double Y, double Width, double Height)
{
    public const double MapWidth = 280, MapHeight = 130;
    private const double Gap = 4;

    public static List<MonitorChoice> FindAll(AppSettings settings)
    {
        // The main one first, so the others count up from 2.
        List<IntPtr> monitors = Native.GetMonitors()
            .OrderByDescending(monitor => Native.GetMonitorInfo(monitor).Flags & Native.MONITORINFOF_PRIMARY).ToList();
        if (monitors.Count == 0)
            return new List<MonitorChoice>(); // For a moment, while displays change.
        List<Native.MONITORINFO> infos = monitors.Select(Native.GetMonitorInfo).ToList();
        int left = infos.Min(info => info.Monitor.Left), top = infos.Min(info => info.Monitor.Top);
        int width = infos.Max(info => info.Monitor.Right) - left, height = infos.Max(info => info.Monitor.Bottom) - top;
        double scale = Math.Min(MapWidth / width, MapHeight / height);
        double marginX = (MapWidth - width * scale) / 2, marginY = (MapHeight - height * scale) / 2;

        var choices = new List<MonitorChoice>();
        for (int i = 0; i < monitors.Count; i++)
        {
            Native.RECT area = infos[i].Monitor;
            bool main = (infos[i].Flags & Native.MONITORINFOF_PRIMARY) != 0;
            string label = main ? "Main" : $"{i + 1}";
            string id = Native.GetMonitorId(monitors[i]);
            choices.Add(new MonitorChoice(id,
                $"{(main ? "Main monitor" : $"Monitor {i + 1}")} ({area.Width} x {area.Height})", label,
                settings.ForMonitor(id),
                marginX + (area.Left - left) * scale, marginY + (area.Top - top) * scale,
                area.Width * scale - Gap, area.Height * scale - Gap));
        }
        return choices;
    }
}
