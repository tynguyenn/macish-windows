using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Linq;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;

namespace MacishWindows;

/// <summary>
/// The strip along one edge of a monitor. By default it stays out while nothing
/// covers it, and otherwise hides until the mouse touches that edge of the screen.
/// </summary>
public partial class SidebarWindow : Window
{
    private const double SideDepth = 186, BottomDepth = 122; // How far it reaches into the screen, without the padding at the edge.
    private const double NameHeight = 18;
    private const int LingerMilliseconds = 900;   // Time to get back after the mouse slips off.
    private const int PreviewMilliseconds = 2500; // Shows the result of a settings change.
    private const int StepAsideMilliseconds = 3000; // Time for a game to take over the screen.
    private const double PreviewWidth = 168, PreviewHeight = 104;
    private const double Leaning = 0.16;          // How far previews normally shrink toward the middle of the screen, from 0 to 1.
    private static readonly TimeSpan MouseInterval = TimeSpan.FromMilliseconds(60), DragInterval = TimeSpan.FromMilliseconds(15);
    private const int DragThreshold = 8;          // Pixels to move before a click becomes a drag.
    private const double CardHeight = 132, CardWidth = 196; // One card with its padding, in a column and in a row.

    private readonly AppSettings _settings;
    private readonly MonitorSettings _mine; // For this sidebar's monitor.
    private readonly IconLayer _icons;
    private readonly IntPtr _monitor;
    private readonly WindowDragWatcher _drags;
    private readonly DropAim _aim = new(); // For windows dragged toward this sidebar.
    private readonly WindowTracker _tracker;
    private readonly ObservableCollection<Card> _cards = new();
    private readonly ObservableCollection<WindowItem> _items = new(); // Every window on every card, for the icon layer.
    // Ahead of drawing, or it would hardly get a turn while a copy is moving.
    private readonly DispatcherTimer _mouseTimer = new(DispatcherPriority.Normal) { Interval = MouseInterval };
    private readonly DispatcherTimer _windowTimer = new() { Interval = TimeSpan.FromMilliseconds(200) };
    private readonly Stopwatch _slideClock = new();

    private IntPtr _hwnd;
    private Native.RECT _strip;  // The area along the whole edge where windows can be dropped.
    private Native.RECT _box;    // The part with cards. Only this blocks clicks to what's underneath.
    private bool _edgeShared;    // Whether a taskbar or another monitor is past that edge.
    private int _edgeWidth = 1;  // How close to the edge, in pixels, the mouse has to get.
    private long _stayOutUntil;  // Compared with Environment.TickCount64.
    private long _awayUntil;     // The same. Until then, it stays hidden.
    private bool _covered, _fullscreen;
    private Card? _dragged;
    private Native.POINT _dragStart;
    private DragGhost? _ghost;   // Only exists while a card is dragged.
    private DragGhost? _landing; // A dropped one, until its window opens.
    private DragGhost? _incoming; // Stands in for a window dragged over the sidebar.
    private WindowVeil? _veil;    // Hides that window meanwhile.
    private SwapAnimation? _swap; // The latest one, which may be over.
    private bool _sliding, _moving;
    private double _shown;       // 0 = hidden, 1 = fully out.
    private double _slideFrom, _slideTo;

    internal SidebarWindow(AppSettings settings, MonitorSettings mine, WindowDragWatcher drags, IntPtr monitor)
    {
        _settings = settings;
        _mine = mine;
        _monitor = monitor;
        _drags = drags;
        _drags.Dropped += OnWindowDropped;
        _tracker = new WindowTracker(monitor);
        InitializeComponent();
        DataContext = mine;
        Cards.ItemsSource = _cards;
        _settings.PropertyChanged += OnSettingsChanged;
        _mine.PropertyChanged += OnSettingsChanged;
        _icons = new IconLayer(_items) { DataContext = settings };
        ContentRendered += (_, _) =>
        {
            _icons.Owner = this; // Keeps the icons above the sidebar.
            _icons.Show();
            MoveStrip(); // WPF shows windows on startup, even if they should be hidden.
        };
    }

    /// <summary>With no sidebar to bring them back from, windows shouldn't be put away.</summary>
    private bool OneGroupAtATime => _settings.OneGroupAtATime && _settings.SidebarEnabled;

    private double CardScale => _mine.CardScale;

    /// <summary>Whether the cards are in a row along the bottom, rather than a column at the side.</summary>
    private bool AlongBottom => _mine.Side == SidebarSide.Bottom;

