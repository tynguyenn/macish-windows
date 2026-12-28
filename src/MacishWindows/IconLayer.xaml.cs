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

    private IntPtr _hwnd;

    /// <summary>
    /// Covers the sidebar's full area and slides the icons inside it, so they get cut off at its edges.
    /// Resizing a see-through window on every frame would be slow.
    /// </summary>
    internal void Place(Native.RECT strip, int offset, bool visible)
    {
        if (_hwnd == IntPtr.Zero)
            return;
        Icons.RenderTransform = new TranslateTransform(offset / VisualTreeHelper.GetDpi(this).DpiScaleX, 0);

        Native.GetWindowRect(_hwnd, out Native.RECT current);
        if (current.Equals(strip) && Native.IsWindowVisible(_hwnd) == visible)
            return;
        uint visibility = visible ? Native.SWP_SHOWWINDOW : Native.SWP_HIDEWINDOW;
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
