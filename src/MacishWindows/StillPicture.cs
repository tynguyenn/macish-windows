using System;
using System.ComponentModel;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace MacishWindows;

/// <summary>
/// A still picture, such as of part of the screen shown right where it was taken. Clicks go through it.
/// It's a plain layered window because those appear at once, complete, while WPF needs a few frames.
/// </summary>
internal sealed class StillPicture : Form
{
    private const int Opaque = 4; // ULW_OPAQUE

    private StillPicture(string title)
    {
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.Manual;
        Text = title;
    }

    protected override CreateParams CreateParams
    {
        get
        {
            CreateParams create = base.CreateParams;
            create.ExStyle |= (int)(Native.WS_EX_LAYERED | Native.WS_EX_TRANSPARENT | Native.WS_EX_TOOLWINDOW | Native.WS_EX_NOACTIVATE);
            return create;
        }
    }

    /// <summary>Returns null if the screen can't be read, such as while it's locked.</summary>
    public static StillPicture? Take(Native.RECT area)
    {
        try
        {
            using var bitmap = new Bitmap(area.Width, area.Height, PixelFormat.Format32bppRgb);
            using (Graphics graphics = Graphics.FromImage(bitmap))
                graphics.CopyFromScreen(area.Left, area.Top, 0, 0, bitmap.Size);
            var picture = new StillPicture("macish-windows picture");
            if (picture.Draw(bitmap, area.Left, area.Top, Native.HWND_TOPMOST))
                return picture;
            picture.Dispose();
        }
        catch (Exception e) when (e is Win32Exception or ArgumentException or ExternalException)
        {
        }
        return null;
    }

    /// <summary>Puts a picture where nobody sees it, to show copies of. Returns null if that fails.</summary>
    public static StillPicture? PutOutOfSight(Bitmap bitmap)
    {
        const int outOfSight = -32000;
        var picture = new StillPicture("macish-windows game");
        if (picture.Draw(bitmap, outOfSight, outOfSight, Native.HWND_BOTTOM))
            return picture;
        picture.Dispose();
        return null;
    }

    private bool Draw(Bitmap bitmap, int left, int top, IntPtr order)
    {
        IntPtr image = bitmap.GetHbitmap(), canvas = CreateCompatibleDC(IntPtr.Zero);
        IntPtr before = SelectObject(canvas, image);
        var place = new Native.POINT { X = left, Y = top };
        var size = new Native.SIZE { Width = bitmap.Width, Height = bitmap.Height };
        var start = new Native.POINT();
        bool drawn = UpdateLayeredWindow(Handle, IntPtr.Zero, ref place, ref size, canvas, ref start, 0, IntPtr.Zero, Opaque);
        SelectObject(canvas, before);
        DeleteDC(canvas);
        DeleteObject(image);
        return drawn && Native.SetWindowPos(Handle, order, 0, 0, 0, 0,
            Native.SWP_NOMOVE | Native.SWP_NOSIZE | Native.SWP_NOACTIVATE | Native.SWP_SHOWWINDOW);
    }

    [DllImport("user32.dll")]
    private static extern bool UpdateLayeredWindow(IntPtr hwnd, IntPtr screen, ref Native.POINT place, ref Native.SIZE size,
        IntPtr source, ref Native.POINT start, int color, IntPtr blend, int flags);
    [DllImport("gdi32.dll")] private static extern IntPtr CreateCompatibleDC(IntPtr canvas);
    [DllImport("gdi32.dll")] private static extern bool DeleteDC(IntPtr canvas);
    [DllImport("gdi32.dll")] private static extern IntPtr SelectObject(IntPtr canvas, IntPtr item);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr item);
}
