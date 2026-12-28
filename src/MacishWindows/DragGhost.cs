using System;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;

namespace MacishWindows;

/// <summary>
/// A live copy of a window that follows the mouse, while its card is dragged out of a sidebar or
/// the window is dragged into one. It's card-sized over the sidebar, or on its way there, and full-sized elsewhere.
/// </summary>
internal sealed class DragGhost : Window
{
    private const double GrowMilliseconds = 160;
    private const double SettleMilliseconds = 45; // How quickly it shifts when the mouse should hold another corner.
    private const double CornerPadding = 120;     // From each edge to the mouse: 1.25 inches, clear of the close button.
    private const int AppearMilliseconds = 50;    // The card stays until the copy is surely on screen.
    private const double MaximizedScale = 0.5; // A full-screen copy would hide everything else.

    private readonly IntPtr _source;
    private readonly Func<Native.POINT, bool> _isOverSidebar;
    private readonly ImageSource? _icon;
    private readonly Native.SIZE _card;
    private readonly Func<Native.POINT, double, Point>? _findCorner;
    private readonly double _grabX, _grabY; // Where the mouse picked it up, from 0 to 1.
    private Vector? _hold;                  // From the full-sized copy's corner to the mouse.
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private readonly Func<Native.RECT, Quad> _lean;
    private IntPtr _hwnd;
    private LiveCanvas? _canvas;
    private LiveCopy? _copy, _smallCopy; // The small one is drawn with fewer pixels, or its text would look jagged.
    private bool _rounded;
    private Native.SIZE _fullSize;
    private double _growth; // 0 = card-sized, 1 = full size.
    private readonly Stopwatch _sincePlaced = new();
    private bool _dropped, _shown;

    /// <param name="card">How big the copy is over the sidebar.</param>
    /// <param name="held">Where the window or its preview is on screen now.</param>
    /// <param name="findCorner">
    /// Which part of the full-sized window to hold it by, from (0, 0) for the top left to (1, 1) for the bottom right.
    /// It's given the mouse position and how far along the card the mouse was. Null for a window that is already
    /// being dragged, which starts at full size and stays where it was picked up.
    /// </param>
    public DragGhost(IntPtr source, ImageSource? icon, Native.SIZE card, Native.RECT held, Native.POINT mouse,
        Func<Native.POINT, double, Point>? findCorner, Func<Native.POINT, bool> isOverSidebar, Func<Native.RECT, Quad> lean)
    {
        _source = source;
        _card = card;
        _isOverSidebar = isOverSidebar;
        _lean = lean;
        _findCorner = findCorner;
        _growth = findCorner is null ? 1 : 0;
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
        Vector hold = FindHold(mouse, width - 2 * border, height - border);
        var bounds = new Native.RECT
        {
            Left = mouse.X - (int)Math.Round(hold.X) - border,
            Top = mouse.Y - (int)Math.Round(hold.Y),
        };

        // Keep the title bar where it can be reached.
        Native.RECT work = Native.GetMonitorInfo(Native.MonitorFromPoint(mouse, Native.MONITOR_DEFAULTTONEAREST)).Work;
        bounds.Top = Math.Max(bounds.Top, work.Top);
        bounds.Right = bounds.Left + width;
        bounds.Bottom = bounds.Top + height;
        return bounds;
    }