    private double Depth => (AlongBottom ? BottomDepth + NameSpace : SideDepth) + _settings.EdgePadding;

    /// <summary>Room for names under a row of cards. In a column, they fit between the cards.</summary>
    private double NameSpace => AlongBottom && _settings.ShowNames ? NameHeight / CardScale : 0;

    public static readonly DependencyProperty CardPaddingProperty = DependencyProperty.Register(
        nameof(CardPadding), typeof(Thickness), typeof(SidebarWindow));

    /// <summary>The space around the previews on each card.</summary>
    public Thickness CardPadding
    {
        get => (Thickness)GetValue(CardPaddingProperty);
        set => SetValue(CardPaddingProperty, value);
    }

    internal AppSettings Settings => _settings;

    private double CardLength => AlongBottom ? CardWidth : CardHeight;

    private double SwapMilliseconds => _settings.SwapSpeed switch
    {
        SlideSpeed.Off => 0,
        SlideSpeed.Fast => 180,
        SlideSpeed.Slow => 480,
        _ => 280,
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
        Native.MakeClear(source);
        Canvas = new LiveCanvas(_hwnd);
        source.AddHook(KeepGlassActive);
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

    protected override void OnClosed(EventArgs e)
    {
        base.OnClosed(e);
        _windowTimer.Stop();
        _mouseTimer.Stop();
        _settings.PropertyChanged -= OnSettingsChanged;
        _mine.PropertyChanged -= OnSettingsChanged;
        _drags.Dropped -= OnWindowDropped;
        EndIncoming();
        _landing?.LandNow();
        _swap?.FinishNow(); // Or it could leave windows invisible.
        _tracker.RestoreAll();
        Canvas.Dispose();
    }

    private void OnSettingsChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        _stayOutUntil = Environment.TickCount64 + PreviewMilliseconds;
        ApplyBackground();
        if (!OneGroupAtATime)
            _tracker.RestoreAll();
        RefreshWindows();
    }

    /// <summary>Opens a window at a place on some monitor, even if it's waiting in this sidebar.</summary>
    internal void TakeOut(IntPtr hwnd, IntPtr monitor)
    {
        _swap?.FinishNow();
        _landing?.LandNow();
        _tracker.TakeOut(hwnd, join: monitor == _monitor);
    }

    /// <summary>Puts a window in this sidebar, to come back at the given place.</summary>
    internal void PutAway(IntPtr hwnd, Native.RECT bounds, bool maximized)
    {
        _tracker.SendToSidebar(hwnd, bounds, maximized);
        RefreshWindows();
    }

    internal bool IsDesktopShown => _tracker.IsDesktopShown;

    /// <summary>Clears this monitor, sidebar included, or puts everything back.</summary>
    internal void SetDesktopShown(bool shown)
    {
        if (shown == IsDesktopShown)
            return;
        _tracker.SetDesktopShown(shown);
        _stayOutUntil = 0; // Go away at once.
        RefreshWindows();
        UpdateVisibility();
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
        if (_ghost is not null || _landing is not null)
            return; // Keep the cards still during a drag.
        UpdateScreen();
        _tracker.Refresh(OneGroupAtATime && _drags.Window == IntPtr.Zero); // Never put a window away mid-drag.
        _fullscreen = IsForegroundFullscreen();
        SyncCards();
        FitToCards();
        _covered = _tracker.IsCovered(_box);
        LivePreview.RepositionAll();
    }

