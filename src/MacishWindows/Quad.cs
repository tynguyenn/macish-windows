using System;
using System.Windows;

namespace MacishWindows;

/// <summary>Four corners, in pixels. Unlike a rectangle, it can lean away from the viewer.</summary>
internal readonly record struct Quad(Point TopLeft, Point TopRight, Point BottomRight, Point BottomLeft)
{
    public static Quad From(Native.RECT r) =>
        new(new Point(r.Left, r.Top), new Point(r.Right, r.Top), new Point(r.Right, r.Bottom), new Point(r.Left, r.Bottom));

    /// <summary>
    /// Leans a rectangle like a wall of a hallway: the side away from the screen edge shrinks toward a point.
    /// </summary>
    /// <param name="amount">From 0 for flat to 1 for all the way to the point.</param>
    public static Quad Lean(Native.RECT rect, SidebarSide edge, Point toward, double amount)
    {
        Quad q = From(rect);
        Point Vertically(Point p) => new(p.X, p.Y + (toward.Y - p.Y) * amount);
        Point Sideways(Point p) => new(p.X + (toward.X - p.X) * amount, p.Y);
        return edge switch
        {
            SidebarSide.Left => q with { TopRight = Vertically(q.TopRight), BottomRight = Vertically(q.BottomRight) },
            SidebarSide.Right => q with { TopLeft = Vertically(q.TopLeft), BottomLeft = Vertically(q.BottomLeft) },
            _ => q with { TopLeft = Sideways(q.TopLeft), TopRight = Sideways(q.TopRight) },
        };
    }

    public static Quad Between(Quad from, Quad to, double progress)
    {
        Point Mix(Point a, Point b) => a + (b - a) * progress;
        return new Quad(Mix(from.TopLeft, to.TopLeft), Mix(from.TopRight, to.TopRight),
            Mix(from.BottomRight, to.BottomRight), Mix(from.BottomLeft, to.BottomLeft));
    }

    public Quad Offset(double x, double y)
    {
        var by = new Vector(x, y);
        return new Quad(TopLeft + by, TopRight + by, BottomRight + by, BottomLeft + by);
    }

    /// <summary>The smallest rectangle around it.</summary>
    public Native.RECT Bounds => new()
    {
        Left = (int)Math.Round(Math.Min(TopLeft.X, BottomLeft.X)),
        Top = (int)Math.Round(Math.Min(TopLeft.Y, TopRight.Y)),
        Right = (int)Math.Round(Math.Max(TopRight.X, BottomRight.X)),
        Bottom = (int)Math.Round(Math.Max(BottomLeft.Y, BottomRight.Y)),
    };
}
