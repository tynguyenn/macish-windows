using System;

namespace MacishWindows;

/// <summary>Where an app's windows go on one monitor, as shares of the area without the taskbar.</summary>
public sealed record AppSpot
{
    /// <summary>The program's file name, or the ID of a Store app.</summary>
    public string App { get; init; } = "";
    public string Name { get; init; } = "";

    /// <summary>By <see cref="Native.GetMonitorId"/>.</summary>
    public string Monitor { get; init; } = "";
    public double Left { get; init; }
    public double Top { get; init; }
    public double Width { get; init; }
    public double Height { get; init; }

    internal bool IsFor(string app, string monitor) => App.Equals(app, StringComparison.OrdinalIgnoreCase) && Monitor == monitor;

    internal Native.RECT On(Native.RECT work)
    {
        var place = new Native.RECT
        {
            Left = work.Left + (int)Math.Round(Left * work.Width),
            Top = work.Top + (int)Math.Round(Top * work.Height),
        };
        place.Right = place.Left + (int)Math.Round(Width * work.Width);
        place.Bottom = place.Top + (int)Math.Round(Height * work.Height);
        return place;
    }
}