    private void UpdateScreen()
    {
        Native.MONITORINFO info = Native.GetMonitorInfo(_monitor);
        double scale = VisualTreeHelper.GetDpi(this).DpiScaleX;
        double edge = _settings.EdgePadding;
        CardPadding = _mine.Side switch
        {
            SidebarSide.Left => new Thickness(edge, 14, 18, 14),
            SidebarSide.Right => new Thickness(18, 14, edge, 14),
            _ => new Thickness(14, 18, 14, edge + NameSpace),
        };
        int depth = (int)Math.Round(Depth * CardScale * scale);
        Native.RECT strip = info.Work;
        Native.RECT screen = info.Monitor;

        // Where the mouse would be if it went past the sidebar's edge.
        var beyondEdge = new Native.POINT { X = (screen.Left + screen.Right) / 2, Y = (screen.Top + screen.Bottom) / 2 };
        bool atScreenEdge;
        switch (_mine.Side)
        {
            case SidebarSide.Left:
                strip.Right = strip.Left + depth;
                beyondEdge.X = screen.Left - 1;
                atScreenEdge = strip.Left == screen.Left;
                break;
            case SidebarSide.Right:
                strip.Left = strip.Right - depth;
                beyondEdge.X = screen.Right;
                atScreenEdge = strip.Right == screen.Right;
                break;
            default:
                strip.Top = strip.Bottom - depth;
                beyondEdge.Y = screen.Bottom;
                atScreenEdge = strip.Bottom == screen.Bottom;
                break;
        }

        // The mouse doesn't stop at an edge shared with a taskbar or another monitor, so make that one easier to hit.
        _edgeShared = !atScreenEdge || Native.MonitorFromPoint(beyondEdge, Native.MONITOR_DEFAULTTONULL) != IntPtr.Zero;
        _edgeWidth = _edgeShared ? 8 : 2;
        // While growing, show the part of the cards nearest the middle of the screen first.
        Strip.HorizontalAlignment = AlongBottom ? HorizontalAlignment.Center
            : _edgeShared && _mine.Side == SidebarSide.Left ? HorizontalAlignment.Right : HorizontalAlignment.Left;
        Strip.VerticalAlignment = AlongBottom ? VerticalAlignment.Top : VerticalAlignment.Stretch;

        if (strip.Equals(_strip))
            return;
        _strip = strip;
        Strip.Width = AlongBottom ? double.NaN : Depth;
        Strip.Height = AlongBottom ? Depth : double.NaN;
        DropHint.MinWidth = AlongBottom ? CardWidth : 0;
        DropHint.MinHeight = AlongBottom ? 0 : CardHeight;
        DropHint.Margin = AlongBottom ? new Thickness(0, 4, 0, 4) : new Thickness(4, 0, 4, 0);
        Strip.LayoutTransform = new ScaleTransform(CardScale, CardScale);
    }

    /// <summary>Makes the window only as long as its cards, so everything on either side stays clickable.</summary>
    private void FitToCards()
    {
        double length = Math.Max(_cards.Count, 1) * CardLength; // Room for one, in case a window is dropped here.
        if (MoreText.Visibility == Visibility.Visible)
        {
            MoreText.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            length += AlongBottom ? MoreText.DesiredSize.Width : MoreText.DesiredSize.Height;
        }
        int available = AlongBottom ? _strip.Width : _strip.Height;
        int pixels = (int)Math.Ceiling(length * CardScale * VisualTreeHelper.GetDpi(this).DpiScaleX);
        pixels = Math.Min(pixels, available);

        Native.RECT box = _strip;
        int before = (available - pixels) / 2;
        if (AlongBottom)
        {
            box.Left += before;
            box.Right = box.Left + pixels;
        }
        else
        {
            box.Top += before;
            box.Bottom = box.Top + pixels;
        }
        if (box.Equals(_box))
            return;
        _box = box;
        MoveStrip();
        UpdateLayout(); // Right away, or the cards would be out of place for a frame.
    }

    /// <summary>True for games and full-screen video, where the sidebar should stay away.</summary>
    private bool IsForegroundFullscreen()
    {
        IntPtr foreground = Native.GetForegroundWindow();
        return (_tracker.IsStage(foreground) || GameWatcher.IsGame(foreground)) && Native.IsFullscreen(foreground, _monitor);
    }

