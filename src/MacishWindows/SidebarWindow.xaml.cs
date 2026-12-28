using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Linq;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;

namespace MacishWindows;

/// <summary>
/// The strip on one side of the main monitor. By default it stays out while nothing
/// covers it, and otherwise hides until the mouse touches that edge of the screen.
/// </summary>
public partial class SidebarWindow : Window
{
    private const double StripWidth = 186;
    private const int LingerMilliseconds = 900;   // Time to get back after the mouse slips off.
    private const int PreviewMilliseconds = 2500; // Shows the result of a settings change.
    private const double CardHeight = 132; // One card with its padding, used to work out how many fit.

    private readonly AppSettings _settings;
    private readonly IconLayer _icons;
    private readonly WindowTracker _tracker = new();
    private readonly ObservableCollection<WindowItem> _items = new();
    private readonly DispatcherTimer _mouseTimer = new() { Interval = TimeSpan.FromMilliseconds(60) };
    private readonly DispatcherTimer _windowTimer = new() { Interval = TimeSpan.FromMilliseconds(300) };
    private readonly Stopwatch _slideClock = new();

    private IntPtr _hwnd;
    private Native.RECT _screen; // Whole main monitor.
    private Native.RECT _strip;  // Where the sidebar sits when fully out.
    private int _edgeWidth = 1;  // How close to the edge, in pixels, the mouse has to get.
    private long _stayOutUntil;  // Compared with Environment.TickCount64.
    private bool _covered, _fullscreen;
    private bool _sliding, _moving;
    private double _shown;       // 0 = hidden, 1 = fully out.
    private double _slideFrom, _slideTo;

    public SidebarWindow(AppSettings settings)
    {
        _settings = settings;
        InitializeComponent();
        DataContext = settings;
        Cards.ItemsSource = _items;
        _settings.PropertyChanged += (_, _) =>
        {
            _stayOutUntil = Environment.TickCount64 + PreviewMilliseconds;
            ApplyBackground();
            RefreshWindows();
        };
        _icons = new IconLayer(_items);
        ContentRendered += (_, _) =>
        {
            _icons.Owner = this; // Keeps the icons above the sidebar.
            _icons.Show();
            MoveStrip(); // WPF shows windows on startup, even if they should be hidden.
        };
    }

    private double CardScale => _settings.CardSize switch
    {
        CardSize.Small => 0.8,
        CardSize.Large => 1.25,
        _ => 1,
    };

    private double SlideMilliseconds => _settings.SlideSpeed switch
    {
        SlideSpeed.Off => 0,
        SlideSpeed.Fast => 110,
        SlideSpeed.Slow => 350,
        _ => 180,
    };

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        _hwnd = new WindowInteropHelper(this).Handle;

        // Clicking the sidebar must not take focus, and it shouldn't appear in Alt+Tab.
        long style = Native.GetWindowLongPtr(_hwnd, Native.GWL_EXSTYLE).ToInt64();
        style |= Native.WS_EX_TOOLWINDOW | Native.WS_EX_NOACTIVATE;
        Native.SetWindowLongPtr(_hwnd, Native.GWL_EXSTYLE, new IntPtr(style));

        // A see-through window. Live previews need a normal window, so AllowsTransparency isn't an option.
        HwndSource source = HwndSource.FromHwnd(_hwnd)!;
        source.CompositionTarget.BackgroundColor = Colors.Transparent;
        source.AddHook(KeepGlassActive);
        var margins = new Native.MARGINS { Left = -1, Right = -1, Top = -1, Bottom = -1 };
        Native.DwmExtendFrameIntoClientArea(_hwnd, ref margins);
        int dark = 1;
        Native.DwmSetWindowAttribute(_hwnd, Native.DWMWA_USE_IMMERSIVE_DARK_MODE, ref dark, sizeof(int));
        ApplyBackground();

