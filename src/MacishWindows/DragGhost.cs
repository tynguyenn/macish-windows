using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;

namespace MacishWindows;

/// <summary>The app icon that follows the mouse while a card is dragged. Clicks pass through it.</summary>
internal sealed class DragGhost : Window
{
    private const double Size = 56;

    public DragGhost(ImageSource? icon)
    {
        Title = "macish-windows drag";
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ShowInTaskbar = false;
        ShowActivated = false;
        Topmost = true;
        IsHitTestVisible = false;
        Width = Height = Size;
        Left = Top = -10000; // Out of sight until the first move.
        var image = new Image { Source = icon, Opacity = 0.9 };
        RenderOptions.SetBitmapScalingMode(image, BitmapScalingMode.HighQuality);
        Content = image;
    }

    public void MoveTo(Native.POINT mouse)
    {
        IntPtr hwnd = new WindowInteropHelper(this).Handle;
        Native.GetWindowRect(hwnd, out Native.RECT r);
        Native.SetWindowPos(hwnd, Native.HWND_TOPMOST, mouse.X - r.Width / 2, mouse.Y - r.Height / 2, 0, 0,
            Native.SWP_NOSIZE | Native.SWP_NOACTIVATE);
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        IntPtr hwnd = new WindowInteropHelper(this).Handle;
        long style = Native.GetWindowLongPtr(hwnd, Native.GWL_EXSTYLE).ToInt64();
        style |= Native.WS_EX_TOOLWINDOW | Native.WS_EX_NOACTIVATE | Native.WS_EX_TRANSPARENT;
        Native.SetWindowLongPtr(hwnd, Native.GWL_EXSTYLE, new IntPtr(style));
    }
}