    private void SyncCards()
    {
        double scale = VisualTreeHelper.GetDpi(this).DpiScaleY;
        int fits = Math.Max(1, (int)((AlongBottom ? _strip.Width : _strip.Height) / scale / (CardLength * CardScale)));
        List<WindowGroup> waiting = _tracker.Waiting.Where(group => group.Open.Count > 0).ToList();
        List<WindowGroup> wanted = waiting.Take(fits).ToList();

        for (int i = _cards.Count - 1; i >= 0; i--)
        {
            if (!wanted.Contains(_cards[i].Group))
                _cards.RemoveAt(i);
        }

        for (int i = 0; i < wanted.Count; i++)
        {
            Card? card = _cards.FirstOrDefault(card => card.Group == wanted[i]);
            if (card is null)
                _cards.Insert(i, card = new Card(wanted[i]));
            else if (_cards.IndexOf(card) != i)
                _cards.Move(_cards.IndexOf(card), i);
            card.Update();
        }

        List<WindowItem> items = _cards.SelectMany(card => card.Windows).ToList();
        // Change only what's different. Rebuilding the whole list could make every icon blink.
        for (int i = _items.Count - 1; i >= 0; i--)
        {
            if (!items.Contains(_items[i]))
                _items.RemoveAt(i);
        }
        for (int i = 0; i < items.Count; i++)
        {
            int current = _items.IndexOf(items[i]);
            if (current < 0)
                _items.Insert(i, items[i]);
            else if (current != i)
                _items.Move(current, i);
        }

        int hidden = waiting.Count - wanted.Count;
        MoreText.Text = $"+{hidden} more";
        MoreText.Visibility = hidden > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void UpdateVisibility()
    {
        Native.GetCursorPos(out Native.POINT mouse);
        bool overStrip = _strip.Contains(mouse);
        bool overCards = _box.Contains(mouse);
        bool atEdge = overStrip && _mine.Side switch
        {
            SidebarSide.Left => mouse.X < _strip.Left + _edgeWidth,
            SidebarSide.Right => mouse.X >= _strip.Right - _edgeWidth,
            _ => mouse.Y >= _strip.Bottom - _edgeWidth,
        };
        if (!_fullscreen && IsForegroundFullscreen())
            _fullscreen = true; // Don't wait for the next refresh.
        if (_fullscreen && _shown > 0)
            HideNow();
        bool isOut = _slideTo > 0;

        // Look more often during a drag, to notice where it's heading.
        TimeSpan interval = _drags.Window == IntPtr.Zero ? MouseInterval : DragInterval;
        if (_mouseTimer.Interval != interval)
            _mouseTimer.Interval = interval;
        bool windowDrag = _drags.IsMoving;
        bool canDrop = UpdateAim(mouse, windowDrag);
        long now = Environment.TickCount64;
        if (atEdge || (isOut && overCards) || canDrop || _ghost is not null)
            _stayOutUntil = Math.Max(_stayOutUntil, now + LingerMilliseconds);

        // An empty sidebar still has to come out when a window is dragged to it.
        bool hasUse = _cards.Count > 0 || canDrop;
        DropHint.Visibility = canDrop ? Visibility.Visible : Visibility.Collapsed;
        if (canDrop && _incoming is null && !_drags.IsShrunk)
            ShrinkIncoming(mouse);
        else if (!windowDrag)
            EndIncoming();

        bool show = _settings.SidebarEnabled && hasUse && !_fullscreen && now >= _awayUntil
            && (now < _stayOutUntil || (!_tracker.IsDesktopShown && (_settings.AlwaysVisible || !_covered)));
        if (show != isOut)
            SlideTo(show ? 1 : 0);
    }

    /// <summary>Returns whether the window being dragged would go into this sidebar if it were let go now.</summary>
    private bool UpdateAim(Native.POINT mouse, bool windowDrag)
    {
        if (!windowDrag || !_settings.SidebarEnabled || _fullscreen || !WindowTracker.IsAppWindow(_drags.Window)
            || Native.MonitorFromPoint(mouse, Native.MONITOR_DEFAULTTONEAREST) != _monitor)
        {
            _aim.Reset();
            return false;
        }
        (int distance, int along) = _mine.Side switch
        {
            SidebarSide.Left => (mouse.X - _strip.Right, mouse.Y),
            SidebarSide.Right => (_strip.Left - mouse.X, mouse.Y),
            _ => (_strip.Top - mouse.Y, mouse.X),
        };
        double dpi = VisualTreeHelper.GetDpi(this).DpiScaleX;
        _aim.Near = _settings.DropDistance;
        _aim.Update(distance / dpi, along / dpi);
        return _aim.IsCaught;
    }

    /// <summary>Makes room for a game that's about to open. It would close again if the sidebar were still in front of it.</summary>
    private void StepAside()
    {
        _awayUntil = Environment.TickCount64 + StepAsideMilliseconds;
        HideNow();
    }

    /// <summary>Hides without sliding, because a game leaves full screen when something moves in front of it.</summary>
    private void HideNow()
    {
        if (_sliding)
            CompositionTarget.Rendering -= OnSlideFrame;
        _sliding = false;
        _shown = _slideFrom = _slideTo = 0;
        _stayOutUntil = 0;
        MoveStrip();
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
        int depth = AlongBottom ? _strip.Height : _strip.Width;
        int visible = (int)Math.Round(depth * _shown), hidden = depth - visible;
        // At a shared edge, grow from it. Sliding would cross the taskbar or the next monitor.
        int size = _edgeShared ? Math.Max(visible, 1) : depth;
        Native.RECT place = _box;
        int iconsX = 0, iconsY = 0;
        switch (_mine.Side)
        {
            case SidebarSide.Left:
                place.Left = _edgeShared ? _strip.Left : _strip.Left - hidden;
                place.Right = place.Left + size;
                iconsX = -hidden;
                break;
            case SidebarSide.Right:
                place.Left = _strip.Right - visible;
                place.Right = place.Left + size;
                iconsX = hidden;
                break;
            default:
                place.Top = _strip.Bottom - visible;
                place.Bottom = place.Top + size;
                iconsY = hidden;
                break;
        }
        uint visibility = visible > 0 ? Native.SWP_SHOWWINDOW : Native.SWP_HIDEWINDOW | Native.SWP_NOZORDER;
        Native.SetWindowPos(_hwnd, Native.HWND_TOPMOST, place.Left, place.Top, place.Width, place.Height, Native.SWP_NOACTIVATE | visibility);
        _icons.Place(_box, iconsX, iconsY, AlongBottom, visible > 0);
        _moving = false;
    }
    private void OnCardHover(object sender, MouseEventArgs e)
    {
        var element = (FrameworkElement)sender;
        if (_ghost is null && element.DataContext is Card card)
            card.SetHovered(element.IsMouseOver);
    }

    private void OnCardClick(object sender, RoutedEventArgs e)
    {
        if (((FrameworkElement)sender).DataContext is not Card card || StartSwap(card))
            return;
        _tracker.Activate(card.Group);
        RefreshWindows();
    }

    /// <summary>Opens a card with an animation. Returns false if there's nothing to animate.</summary>
    /// <param name="join">Whether it's added to the windows in use, instead of taking their place.</param>
    private bool StartSwap(Card card, bool join = false)
    {
        _swap?.FinishNow();
        if (HasGame(card))
        {
            StepAside();
            return false;
        }
        List<(IntPtr, Native.RECT)> opening = card.Windows.Where(item => Native.IsIconic(item.Handle))
            .Select(item => (item.Handle, FindCard(item.Handle))).ToList(); // Back to front.
        List<IntPtr> closing = join ? [] : _tracker.StageWindows.Reverse().ToList();
        // Hiding a frozen app's window would freeze us too.
        bool frozen = opening.Select(window => window.Item1).Concat(closing).Any(Native.IsHungAppWindow);
        if (SwapMilliseconds == 0 || !OneGroupAtATime || opening.Count == 0 || frozen)
            return false;

        Card? closed = null;
        _swap = new SwapAnimation(Native.GetMonitorInfo(_monitor).Monitor, _hwnd, SwapMilliseconds, opening, closing,
            swap: () =>
            {
                if (join)
                    _tracker.AddToStage(card.Group);
                else
                    _tracker.Activate(card.Group);
                RefreshWindows();
                // Leave the new card empty until its window gets there.
                closed = _cards.FirstOrDefault(other => other.Windows.Any(item => closing.Contains(item.Handle)));
                closed?.SetDragged(true);
                UpdateLayout();
                LivePreview.RepositionAll();
            },
            FindCard,
            Lean,
            landed: () =>
            {
                closed?.SetDragged(false);
                LivePreview.RepositionAll();
            });
        _swap.Show();
        return true;
    }

    /// <summary>Whether a card has a game on it. Those open by themselves, with nothing drawn over them.</summary>
    private static bool HasGame(Card card) => card.Group.Open.Any(GameWatcher.IsGame);

    /// <summary>Where a window's preview is on screen. Ones without their own come from the card's front window.</summary>
    private Native.RECT FindCard(IntPtr hwnd)
    {
        Card? card = _cards.FirstOrDefault(card => card.Windows.Any(item => item.Handle == hwnd));
        WindowItem? item = card?.Windows.FirstOrDefault(item => item.Handle == hwnd && item.PreviewBounds.Width > 0) ?? card?.Windows.LastOrDefault();
        if (item is null || item.PreviewBounds.Width <= 0)
        {
            // There was no room for its card, so go to the middle of the sidebar.
            int x = (_box.Left + _box.Right) / 2, y = (_box.Top + _box.Bottom) / 2;
            return new Native.RECT { Left = x - 20, Top = y - 15, Right = x + 20, Bottom = y + 15 };
        }
        return ToScreen(item.PreviewBounds);
    }

    /// <summary>What the previews are drawn on.</summary>
    internal LiveCanvas Canvas { get; private set; } = null!;

    /// <summary>How a card looks at some place on screen: tilted toward the middle, if that's turned on.</summary>
    private Quad Lean(Native.RECT rect)
    {
        var middle = new Point((_box.Left + _box.Right) / 2.0, (_box.Top + _box.Bottom) / 2.0);
        return Quad.Lean(rect, _mine.Side, middle, LiveCanvas.CanTilt ? Leaning * _settings.Tilt : 0);
    }

    /// <summary>The same, for a place in this window.</summary>
    internal Quad LeanInWindow(Native.RECT rect)
    {
        Native.GetWindowRect(_hwnd, out Native.RECT origin);
        return Lean(ToScreen(rect)).Offset(-origin.Left, -origin.Top);
    }

    private Native.RECT ToScreen(Native.RECT rect)
    {
        Native.GetWindowRect(_hwnd, out Native.RECT origin);
        rect.Left += origin.Left;
        rect.Right += origin.Left;
        rect.Top += origin.Top;
        rect.Bottom += origin.Top;
        return rect;
    }

    private void OnCardRightClick(object sender, MouseButtonEventArgs e)
    {
        if (((FrameworkElement)sender).DataContext is Card card && _ghost is null)
            SplitOrJoin(card);
    }

    /// <summary>Splits a group into a card for each window. A window on its own joins the ones in use.</summary>
    private void SplitOrJoin(Card card)
    {
        _landing?.LandNow();
        if (card.Group.Windows.Count > 1)
            _tracker.Separate(card.Group);
        else if (StartSwap(card, join: true))
            return;
        else
            _tracker.AddToStage(card.Group);
        RefreshWindows();
    }

    // Dragging a card: onto another card groups them, and into the screen adds it to the windows in use.

    protected override void OnPreviewMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnPreviewMouseLeftButtonDown(e);
        _swap?.FinishNow();
        _landing?.LandNow();
        Native.GetCursorPos(out _dragStart);
        _dragged = CardAt(_dragStart);
    }