        _windowTimer.Tick += (_, _) => RefreshWindows();
        _mouseTimer.Tick += (_, _) => UpdateVisibility();
        RefreshWindows();
        MoveStrip();
        _windowTimer.Start();
        _mouseTimer.Start();
    }

    private void ApplyBackground()
    {
        int backdrop = _settings.Background == SidebarBackground.Frosted ? Native.DWMSBT_TRANSIENTWINDOW : Native.DWMSBT_NONE;
        Native.DwmSetWindowAttribute(_hwnd, Native.DWMWA_SYSTEMBACKDROP_TYPE, ref backdrop, sizeof(int));
        // Has to follow every backdrop change, or the glass goes back to gray.
        Native.DefWindowProc(_hwnd, Native.WM_NCACTIVATE, IntPtr.Zero, new IntPtr(-1));
        Native.DefWindowProc(_hwnd, Native.WM_NCACTIVATE, new IntPtr(1), new IntPtr(-1));
    }

    /// <summary>Windows turns the glass flat gray on unfocused windows, so always report ours as active.</summary>
    private static IntPtr KeepGlassActive(IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (message != Native.WM_NCACTIVATE)
            return IntPtr.Zero;
        handled = true;
        return Native.DefWindowProc(hwnd, message, new IntPtr(1), new IntPtr(-1));
    }

    private void RefreshWindows()
    {
        UpdateScreen();
        _tracker.Refresh();
        _covered = _tracker.IsCovered(_strip);
        _fullscreen = IsForegroundFullscreen();
        SyncCards();
        LivePreview.RepositionAll();
    }

    private void UpdateScreen()
    {
        Native.MONITORINFO info = Native.GetMonitorInfo(Native.GetPrimaryMonitor());
        double scale = VisualTreeHelper.GetDpi(this).DpiScaleX;
        int width = (int)Math.Round(StripWidth * CardScale * scale);
        var strip = info.Work;
        if (_settings.Side == SidebarSide.Left)
            strip.Right = strip.Left + width;
        else
            strip.Left = strip.Right - width;
        _screen = info.Monitor;

        // The mouse doesn't stop at an edge shared with another monitor, so make that one easier to hit.
        var beyondEdge = new Native.POINT
        {
            X = _settings.Side == SidebarSide.Left ? _screen.Left - 1 : _screen.Right,
            Y = (_screen.Top + _screen.Bottom) / 2,
        };
        bool shared = Native.MonitorFromPoint(beyondEdge, Native.MONITOR_DEFAULTTONULL) != IntPtr.Zero;
        _edgeWidth = shared ? 8 : 2;

        if (strip.Equals(_strip))
            return;
        _strip = strip;
        Strip.Width = StripWidth;
        Strip.LayoutTransform = new ScaleTransform(CardScale, CardScale);
        MoveStrip();
    }

    /// <summary>True for games and full-screen video, where the sidebar should stay away.</summary>
    private bool IsForegroundFullscreen()
    {
        IntPtr foreground = Native.GetForegroundWindow();
        if (foreground == IntPtr.Zero || foreground == Native.GetShellWindow() || !_tracker.IsStage(foreground))
            return false;
        Native.RECT r = Native.GetVisibleBounds(foreground);
        return r.Left <= _screen.Left && r.Top <= _screen.Top && r.Right >= _screen.Right && r.Bottom >= _screen.Bottom;
    }

    private void SyncCards()
    {
        double scale = VisualTreeHelper.GetDpi(this).DpiScaleY;
        int fits = Math.Max(1, (int)(_strip.Height / scale / (CardHeight * CardScale)));
        List<IntPtr> wanted = _tracker.Waiting.Take(fits).ToList();

        for (int i = _items.Count - 1; i >= 0; i--)
        {
            if (!wanted.Contains(_items[i].Handle))
                _items.RemoveAt(i);
        }

        for (int i = 0; i < wanted.Count; i++)
        {
            string title = Native.GetTitle(wanted[i]);
            int current = IndexOfCard(wanted[i]);
            if (current < 0)
                _items.Insert(i, new WindowItem(wanted[i], title));
            else if (current != i)
                _items.Move(current, i);
            _items[i].Title = title;
        }

        int hidden = _tracker.Waiting.Count - wanted.Count;
        MoreText.Text = hidden > 0 ? $"+{hidden} more" : "";
    }

    private int IndexOfCard(IntPtr hwnd)
    {
        for (int i = 0; i < _items.Count; i++)
        {
            if (_items[i].Handle == hwnd)
                return i;
        }
        return -1;
    }

    private void UpdateVisibility()
    {
        Native.GetCursorPos(out Native.POINT mouse);
        bool inRows = mouse.Y >= _strip.Top && mouse.Y < _strip.Bottom;
        bool atEdge = inRows && (_settings.Side == SidebarSide.Left
            ? mouse.X >= _strip.Left && mouse.X < _strip.Left + _edgeWidth
            : mouse.X < _strip.Right && mouse.X >= _strip.Right - _edgeWidth);
        bool overStrip = inRows && mouse.X >= _strip.Left && mouse.X < _strip.Right;
        bool isOut = _slideTo > 0;

        long now = Environment.TickCount64;
        if (atEdge || (isOut && overStrip))
            _stayOutUntil = Math.Max(_stayOutUntil, now + LingerMilliseconds);

        bool show = _settings.SidebarEnabled && _items.Count > 0 && !_fullscreen
            && (_settings.AlwaysVisible || !_covered || now < _stayOutUntil);
        if (show != isOut)
            SlideTo(show ? 1 : 0);
    }

    private void SlideTo(double target)
    {
        _slideFrom = _shown;
        _slideTo = target;
        _slideClock.Restart();
        if (_sliding)
            return;
        _sliding = true;
        CompositionTarget.Rendering += OnSlideFrame;
    }

    private void OnSlideFrame(object? sender, EventArgs e)
    {
        if (_moving)
            return; // Moving a window can trigger the next frame early. Skip it, or the older one would finish last.
        double progress = SlideMilliseconds == 0 ? 1 : Math.Min(_slideClock.Elapsed.TotalMilliseconds / SlideMilliseconds, 1);
        double eased = 1 - Math.Pow(1 - progress, 3);
        _shown = _slideFrom + (_slideTo - _slideFrom) * eased;
        MoveStrip();
        if (progress < 1)
            return;
        _sliding = false;
        CompositionTarget.Rendering -= OnSlideFrame;
    }

    private void MoveStrip()
    {
        if (_hwnd == IntPtr.Zero)
            return;
        _moving = true;
        int visible = (int)Math.Round(_strip.Width * _shown);
        int x = _strip.Left, width = _strip.Width;
        if (_settings.Side == SidebarSide.Left)
        {
            x = _strip.Left - (_strip.Width - visible);
        }
        else
        {
            // Grow from the edge instead of moving, which would slide it across a monitor on the right.
            x = _strip.Right - visible;
            width = Math.Max(visible, 1);
        }
        uint visibility = visible > 0 ? Native.SWP_SHOWWINDOW : Native.SWP_HIDEWINDOW;
        Native.SetWindowPos(_hwnd, Native.HWND_TOPMOST, x, _strip.Top, width, _strip.Height, Native.SWP_NOACTIVATE | visibility);
        int offset = _settings.Side == SidebarSide.Left ? visible - _strip.Width : _strip.Width - visible;
        _icons.Place(_strip, offset, visible > 0);
        _moving = false;
    }

    private void OnCardHover(object sender, System.Windows.Input.MouseEventArgs e)
    {
        var card = (FrameworkElement)sender;
        if (card.DataContext is WindowItem item)
            item.IsHovered = card.IsMouseOver;
    }

    private void OnCardClick(object sender, RoutedEventArgs e)
    {
        if (((FrameworkElement)sender).DataContext is WindowItem item)
            WindowTracker.BringForward(item.Handle);
    }
}
