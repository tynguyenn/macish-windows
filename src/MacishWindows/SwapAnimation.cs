using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;

namespace MacishWindows;

/// <summary>
/// Flies live copies of windows between the sidebar and their places on screen. The real windows
/// switch at the same time, but stay invisible until the copies arrive.
/// </summary>
internal sealed class SwapAnimation : Window
{
    private const int RestoreMilliseconds = 280;  // How long Windows' own animation takes, which stays hidden.
    private const int MinimizeMilliseconds = 450; // The same for minimizing, with room for slow apps.
    private const int LongestMilliseconds = 1200; // Stop waiting for an app that doesn't open.
    private const int CoverMilliseconds = 100;    // The copies stay on top while the real windows redraw.

    private sealed class Flight
    {
        public required IntPtr Window { get; init; }
        public required bool IsOpening { get; init; }
        public required Native.RECT From { get; init; }
        public Native.RECT To;
        public IntPtr Thumbnail;
        public WindowVeil? Veil;
    }

    private readonly Native.RECT _screen;
    private readonly IntPtr _sidebar;
    private readonly double _milliseconds;
    private readonly Action _swap;
    private readonly Func<IntPtr, Native.RECT> _findCard;
    private readonly Action _landed;
    private readonly List<Flight> _flights = new();
    private readonly Stopwatch _clock = new();
    private IntPtr _hwnd;
    private bool _placed, _finished;

    /// <param name="sidebar">The copies fly behind this window.</param>
    /// <param name="opening">Windows to open and where their previews are, back to front.</param>
    /// <param name="closing">Windows to put away, back to front.</param>
    /// <param name="swap">Opens and puts away the real windows.</param>
    /// <param name="findCard">Where a window's preview is, once it has been put away.</param>
    /// <param name="landed">Called when the copies have arrived.</param>
    public SwapAnimation(Native.RECT screen, IntPtr sidebar, double milliseconds,
        IEnumerable<(IntPtr Window, Native.RECT Card)> opening, IEnumerable<IntPtr> closing,
        Action swap, Func<IntPtr, Native.RECT> findCard, Action landed)
    {
        _screen = screen;
        _sidebar = sidebar;
        _milliseconds = milliseconds;
        _swap = swap;
        _findCard = findCard;
        _landed = landed;
        foreach (IntPtr window in closing)
        {
            Native.RECT now = Native.GetVisibleBounds(window);
            _flights.Add(new Flight { Window = window, IsOpening = false, From = now, To = now });
        }
        foreach ((IntPtr window, Native.RECT card) in opening)
            _flights.Add(new Flight { Window = window, IsOpening = true, From = card, To = card });

        Title = "macish-windows swap";
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        Background = Brushes.Transparent;
        ShowInTaskbar = false;
        ShowActivated = false;
        Topmost = true;
        Left = Top = -10000; // Out of sight until the first frame.
        Width = Height = 100;
    }

    /// <summary>Skips to the end, such as when another card is clicked. Every window is visible again after this.</summary>
    public void FinishNow()
    {
        if (!_clock.IsRunning)
            StartSwap();
        if (!_finished)
            Finish();
        ShowClosedWindows();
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

        // Later ones are drawn on top, so the windows being opened end up in front.
        foreach (Flight flight in _flights)
        {
            if (Native.DwmRegisterThumbnail(_hwnd, flight.Window, out flight.Thumbnail) != 0)
                flight.Thumbnail = IntPtr.Zero;
        }
        CompositionTarget.Rendering += OnFrame;
    }

    protected override void OnClosed(EventArgs e)
    {
        base.OnClosed(e);
        CompositionTarget.Rendering -= OnFrame;
        foreach (Flight flight in _flights.Where(flight => flight.Thumbnail != IntPtr.Zero))
            Native.DwmUnregisterThumbnail(flight.Thumbnail);
    }