    protected override void OnPreviewMouseMove(MouseEventArgs e)
    {
        base.OnPreviewMouseMove(e);
        if (_dragged is null || e.LeftButton != MouseButtonState.Pressed)
            return;
        Native.GetCursorPos(out Native.POINT mouse);
        if (_ghost is null && Math.Abs(mouse.X - _dragStart.X) < DragThreshold && Math.Abs(mouse.Y - _dragStart.Y) < DragThreshold)
            return;
        ContinueDrag(mouse);
    }

    protected override void OnPreviewMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        base.OnPreviewMouseLeftButtonUp(e);
        if (_ghost is null)
        {
            _dragged = null; // A plain click.
            return;
        }
        e.Handled = true;
        Native.GetCursorPos(out Native.POINT mouse);
        FinishDrag(mouse);
        Mouse.Capture(null);
    }

    private void ContinueDrag(Native.POINT mouse)
    {
        if (_dragged?.Windows.LastOrDefault() is not WindowItem front)
            return;
        if (_ghost is null)
        {
            Native.RECT card = ToScreen(front.PreviewBounds);
            var size = new Native.SIZE { Width = card.Width, Height = card.Height };
            _ghost = new DragGhost(front.Handle, front.Icon, size, card, _dragStart, FindCorner, IsOverStrip, Lean,
                cornerPadding: _settings.HoldDistance * 96);
            Card lifted = _dragged;
            DragGhost ghost = _ghost;
            ghost.Shown += () =>
            {
                if (_ghost != ghost)
                    return; // Already dropped.
                lifted.SetDragged(true);
                LivePreview.RepositionAll();
            };
            ghost.Show();
            _dragged.SetHovered(false);
        }

        Card? target = CardAt(mouse);
        foreach (Card card in _cards)
            card.SetHovered(card == target && card != _dragged);
    }

    /// <summary>
    /// Holds a window by the corner nearest the sidebar it came from, so that it opens toward the
    /// middle of the screen. On another monitor, that's the corner nearest this one.
    /// </summary>
    private Point FindCorner(Native.POINT mouse, double grabX)
    {
        IntPtr monitor = Native.MonitorFromPoint(mouse, Native.MONITOR_DEFAULTTONEAREST);
        if (monitor != _monitor)
        {
            Native.RECT here = Native.GetMonitorInfo(_monitor).Monitor, there = Native.GetMonitorInfo(monitor).Monitor;
            return new Point(there.Left + there.Right > here.Left + here.Right ? 0 : 1, 0);
        }
        return _mine.Side switch
        {
            SidebarSide.Left => new Point(0, 0),
            SidebarSide.Right => new Point(1, 0),
            _ => new Point(grabX, 1),
        };
    }

    private void FinishDrag(Native.POINT mouse)
    {
        if (_dragged is not Card dragged || _ghost is not DragGhost ghost)
            return;
        Card? target = CardAt(mouse);
        if (IsOverStrip(mouse))
        {
            EndDrag();
            if (target is not null && target != dragged)
                _tracker.Combine(dragged.Group, target.Group);
        }
        else if (HasGame(dragged))
        {
            EndDrag(); // It takes over the screen, wherever it's dropped.
            StepAside();
            _tracker.AddToStage(dragged.Group);
        }
        else
        {
            LandDropped(dragged, ghost, mouse);
            return;
        }
        RefreshWindows();
    }

    /// <summary>Lets the copy get to where the window goes, and then opens the window.</summary>
    private void LandDropped(Card card, DragGhost ghost, Native.POINT mouse)
    {
        (Native.RECT bounds, Native.RECT visible) = ghost.GetDropBounds(mouse);
        IntPtr monitor = Native.MonitorFromPoint(mouse, Native.MONITOR_DEFAULTTONEAREST);
        if (monitor == _monitor && card.Group.Open.Count > 0 && Native.GetRestoreCommand(card.Group.Open[0]) == Native.SW_RESTORE)
            visible = Native.GetMonitorInfo(monitor).Work; // It opens maximized.
        bool toSpots = monitor != _monitor && _settings.PlaceWindows && !Native.IsKeyDown(Native.VK_CONTROL);
        bool maximize = false;
        if (toSpots && card.Group.Open.Count > 0)
        {
            IntPtr front = card.Group.Open[0];
            int border = visible.Left - bounds.Left; // Invisible, but part of the window.
            if (WindowPlacer.FindPlace(_settings, front, monitor) is Native.RECT place)
            {
                RememberPlace(front);
                bounds = place;
            }
            else if (WindowPlacer.TakeEarlier(_settings, front, monitor) is WindowPlacer.Earlier earlier)
            {
                bounds = WindowPlacer.Resize(bounds, earlier, mouse, monitor);
                maximize = earlier.Maximized;
            }
            visible = bounds;
            visible.Left += border;
            visible.Right -= border;
            visible.Bottom -= border;
            if (maximize)
                visible = Native.GetMonitorInfo(monitor).Work;
        }

        _dragged = null;
        _ghost = null;
        _landing = ghost; // It closes by itself, once the window is open.
        foreach (Card other in _cards)
            other.SetHovered(false);
        ghost.Land(visible, () =>
        {
            _landing = null;
            OpenDropped(card.Group, bounds, mouse, toSpots);
            if (maximize && card.Group.Open.Count > 0)
                Native.ShowWindowAsync(card.Group.Open[0], Native.SW_SHOWMAXIMIZED);
            RefreshWindows(); // Remove the card before showing it again, or its icon would flash back.
            if (_cards.Contains(card))
                card.SetDragged(false);
            LivePreview.RepositionAll();
        });
    }

    /// <param name="toSpots">Whether windows go to their app's saved spot, if there is one.</param>
    private void OpenDropped(WindowGroup group, Native.RECT bounds, Native.POINT mouse, bool toSpots)
    {
        if (group.Open.Count == 0)
            return;
        IntPtr front = group.Open[0];

        IntPtr monitor = Native.MonitorFromPoint(mouse, Native.MONITOR_DEFAULTTONEAREST);
        if (monitor == _monitor)
        {
            // Maximized windows fill the screen wherever they're dropped.
            if (Native.GetRestoreCommand(front) != Native.SW_RESTORE)
                Native.OpenAt(front, bounds);
            _tracker.AddToStage(group);
            return;
        }

        _tracker.Release(group);
        foreach (IntPtr hwnd in Enumerable.Reverse(group.Open))
        {
            if (hwnd == front)
            {
                Native.OpenAt(hwnd, bounds);
                continue;
            }
            if (toSpots && WindowPlacer.FindPlace(_settings, hwnd, monitor) is Native.RECT place)
            {
                RememberPlace(hwnd);
                Native.OpenAt(hwnd, place);
                continue;
            }
            // The rest of the group opens behind the first window, each a little further down.
            int offset = 32 * group.Open.IndexOf(hwnd);
            Native.RECT own = Native.GetPlacement(hwnd).NormalPosition;
            if (toSpots && WindowPlacer.TakeEarlier(_settings, hwnd, monitor) is WindowPlacer.Earlier earlier)
                own = new Native.RECT { Right = earlier.Width, Bottom = earlier.Height };
            Native.OpenAt(hwnd, new Native.RECT
            {
                Left = bounds.Left + offset,
                Top = bounds.Top + offset,
                Right = bounds.Left + offset + own.Width,
                Bottom = bounds.Top + offset + own.Height,
            });
        }
        Native.SetForegroundWindow(front);
    }

    private void RememberPlace(IntPtr hwnd) => WindowPlacer.Remember(hwnd, _monitor, WindowPlacer.GetNormalPlace(hwnd),
        maximized: Native.GetRestoreCommand(hwnd) == Native.SW_RESTORE);

    private bool IsOverStrip(Native.POINT point) => _strip.Contains(point);

    protected override void OnLostMouseCapture(MouseEventArgs e)
    {
        base.OnLostMouseCapture(e);
        EndDrag();
    }

    /// <summary>A window let go over the sidebar, or on its way there, goes into it.</summary>
    private void OnWindowDropped()
    {
        IntPtr hwnd = _drags.Window;
        Native.GetCursorPos(out Native.POINT mouse);
        DropHint.Visibility = Visibility.Collapsed;
        if (!UpdateAim(mouse, _drags.IsMoving))
        {
            EndIncoming();
            return;
        }

        Native.RECT bounds = _drags.StartBounds;
        bool maximized = _drags.StartedMaximized;
        if (_drags.StartMonitor != _monitor)
        {
            if (WindowPlacer.TakeEarlier(_settings, hwnd, _monitor) is WindowPlacer.Earlier earlier)
            {
                bounds.Right = bounds.Left + earlier.Width;
                bounds.Bottom = bounds.Top + earlier.Height;
                maximized = earlier.Maximized;
            }
            CenterOnMonitor(ref bounds); // It came from another monitor, so it can't go back there.
        }
        _tracker.SendToSidebar(hwnd, bounds, maximized);
        RefreshWindows();
        EndIncoming(liftVeilLater: true);
    }

    /// <summary>
    /// Swaps a window that's being dragged for a copy that shrinks to card size, to show it can be
    /// dropped. The window itself can't be resized while its own app is busy moving it.
    /// </summary>
    private void ShrinkIncoming(Native.POINT mouse)
    {
        IntPtr hwnd = _drags.Window;
        Native.RECT held = Native.GetVisibleBounds(hwnd);
        if (held.Width <= 0 || held.Height <= 0)
            return;
        // The same fit as a card's preview.
        double dpi = VisualTreeHelper.GetDpi(this).DpiScaleX;
        double fit = Math.Min(PreviewWidth / held.Width, PreviewHeight / held.Height) * CardScale * dpi;
        var size = new Native.SIZE { Width = (int)Math.Round(held.Width * fit), Height = (int)Math.Round(held.Height * fit) };

        _incoming = new DragGhost(hwnd, null, size, held, mouse, findCorner: null, _ => _aim.IsCaught, Lean);
        _drags.IsShrunk = true;
        _incoming.Shown += () => _veil ??= WindowVeil.TryCreate(hwnd);
        _incoming.FullSize += () => EndIncoming(); // Pulled away again, so the real window takes over.
        _incoming.Show();
    }

    private async void EndIncoming(bool liftVeilLater = false)
    {
        if (_incoming is null)
            return;
        DragGhost ghost = _incoming;
        WindowVeil? veil = _veil;
        _incoming = null;
        _veil = null;
        _drags.IsShrunk = false;
        if (liftVeilLater)
        {
            ghost.Close();
            await System.Threading.Tasks.Task.Delay(400); // Stay hidden until the window has finished minimizing.
        }
        veil?.Dispose();
        ghost.Close();
    }

    private void CenterOnMonitor(ref Native.RECT rect)
    {
        Native.RECT work = Native.GetMonitorInfo(_monitor).Work;
        int width = Math.Min(rect.Width, work.Width), height = Math.Min(rect.Height, work.Height);
        rect.Left = work.Left + (work.Width - width) / 2;
        rect.Top = work.Top + (work.Height - height) / 2;
        rect.Right = rect.Left + width;
        rect.Bottom = rect.Top + height;
    }

    private void EndDrag()
    {
        if (_dragged is null)
            return;
        // A card that's already gone stays empty, or it would flash back for a frame.
        if (_cards.Contains(_dragged))
            _dragged.SetDragged(false);
        _dragged = null;
        _ghost?.Close();
        _ghost = null;
        LivePreview.RepositionAll();
        foreach (Card card in _cards)
            card.SetHovered(false);
    }

    private Card? CardAt(Native.POINT mouse)
    {
        var element = InputHitTest(PointFromScreen(new Point(mouse.X, mouse.Y))) as DependencyObject;
        while (element is not null and not System.Windows.Controls.Button)
            element = VisualTreeHelper.GetParent(element);
        return (element as FrameworkElement)?.DataContext as Card;
    }
}
