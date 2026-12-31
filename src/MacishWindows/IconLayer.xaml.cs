using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;

namespace MacishWindows;

/// <summary>
/// A see-through window kept exactly over the sidebar. Windows draws live previews on top of
/// everything in the sidebar's own window, so icons that overlap them have to live here.
/// </summary>
public partial class IconLayer : Window
{
    public IconLayer(IEnumerable<WindowItem> items)
    {
        InitializeComponent();
        Icons.ItemsSource = items;
    }

    private const double Overhang = 14; // Room beside the cards for shadows, and icons that stick out.

    private IntPtr _hwnd;

    /// <summary>
    /// Covers the sidebar and slides the icons inside it, so they get cut off at its edges.
    /// Resizing a see-through window on every frame would be slow.
    /// </summary>
    /// <param name="offsetX">How far the icons have slid out of the area, in pixels.</param>
    /// <param name="alongBottom">Whether the cards are in a row, rather than a column.</param>
    internal void Place(Native.RECT strip, int offsetX, int offsetY, bool alongBottom, bool visible)
    {
        if (_hwnd == IntPtr.Zero)
            return;
        double dpi = VisualTreeHelper.GetDpi(this).DpiScaleX;
        int overhang = (int)Math.Round(Overhang * dpi);
        if (alongBottom)
        {
            strip.Left -= overhang;
            strip.Right += overhang;
            offsetX += overhang;
        }
        else
        {
            strip.Top -= overhang;
            strip.Bottom += overhang;
            offsetY += overhang;
        }
        Icons.RenderTransform = new TranslateTransform(offsetX / dpi, offsetY / dpi);

        Native.GetWindowRect(_hwnd, out Native.RECT current);
        if (current.Equals(strip) && Native.IsWindowVisible(_hwnd) == visible)
            return;
        uint visibility = visible ? Native.SWP_SHOWWINDOW : Native.SWP_HIDEWINDOW | Native.SWP_NOZORDER;
        Native.SetWindowPos(_hwnd, Native.HWND_TOPMOST, strip.Left, strip.Top, strip.Width, strip.Height, Native.SWP_NOACTIVATE | visibility);
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        _hwnd = new WindowInteropHelper(this).Handle;

        // Clicks pass through to the card underneath.
        long style = Native.GetWindowLongPtr(_hwnd, Native.GWL_EXSTYLE).ToInt64();
        style |= Native.WS_EX_TOOLWINDOW | Native.WS_EX_NOACTIVATE | Native.WS_EX_TRANSPARENT;
        Native.SetWindowLongPtr(_hwnd, Native.GWL_EXSTYLE, new IntPtr(style));
    }
}