    /// <summary>How far the mouse should be from the top left corner of a full-sized window.</summary>
    private Vector FindHold(Native.POINT mouse, int width, int height)
    {
        if (_findCorner is null)
            return new Vector(_grabX * width, _grabY * height);
        Point corner = _findCorner(mouse, _grabX);
        double padding = CornerPadding * VisualTreeHelper.GetDpi(this).DpiScaleX;
        double paddingX = Math.Min(padding, width / 2.0), paddingY = Math.Min(padding, height / 2.0);
        double x = paddingX + corner.X * (width - 2 * paddingX);
        double y = paddingY + corner.Y * (height - 2 * paddingY);

        // Don't let it hang off the sides or the top of the screen.
        Native.RECT work = Native.GetMonitorInfo(Native.MonitorFromPoint(mouse, Native.MONITOR_DEFAULTTONEAREST)).Work;
        x = Math.Min(Math.Max(x, mouse.X + width - work.Right), mouse.X - work.Left);
        y = Math.Min(y, mouse.Y - work.Top);
        return new Vector(x, y);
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
        SetRounded(false);

        _canvas = new LiveCanvas(_hwnd);
        _copy = _canvas.Add(_source);
        _smallCopy = LiveCanvas.CanTilt ? _canvas.Add(_source) : null;
        _fullSize = _copy?.SourceSize ?? default;
        if (_fullSize.Width <= 0 || _fullSize.Height <= 0)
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
        _canvas?.Dispose();
    }

    /// <summary>Rounded windows get a shadow and an outline, which only fit while the copy is flat.</summary>
    private void SetRounded(bool rounded)
    {
        _rounded = rounded;
        int corners = rounded ? Native.DWMWCP_ROUND : Native.DWMWCP_DONOTROUND;
        Native.DwmSetWindowAttribute(_hwnd, Native.DWMWA_WINDOW_CORNER_PREFERENCE, ref corners, sizeof(int));
    }

    private void OnFrame(object? sender, EventArgs e)
    {
        double milliseconds = _clock.Elapsed.TotalMilliseconds, step = milliseconds / GrowMilliseconds;
        _clock.Restart();
        if (_dropped)
            return;

        Native.GetCursorPos(out Native.POINT mouse);
        bool overSidebar = _isOverSidebar(mouse);
        _growth = Math.Clamp(_growth + (overSidebar ? -step : step), 0, 1);
        double eased = _growth * _growth * (3 - 2 * _growth);
        int width = (int)Math.Round(_card.Width + (_fullSize.Width - _card.Width) * eased);
        int height = (int)Math.Round(_card.Height + (_fullSize.Height - _card.Height) * eased);

        // Ease over to a new corner, instead of jumping.
        Vector target = FindHold(mouse, _fullSize.Width, _fullSize.Height);
        Vector hold = _hold ?? target;
        hold += (target - hold) * (1 - Math.Exp(-milliseconds / SettleMilliseconds));
        _hold = hold;
        var cardHold = new Vector(_grabX * _card.Width, _grabY * _card.Height);
        Vector offset = cardHold + (hold - cardHold) * eased;
        int x = mouse.X - (int)Math.Round(offset.X), y = mouse.Y - (int)Math.Round(offset.Y);

        // Tilted like a card in the sidebar, and flat once it's full-sized.
        var flat = new Native.RECT { Left = x, Top = y, Right = x + width, Bottom = y + height };
        Quad place = Quad.Between(_lean(flat), Quad.From(flat), eased);
        Native.RECT around = place.Bounds;
        if (_rounded != (_growth == 1))
            SetRounded(_growth == 1);
        Native.SetWindowPos(_hwnd, Native.HWND_TOPMOST, around.Left, around.Top, around.Width, around.Height, Native.SWP_NOACTIVATE);
        // Both have a fixed size, because changing it while moving would make the copy jump.
        bool small = _smallCopy is not null && _growth < 0.3;
        LiveCopy? shown = small ? _smallCopy : _copy;
        shown?.Show(place.Offset(-around.Left, -around.Top), small ? _card : shown.SourceSize, layer: 0);
        (small ? _copy : _smallCopy)?.Hide();
        _canvas?.Commit();
        _sincePlaced.Start();
        if (!_shown && _sincePlaced.ElapsedMilliseconds >= AppearMilliseconds)
        {
            _shown = true;
            Shown?.Invoke();
        }
        if (_growth == 1 && !overSidebar)
            FullSize?.Invoke();
    }
}
