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
    private const double GrowMilliseconds = 200;
    private const double SettleMilliseconds = 45; // How quickly it shifts when the mouse should hold another corner.
    private const int AppearMilliseconds = 50;    // The card stays until the copy is surely on screen.
    private const double LandMilliseconds = 140;  // To its final place, if it wasn't there yet when dropped.
    private const int RestoreMilliseconds = 280;  // How long Windows' own animation takes, which stays hidden.
    private const int LongestMilliseconds = 1200; // Stop waiting for an app that doesn't open.
    private const int CoverMilliseconds = 100;    // The picture stays on top while the real window redraws.
    private const double MaximizedScale = 0.5; // A full-screen copy would hide everything else.

    private readonly IntPtr _source;
    private readonly Func<Native.POINT, bool> _isOverSidebar;
    private readonly ImageSource? _icon;
    private readonly Native.SIZE _card;
    private readonly Func<Native.POINT, double, Point>? _findCorner;
    private readonly double _cornerPadding; // From each edge to the mouse, at 100% scale.
    private readonly double _grabX, _grabY; // Where the mouse picked it up, from 0 to 1.
    private Vector? _hold;                  // From the full-sized copy's corner to the mouse.
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private readonly Func<Native.RECT, Quad> _lean;
    private IntPtr _hwnd;
    private LiveCanvas? _canvas;
    private LiveCopy? _copy, _smallCopy; // The small one is drawn with fewer pixels, or its text would look jagged.
    private Native.SIZE _fullSize;
    private double _growth; // 0 = card-sized, 1 = full size.
    private readonly Stopwatch _sincePlaced = new();
    private bool _shown;
    private Quad _place;
    private Quad _landFrom, _landTo;
    private readonly Stopwatch _landClock = new();
    private Action? _open; // Only while landing.
    private WindowVeil? _veil;
    private StillPicture? _picture;

    /// <param name="card">How big the copy is over the sidebar.</param>
    /// <param name="held">Where the window or its preview is on screen now.</param>
    /// <param name="findCorner">
    /// Which part of the full-sized window to hold it by, from (0, 0) for the top left to (1, 1) for the bottom right.
    /// It's given the mouse position and how far along the card the mouse was. Null for a window that is already
    /// being dragged, which starts at full size and stays where it was picked up.
    /// </param>
    /// <param name="cornerPadding">How far in from that corner to hold it, in pixels at 100% scale.</param>
    public DragGhost(IntPtr source, ImageSource? icon, Native.SIZE card, Native.RECT held, Native.POINT mouse,
        Func<Native.POINT, double, Point>? findCorner, Func<Native.POINT, bool> isOverSidebar, Func<Native.RECT, Quad> lean, double cornerPadding = 0)
    {
        _source = source;
        _card = card;
        _isOverSidebar = isOverSidebar;
        _lean = lean;
        _cornerPadding = cornerPadding;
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
    /// Where the window should open if dropped now, and the part of that which is visible.
    /// </summary>
    public (Native.RECT Window, Native.RECT Visible) GetDropBounds(Native.POINT mouse)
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
        Native.RECT visible = bounds;
        visible.Left += border;
        visible.Right -= border;
        visible.Bottom -= border;
        return (bounds, visible);
    }

    /// <summary>How far the mouse should be from the top left corner of a full-sized window.</summary>
    private Vector FindHold(Native.POINT mouse, int width, int height)
    {
        if (_findCorner is null)
            return new Vector(_grabX * width, _grabY * height);
        Point corner = _findCorner(mouse, _grabX);
        double padding = _cornerPadding * VisualTreeHelper.GetDpi(this).DpiScaleX;
        double paddingX = Math.Min(padding, width / 2.0), paddingY = Math.Min(padding, height / 2.0);
        double x = paddingX + corner.X * (width - 2 * paddingX);
        double y = paddingY + corner.Y * (height - 2 * paddingY);

        // Don't let it hang off the sides or the top of the screen.
        Native.RECT work = Native.GetMonitorInfo(Native.MonitorFromPoint(mouse, Native.MONITOR_DEFAULTTONEAREST)).Work;
        x = Math.Min(Math.Max(x, mouse.X + width - work.Right), mouse.X - work.Left);
        y = Math.Min(y, mouse.Y - work.Top);
        return new Vector(x, y);
    }

    /// <summary>
    /// Goes to the place where the window will open, then opens it there and closes. The window itself
    /// stays hidden until it's ready, because many apps are black for a moment.
    /// </summary>
    public void Land(Native.RECT target, Action open)
    {
        _open = open;
        _landFrom = _place;
        _landTo = Quad.From(target);
        _growth = 1;
        _landClock.Start();
        if (_copy is null || !_shown)
            LandNow();
    }

    /// <summary>Opens the window right away, such as when another drag begins.</summary>
    public void LandNow()
    {
        if (_open is not Action open)
            return;
        _open = null;
        CompositionTarget.Rendering -= OnFrame;
        if (_copy is not null)
        {
            DrawCopy(_landTo);
            Freeze();
            if (!Native.IsHungAppWindow(_source)) // Hiding a frozen app's window would freeze us too.
                _veil = WindowVeil.TryCreate(_source);
        }
        open();
        CloseWhenReady();
    }

    private async void CloseWhenReady()
    {
        var clock = Stopwatch.StartNew();
        while (clock.ElapsedMilliseconds < RestoreMilliseconds
            || (Native.IsIconic(_source) && clock.ElapsedMilliseconds < LongestMilliseconds))
            await System.Threading.Tasks.Task.Delay(20);
        _veil?.Dispose();
        await System.Threading.Tasks.Task.Delay(CoverMilliseconds);
        Close();
    }

    /// <summary>Swaps the live copy for a still picture of it, which can't turn black while the app opens.</summary>
    private void Freeze()
    {
        Native.DwmFlush(); // Have the copy at its final place first.
        Native.DwmFlush();
        _picture = StillPicture.Take(_landTo.Bounds);
        if (_picture is null)
            return; // Keep the live copy.
        Native.DwmFlush();
        Native.DwmFlush();
        _copy?.Hide();
        _smallCopy?.Hide();
        _canvas?.Commit();
        Native.DwmFlush();
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        HwndSource host = (HwndSource)PresentationSource.FromVisual(this);
        _hwnd = host.Handle;
        Native.MakeClear(host);
        Native.MarkNotFullscreen(_hwnd);
        long style = Native.GetWindowLongPtr(_hwnd, Native.GWL_EXSTYLE).ToInt64();
        style |= Native.WS_EX_TOOLWINDOW | Native.WS_EX_NOACTIVATE | Native.WS_EX_TRANSPARENT;
        Native.SetWindowLongPtr(_hwnd, Native.GWL_EXSTYLE, new IntPtr(style));

        _canvas = new LiveCanvas(_hwnd);
        _copy = _canvas.Add(_source);
        _smallCopy = LiveCanvas.CanTilt ? _canvas.Add(_source) : null;
        _fullSize = _copy?.SourceSize ?? default;
        if (_fullSize.Width <= 0 || _fullSize.Height <= 0)
        {
            _fullSize = _card;
            _copy = null;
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
        _veil?.Dispose(); // Or the window would stay invisible.
        _picture?.Dispose();
        _canvas?.Dispose();
    }

    private void OnFrame(object? sender, EventArgs e)
    {
        double milliseconds = _clock.Elapsed.TotalMilliseconds, step = milliseconds / GrowMilliseconds;
        _clock.Restart();
        if (_open is not null)
        {
            bool isThere = (_landFrom.TopLeft - _landTo.TopLeft).Length < 2 && (_landFrom.BottomRight - _landTo.BottomRight).Length < 2;
            double progress = isThere ? 1 : Math.Min(_landClock.Elapsed.TotalMilliseconds / LandMilliseconds, 1);
            if (progress == 1)
                LandNow();
            else
                DrawCopy(Quad.Between(_landFrom, _landTo, 1 - Math.Pow(1 - progress, 3)));
            return;
        }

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
        _place = place;
        if (_copy is null)
            PlaceWindow(place.Bounds); // Just an icon.
        else
            DrawCopy(place);
        _sincePlaced.Start();
        if (!_shown && _sincePlaced.ElapsedMilliseconds >= AppearMilliseconds)
        {
            _shown = true;
            Shown?.Invoke();
        }
        if (_growth == 1 && !overSidebar)
            FullSize?.Invoke();
    }

    /// <summary>
    /// The window covers every monitor and stays put. If it moved and grew with the copy, the two would
    /// get out of step, and the copy would blink and then jump to its full size.
    /// </summary>
    private void DrawCopy(Quad place)
    {
        System.Drawing.Rectangle all = System.Windows.Forms.SystemInformation.VirtualScreen;
        Quad inWindow = place.Offset(-all.Left, -all.Top);
        // The full-sized one is always there, underneath, because it takes a moment to appear.
        _copy!.Show(inWindow, _copy.SourceSize, layer: 0);
        if (_growth < 0.3)
            _smallCopy?.Show(inWindow, _card, layer: 1);
        else
            _smallCopy?.Hide();
        _canvas!.Commit();
        PlaceWindow(new Native.RECT { Left = all.Left, Top = all.Top, Right = all.Right, Bottom = all.Bottom });
    }

    private void PlaceWindow(Native.RECT place)
    {
        Native.GetWindowRect(_hwnd, out Native.RECT now);
        if (!now.Equals(place))
            Native.SetWindowPos(_hwnd, Native.HWND_TOPMOST, place.Left, place.Top, place.Width, place.Height, Native.SWP_NOACTIVATE);
    }
}
