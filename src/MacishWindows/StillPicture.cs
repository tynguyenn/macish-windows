using System;
using System.ComponentModel;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace MacishWindows;

/// <summary>
/// A still picture of part of the screen, shown right where it was taken. Clicks go through it.
/// It's a plain layered window because those appear at once, complete, while WPF needs a few frames.
/// </summary>
internal sealed class StillPicture : Form
{
    private const int Opaque = 4; // ULW_OPAQUE

    private StillPicture()
    {
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.Manual;
        Text = "macish-windows picture";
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
            var picture = new StillPicture();
            if (picture.Draw(bitmap, area))
                return picture;
            picture.Dispose();
        }
        catch (Exception e) when (e is Win32Exception or ArgumentException or ExternalException)
        {
        }
        return null;
    }

    private bool Draw(Bitmap bitmap, Native.RECT area)
    {
        IntPtr image = bitmap.GetHbitmap(), canvas = CreateCompatibleDC(IntPtr.Zero);
        IntPtr before = SelectObject(canvas, image);
        var place = new Native.POINT { X = area.Left, Y = area.Top };
        var size = new Native.SIZE { Width = area.Width, Height = area.Height };
        var start = new Native.POINT();
        bool drawn = UpdateLayeredWindow(Handle, IntPtr.Zero, ref place, ref size, canvas, ref start, 0, IntPtr.Zero, Opaque);
        SelectObject(canvas, before);
        DeleteDC(canvas);
        DeleteObject(image);
        return drawn && Native.SetWindowPos(Handle, Native.HWND_TOPMOST, 0, 0, 0, 0,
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