    private void OnFrame(object? sender, EventArgs e)
    {
        if (_finished)
            return;
        if (!_placed)
        {
            // Start with every copy exactly over the original, and switch one frame later.
            _placed = true;
            Draw(0);
            Native.SetWindowPos(_hwnd, _sidebar, _screen.Left, _screen.Top, _screen.Width, _screen.Height, Native.SWP_NOACTIVATE);
            return;
        }
        if (!_clock.IsRunning)
            StartSwap();

        double elapsed = _clock.Elapsed.TotalMilliseconds;
        double progress = Math.Min(elapsed / _milliseconds, 1);
        foreach (Flight flight in _flights)
            flight.To = flight.IsOpening ? GetOpenBounds(flight) : _findCard(flight.Window);
        Draw(1 - Math.Pow(1 - progress, 3));

        bool opened = _flights.All(flight => !flight.IsOpening || !Native.IsIconic(flight.Window));
        if (elapsed >= Math.Max(_milliseconds, RestoreMilliseconds) && (opened || elapsed > LongestMilliseconds))
            Finish();
    }

    private void StartSwap()
    {
        _clock.Start();
        foreach (Flight flight in _flights)
            flight.Veil = WindowVeil.TryCreate(flight.Window);
        _swap();
    }

    private async void Finish()
    {
        _finished = true;
        CompositionTarget.Rendering -= OnFrame;
        foreach (Flight flight in _flights.Where(flight => flight.IsOpening))
            flight.Veil?.Dispose();
        _landed();
        await Task.Delay(CoverMilliseconds);
        Close();

        // Showing these any sooner would reveal them while they're still minimizing.
        await Task.Delay(Math.Max(0, MinimizeMilliseconds - (int)_clock.ElapsedMilliseconds));
        ShowClosedWindows();
    }

    /// <summary>Makes windows that were put away visible again. They're minimized, so nothing appears.</summary>
    private void ShowClosedWindows()
    {
        foreach (Flight flight in _flights)
            flight.Veil?.Dispose();
    }

    /// <summary>Where the window is, or where it will be if it's still opening.</summary>
    private static Native.RECT GetOpenBounds(Flight flight)
    {
        if (!Native.IsIconic(flight.Window))
            return Native.GetVisibleBounds(flight.Window);
        Native.RECT bounds = Native.GetPlacement(flight.Window).NormalPosition;
        Native.MONITORINFO info = Native.GetMonitorInfo(Native.MonitorFromRect(ref bounds, Native.MONITOR_DEFAULTTONEAREST));
        if (Native.GetRestoreCommand(flight.Window) == Native.SW_RESTORE)
            return info.Work; // It opens maximized.

        // Leave out the invisible border that most windows have on the left, right and bottom.
        int border = 0;
        if (Native.DwmQueryThumbnailSourceSize(flight.Thumbnail, out Native.SIZE size) == 0)
            border = Math.Clamp((bounds.Width - size.Width) / 2, 0, 20);
        int dx = info.Work.Left - info.Monitor.Left, dy = info.Work.Top - info.Monitor.Top;
        return new Native.RECT
        {
            Left = bounds.Left + dx + border,
            Top = bounds.Top + dy,
            Right = bounds.Right + dx - border,
            Bottom = bounds.Bottom + dy - border,
        };
    }

    private void Draw(double progress)
    {
        int Between(int from, int to, int origin) => (int)Math.Round(from + (to - from) * progress) - origin;
        foreach (Flight flight in _flights.Where(flight => flight.Thumbnail != IntPtr.Zero))
        {
            var properties = new Native.THUMBNAIL_PROPERTIES
            {
                Flags = Native.DWM_TNP_RECTDESTINATION | Native.DWM_TNP_VISIBLE,
                Destination = new Native.RECT
                {
                    Left = Between(flight.From.Left, flight.To.Left, _screen.Left),
                    Top = Between(flight.From.Top, flight.To.Top, _screen.Top),
                    Right = Between(flight.From.Right, flight.To.Right, _screen.Left),
                    Bottom = Between(flight.From.Bottom, flight.To.Bottom, _screen.Top),
                },
                Visible = true,
            };
            Native.DwmUpdateThumbnailProperties(flight.Thumbnail, ref properties);
        }
    }
}
