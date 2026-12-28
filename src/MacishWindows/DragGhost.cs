using System;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;

namespace MacishWindows;

/// <summary>
/// A live copy of a window that follows the mouse, while its card is dragged out of a sidebar or
/// the window is dragged into one. It's card-sized over the sidebar and full-sized elsewhere.
/// </summary>
internal sealed class DragGhost : Window
{
    private const double GrowMilliseconds = 160;
    private const double MaximizedScale = 0.5; // A full-screen copy would hide everything else.

    private readonly IntPtr _source;
    private readonly Func<Native.POINT, bool> _isOverSidebar;
    private readonly ImageSource? _icon;
    private readonly Native.SIZE _card;
    private readonly double _grabX, _grabY; // Where the mouse holds the window, from 0 to 1.
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private IntPtr _hwnd, _thumbnail;
    private Native.SIZE _fullSize;
    private double _growth; // 0 = card-sized, 1 = full size.
    private bool _dropped, _painted;

    /// <param name="card">How big the copy is over the sidebar.</param>
    /// <param name="held">Where the window or its preview is on screen now.</param>
    /// <param name="startsFullSize">Whether it starts as the window itself, not as a card.</param>
    public DragGhost(IntPtr source, ImageSource? icon, Native.SIZE card, Native.RECT held, Native.POINT mouse,
        bool startsFullSize, Func<Native.POINT, bool> isOverSidebar)
    {
        _source = source;
        _card = card;
        _isOverSidebar = isOverSidebar;
        _growth = startsFullSize ? 1 : 0;
        _grabX = Math.Clamp((mouse.X - held.Left) / (double)Math.Max(held.Width, 1), 0, 1);
        _grabY = Math.Clamp((mouse.Y - held.Top) / (double)Math.Max(held.Height, 1), 0, 1);

        Title = "macish-windows drag";
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        Background = Brushes.Transparent;
        ShowInTaskbar = false;
        ShowActivated = false;
        Topmost = true;
        Left = Top = -10000; // Out of sight until the first frame.
        Width = Height = 100;
        _icon = icon;
    }

    /// <summary>Raised once the copy is on screen.</summary>
    public event Action? Shown;

    /// <summary>Raised when the copy is away from the sidebar and has its full size.</summary>
    public event Action? FullSize;

    /// <summary>
    /// Where the window should open if dropped now, so that it lands exactly under its copy.
    /// </summary>
    public Native.RECT GetDropBounds(Native.POINT mouse)
    {
        Native.WINDOWPLACEMENT placement = Native.GetPlacement(_source);
        int width = placement.NormalPosition.Width, height = placement.NormalPosition.Height;
        bool maximized = Native.GetRestoreCommand(_source) == Native.SW_RESTORE;

        // Real windows have an invisible border on the left, right and bottom that the copy doesn't show.
        int border = maximized ? 0 : Math.Clamp((width - _fullSize.Width) / 2, 0, 20);
        var bounds = new Native.RECT
        {
            Left = mouse.X - (int)Math.Round(_grabX * (width - 2 * border)) - border,
            Top = mouse.Y - (int)Math.Round(_grabY * (height - border)),
        };

        // Keep the title bar where it can be reached.
        Native.RECT work = Native.GetMonitorInfo(Native.MonitorFromPoint(mouse, Native.MONITOR_DEFAULTTONEAREST)).Work;
        bounds.Top = Math.Max(bounds.Top, work.Top);
        bounds.Right = bounds.Left + width;
        bounds.Bottom = bounds.Top + height;
        return bounds;
    }

    /// <summary>Stays put for a moment, to cover the real window while it opens underneath.</summary>
    public async void CloseAfterDrop()
    {
        _dropped = true;
        await System.Threading.Tasks.Task.Delay(300);
        Close();
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        HwndSource host = (HwndSource)PresentationSource.FromVisual(this);
        _hwnd = host.Handle;
        Native.MakeClear(host);
        long style = Native.GetWindowLongPtr(_hwnd, Native.GWL_EXSTYLE).ToInt64();
        style |= Native.WS_EX_TOOLWINDOW | Native.WS_EX_NOACTIVATE | Native.WS_EX_TRANSPARENT;
        Native.SetWindowLongPtr(_hwnd, Native.GWL_EXSTYLE, new IntPtr(style));
        int round = Native.DWMWCP_ROUND;
        Native.DwmSetWindowAttribute(_hwnd, Native.DWMWA_WINDOW_CORNER_PREFERENCE, ref round, sizeof(int));

        if (Native.DwmRegisterThumbnail(_hwnd, _source, out _thumbnail) != 0
            || Native.DwmQueryThumbnailSourceSize(_thumbnail, out _fullSize) != 0
            || _fullSize.Width <= 0 || _fullSize.Height <= 0)
        {
            _fullSize = _card;
            // Only without a live copy. Behind one, it would flash whenever the copy appears or goes away.
            Content = new Image { Source = _icon, MaxWidth = 64, MaxHeight = 64 };
        }
        else if (Native.IsIconic(_source) && Native.GetRestoreCommand(_source) == Native.SW_RESTORE)
        {
            _fullSize.Width = (int)(_fullSize.Width * MaximizedScale);
            _fullSize.Height = (int)(_fullSize.Height * MaximizedScale);
        }
        CompositionTarget.Rendering += OnFrame;
    }

    protected override void OnClosed(EventArgs e)
    {
        base.OnClosed(e);
        CompositionTarget.Rendering -= OnFrame;
        if (_thumbnail != IntPtr.Zero)
            Native.DwmUnregisterThumbnail(_thumbnail);
    }

    private void OnFrame(object? sender, EventArgs e)
    {
        double step = _clock.Elapsed.TotalMilliseconds / GrowMilliseconds;
        _clock.Restart();
        if (_dropped)
            return;

        Native.GetCursorPos(out Native.POINT mouse);
        bool overSidebar = _isOverSidebar(mouse);
        _growth = Math.Clamp(_growth + (overSidebar ? -step : step), 0, 1);
        double eased = _growth * _growth * (3 - 2 * _growth);
        int width = (int)Math.Round(_card.Width + (_fullSize.Width - _card.Width) * eased);
        int height = (int)Math.Round(_card.Height + (_fullSize.Height - _card.Height) * eased);
        int x = mouse.X - (int)Math.Round(_grabX * width), y = mouse.Y - (int)Math.Round(_grabY * height);

        Native.SetWindowPos(_hwnd, Native.HWND_TOPMOST, x, y, width, height, Native.SWP_NOACTIVATE);
        if (_thumbnail != IntPtr.Zero)
        {
            var properties = new Native.THUMBNAIL_PROPERTIES
            {
                Flags = Native.DWM_TNP_RECTDESTINATION | Native.DWM_TNP_VISIBLE,
                Destination = new Native.RECT { Right = width, Bottom = height },
                Visible = true,
            };
            Native.DwmUpdateThumbnailProperties(_thumbnail, ref properties);
        }

        if (!_painted)
        {
            _painted = true;
            Shown?.Invoke();
        }
        if (_growth == 1 && !overSidebar)
            FullSize?.Invoke();
    }
}
