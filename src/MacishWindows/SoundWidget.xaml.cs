using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;

namespace MacishWindows;

/// <summary>
/// Switches between speakers and headphones, and changes the volume. Lies on the desktop, below other windows.
/// Or it stays hidden until its home on the wallpaper is clicked, and then opens on top.
/// </summary>
public partial class SoundWidget : Window
{
    private const double Radius = 28, Gap = 24; // From the edges of the monitor.
    private const double SidebarDepth = 198;    // At the normal card size.
    private const double HomeGap = 14;          // Between it and its home.
    private const double WheelStep = 2;
    private const int FadeMilliseconds = 140;

    private static readonly DependencyProperty FadeProperty = DependencyProperty.Register("Fade", typeof(double), typeof(SoundWidget),
        new PropertyMetadata(1.0, (widget, _) => ((SoundWidget)widget).ApplyFade()));

    // Behind the controls, so white text is readable on a bright wallpaper.
    private static readonly Brush GlassTint = Frozen(0x66, 0x10), FrostTint = Frozen(0x78, 0x1C), NoGlassTint = Frozen(0xEE, 0x2A);

    private readonly AppSettings _settings;
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(5) };
    private readonly Native.WinEventProc _callback; // Kept in a field so it isn't garbage collected while Windows uses it.
    private IntPtr _hwnd, _hook;
    private GlassPane? _glass;
    private List<SoundOutput> _outputs = new();
    private string? _current;
    private readonly SoundOutputs.Watcher _watcher;
    private int _refreshing; // 1 while a refresh is on its way.
    private bool _reading, _raised;
    private bool _open = true; // Only ever false when it opens from its home.
    private Native.POINT? _grab; // From the corner of the window to the mouse, while it's being moved.

    public SoundWidget(AppSettings settings)
    {
        _settings = settings;
        InitializeComponent();
        Left = Top = -10000; // Out of sight until it's in place.
        Shadow.SizeChanged += (_, _) => CutOutShadow();
        Choices.SizeChanged += (_, _) => MarkCurrent(slide: false);
        _callback = (_, _, _, _, _, _, _) => _ = FollowDesktop();
        _timer.Tick += (_, _) => Settle();
        _watcher = new SoundOutputs.Watcher(RefreshSoon);
        ContentRendered += (_, _) => StartOver(); // Any earlier, and WPF would move it back.
        _settings.PropertyChanged += OnSettingChanged;
        Refresh();
        _timer.Start();
    }

    private static SolidColorBrush Frozen(byte alpha, byte gray)
    {
        var brush = new SolidColorBrush(Color.FromArgb(alpha, gray, gray, gray));
        brush.Freeze();
        return brush;
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        _hwnd = new WindowInteropHelper(this).Handle;
        long style = Native.GetWindowLongPtr(_hwnd, Native.GWL_EXSTYLE).ToInt64();
        Native.SetWindowLongPtr(_hwnd, Native.GWL_EXSTYLE, new IntPtr(style | Native.WS_EX_TOOLWINDOW | Native.WS_EX_NOACTIVATE));
        const uint foreground = 3, outOfContext = 0;
        _hook = Native.SetWinEventHook(foreground, foreground, IntPtr.Zero, _callback, 0, 0, outOfContext);
    }

    protected override void OnClosed(EventArgs e)
    {
        base.OnClosed(e);
        _timer.Stop();
        _watcher.Dispose();
        _settings.PropertyChanged -= OnSettingChanged;
        Native.UnhookWinEvent(_hook);
        _glass?.Dispose();
        _glass = null;
    }

    private void OnSettingChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(AppSettings.SoundLook))
            PlaceGlass();
        else if ((e.PropertyName == nameof(AppSettings.SoundPlace) && _settings.SoundPlace is null)
            || (e.PropertyName == nameof(AppSettings.SoundOpenPlace) && _settings.SoundOpenPlace is null))
            GoHome();
        else if (e.PropertyName is nameof(AppSettings.SoundHome) or nameof(AppSettings.SoundHidden))
            StartOver();
        else if (e.PropertyName == nameof(AppSettings.SoundOutputsShown))
            FindOutputs();
    }

    // Outputs and volume

    /// <summary>Changes come in bursts, and on other threads.</summary>
    private void RefreshSoon()
    {
        if (Interlocked.Exchange(ref _refreshing, 1) == 0)
            Dispatcher.BeginInvoke(DispatcherPriority.Background, Refresh);
    }

    private void Refresh()
    {
        _refreshing = 0;
        FindOutputs();
        string? current = SoundOutputs.GetCurrent();
        if (current != _current)
        {
            _current = current;
            MarkCurrent(slide: true);
        }
        _watcher.Follow(current);
        if (Volume.IsMouseCaptureWithin)
            return;
        (double level, bool muted) = SoundOutputs.GetVolume() ?? (0, true);
        ShowVolume(Math.Round(level * 100), muted);
    }

    private void FindOutputs()
    {
        List<SoundOutput> outputs = SoundOutputs.FindAll().Where(_settings.IsShown)
            .OrderBy(output => output.Kind).ThenBy(output => output.Name, StringComparer.CurrentCulture).ToList();
        NoChoices.Visibility = outputs.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        if (outputs.SequenceEqual(_outputs))
            return;
        _outputs = outputs;
        Choices.Children.Clear();
        foreach (SoundOutput output in outputs)
        {
            var choice = new RadioButton
            {
                Style = (Style)Resources["Output"],
                Tag = output.Glyph,
                Content = outputs.Count > 2 ? null : output.Name, // There's only room for the pictures.
                ToolTip = $"{output.Name} ({output.Device})",
            };
            AutomationProperties.SetName(choice, output.Name);
            choice.Checked += (_, _) =>
            {
                if (output.Id != _current) // Otherwise, it's only being marked.
                    Use(output);
            };
            Choices.Children.Add(choice);
        }
        MarkCurrent(slide: false);
    }

    private void Use(SoundOutput output)
    {
        SoundOutputs.Use(output.Id);
        _current = SoundOutputs.GetCurrent();
        MarkCurrent(slide: true);
        Refresh(); // Each output has its own volume.
    }

    /// <summary>Moves the white part of the switch to the output in use.</summary>
    private void MarkCurrent(bool slide)
    {
        int index = _outputs.FindIndex(output => output.Id == _current);
        for (int i = 0; i < Choices.Children.Count; i++)
            ((RadioButton)Choices.Children[i]).IsChecked = i == index;
        slide &= Chosen.Visibility == Visibility.Visible;
        Chosen.Visibility = index < 0 ? Visibility.Hidden : Visibility.Visible;
        if (index < 0 || Choices.ActualWidth == 0)
            return;
        double width = Choices.ActualWidth / _outputs.Count;
        Chosen.Width = width;
        ChosenPlace.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(index * width, TimeSpan.FromMilliseconds(slide ? 220 : 0))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
        });
    }

    private void ShowVolume(double percent, bool muted)
    {
        _reading = true;
        Volume.Value = percent;
        _reading = false;
        Percent.Text = $"{percent:0}%";
        Volume.Opacity = Percent.Opacity = muted ? 0.5 : 1;
        Mute.Content = muted ? "\uE74F" : percent switch { 0 => "\uE992", < 34 => "\uE993", < 67 => "\uE994", _ => "\uE995" };
        AutomationProperties.SetName(Mute, muted ? "Unmute" : "Mute");
    }

    private void OnVolumeChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_reading || _settings is null)
            return;
        double percent = Math.Round(e.NewValue);
        SoundOutputs.SetVolume(percent / 100);
        SoundOutputs.SetMuted(false);
        ShowVolume(percent, muted: false);
    }

    private void OnMute(object sender, RoutedEventArgs e)
    {
        if (SoundOutputs.GetVolume() is (_, bool muted))
            SoundOutputs.SetMuted(!muted);
        Refresh();
    }

    protected override void OnMouseWheel(MouseWheelEventArgs e)
    {
        base.OnMouseWheel(e);
        Volume.Value += Math.Sign(e.Delta) * WheelStep;
    }

    // Opening and closing

    /// <summary>Whether a click there should open it.</summary>
    internal bool IsHome(Native.POINT point) => _settings.OpensSoundFromHome && _settings.SoundHome!.Find() is Native.RECT home && home.Contains(point);

    public void Open()
    {
        if (_hwnd == IntPtr.Zero || _open)
            return;
        _open = true;
        BeginAnimation(FadeProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(FadeMilliseconds)));
        GoHome();
        SetShown(true);
    }

    /// <summary>Closes it if it was opened from its home and the mouse was pressed outside of it.</summary>
    /// <returns>Whether that closed it.</returns>
    internal bool CloseFrom(Native.POINT point)
    {
        if (!_open || !_settings.OpensSoundFromHome || GetPane().Contains(point))
            return false;
        _open = false;
        var fade = new DoubleAnimation(0, TimeSpan.FromMilliseconds(FadeMilliseconds));
        fade.Completed += (_, _) =>
        {
            if (!_open)
                SetShown(false);
        };
        BeginAnimation(FadeProperty, fade);
        return true;
    }

    /// <summary>Hides it if it should be opened from its home, and shows it otherwise.</summary>
    private void StartOver()
    {
        if (_hwnd == IntPtr.Zero)
            return;
        _open = !_settings.OpensSoundFromHome;
        BeginAnimation(FadeProperty, null);
        GoHome();
        SetShown(_open);
    }

    private void SetShown(bool shown)
    {
        Native.SetWindowPos(_hwnd, IntPtr.Zero, 0, 0, 0, 0, Native.SWP_NOMOVE | Native.SWP_NOSIZE | Native.SWP_NOZORDER | Native.SWP_NOACTIVATE
            | (shown ? Native.SWP_SHOWWINDOW : Native.SWP_HIDEWINDOW));
        if (!shown)
            _glass?.Hide();
    }

    private void ApplyFade()
    {
        double fade = (double)GetValue(FadeProperty);
        Body.Opacity = fade;
        _glass?.SetOpacity(fade);
    }

    // Place on the desktop

    private double Dpi => VisualTreeHelper.GetDpi(this).DpiScaleX;

    /// <summary>Goes to where it was dragged. Otherwise above its home, or else the top right corner of the main monitor, beside its sidebar.</summary>
    public void GoHome()
    {
        if (_hwnd == IntPtr.Zero || _grab is not null || !_open)
            return;
        List<IntPtr> monitors = Native.GetMonitors();
        if (monitors.Count == 0)
            return; // For a moment, while displays change.
        IntPtr main = monitors.Find(monitor => (Native.GetMonitorInfo(monitor).Flags & Native.MONITORINFOF_PRIMARY) != 0);
        bool popup = _settings.OpensSoundFromHome;
        SoundPlace? saved = popup ? _settings.SoundOpenPlace : _settings.SoundPlace;
        Native.RECT? opener = popup ? _settings.SoundHome!.Find() : null;
        IntPtr home = saved is null ? IntPtr.Zero : monitors.Find(monitor => Native.GetMonitorId(monitor) == saved.Monitor);
        if (home == IntPtr.Zero && opener is Native.RECT near)
            home = Native.MonitorFromRect(ref near, Native.MONITOR_DEFAULTTONEAREST);
        else
            opener = null;
        IntPtr target = home != IntPtr.Zero ? home : main != IntPtr.Zero ? main : monitors[0];

        Native.RECT work = Native.GetMonitorInfo(target).Work;
        Move(work.Left, work.Top); // First, so it takes on that monitor's scale.
        UpdateLayout();
        Native.RECT pane = GetPane();
        int right, top;
        if (opener is Native.RECT spot)
        {
            int gap = (int)Math.Round(HomeGap * Dpi);
            right = work.Right - (spot.Left + spot.Right + pane.Width) / 2;
            top = spot.Top - gap - pane.Height;
            if (top < work.Top)
                top = spot.Bottom + gap;
            top -= work.Top;
        }
        else if (home != IntPtr.Zero)
        {
            (right, top) = (saved!.Right, saved.Top);
        }
        else
        {
            MonitorSettings sidebar = _settings.ForMonitor(Native.GetMonitorId(target));
            bool beside = _settings.SidebarEnabled && sidebar.Side == SidebarSide.Right;
            right = (int)Math.Round((Gap + (beside ? SidebarDepth * sidebar.CardScale : 0)) * Dpi);
            top = (int)Math.Round(Gap * Dpi);
        }
        MovePane(work.Right - right - pane.Width, work.Top + top);
        if (popup)
        {
            Raise();
            return;
        }
        Lower();
        _ = FollowDesktop();
    }

    /// <summary>The glass itself, without the shadow around it.</summary>
    private Native.RECT GetPane()
    {
        Point corner = Pane.PointToScreen(default), end = Pane.PointToScreen(new Point(Pane.ActualWidth, Pane.ActualHeight));
        return new Native.RECT
        {
            Left = (int)Math.Round(corner.X), Top = (int)Math.Round(corner.Y), Right = (int)Math.Round(end.X), Bottom = (int)Math.Round(end.Y),
        };
    }

    /// <summary>Moves the glass to a place, or as close as it can get without leaving the monitor.</summary>
    private void MovePane(int left, int top)
    {
        Native.RECT pane = GetPane();
        var place = new Native.RECT { Left = left, Top = top, Right = left + pane.Width, Bottom = top + pane.Height };
        Native.RECT work = Native.GetMonitorInfo(Native.MonitorFromRect(ref place, Native.MONITOR_DEFAULTTONEAREST)).Work;
        left = Math.Max(Math.Min(left, work.Right - pane.Width), work.Left);
        top = Math.Max(Math.Min(top, work.Bottom - pane.Height), work.Top);
        Native.GetWindowRect(_hwnd, out Native.RECT window);
        Move(window.Left + left - pane.Left, window.Top + top - pane.Top);
        PlaceGlass();
    }

    private void Move(int left, int top) =>
        Native.SetWindowPos(_hwnd, IntPtr.Zero, left, top, 0, 0, Native.SWP_NOSIZE | Native.SWP_NOZORDER | Native.SWP_NOACTIVATE);

    private void PlaceGlass()
    {
        if (_hwnd == IntPtr.Zero || !_open || PresentationSource.FromVisual(this) is null)
            return;
        if (_glass is { IsAlive: false })
        {
            _glass.Dispose();
            _glass = null;
        }
        _glass ??= GlassPane.TryCreate();
        bool frosted = _settings.SoundLook == GlassLook.Frosted;
        _glass?.SetOpacity((double)GetValue(FadeProperty));
        _glass?.Place(_hwnd, GetPane(), (float)(Radius * Dpi), _settings.SoundLook);
        Pane.Background = _glass is null ? NoGlassTint : frosted ? FrostTint : GlassTint;
    }

    private void CutOutShadow()
    {
        var all = new RectangleGeometry(new Rect(Shadow.RenderSize));
        var pane = new RectangleGeometry(new Rect(18, 18, Pane.Width, Pane.Height), Radius, Radius);
        Shadow.Clip = new CombinedGeometry(GeometryCombineMode.Exclude, all, pane);
    }

    private void Lower()
    {
        const uint order = Native.SWP_NOMOVE | Native.SWP_NOSIZE | Native.SWP_NOACTIVATE;
        if (_raised)
            Native.SetWindowPos(_hwnd, Native.HWND_NOTOPMOST, 0, 0, 0, 0, order);
        _raised = false;
        Native.SetWindowPos(_hwnd, Native.HWND_BOTTOM, 0, 0, 0, 0, order);
        PlaceGlass();
    }

    /// <summary>Another window may have gone below this one, or the desktop may have changed size or be a new one.</summary>
    private void Settle()
    {
        if (_raised)
            PlaceGlass();
        else if (_open)
            Lower();
    }

    private void Raise()
    {
        _raised = true;
        Native.SetWindowPos(_hwnd, Native.HWND_TOPMOST, 0, 0, 0, 0, Native.SWP_NOMOVE | Native.SWP_NOSIZE | Native.SWP_NOACTIVATE);
        PlaceGlass();
    }

    /// <summary>Win+D lifts the desktop over everything. This stays on it, and goes back down with it.</summary>
    private async Task FollowDesktop()
    {
        if (_settings.OpensSoundFromHome)
            return; // On top of everything already.
        if (!IsDesktop(Native.GetForegroundWindow()))
        {
            Lower();
            return;
        }
        await Task.Delay(200); // The desktop comes up a little later.
        if (_hwnd == IntPtr.Zero || !IsVisible || _settings.OpensSoundFromHome || !IsDesktop(Native.GetForegroundWindow()))
            return;
        Native.RECT pane = GetPane();
        var middle = new Native.POINT { X = (pane.Left + pane.Right) / 2, Y = (pane.Top + pane.Bottom) / 2 };
        if (!IsDesktop(Native.GetAncestor(Native.WindowFromPoint(middle), Native.GA_ROOT)))
            return;
        Raise();
    }

    private static bool IsDesktop(IntPtr hwnd) => Native.GetClassName(hwnd) is "Progman" or "WorkerW";

    private void OnPress(object sender, MouseButtonEventArgs e)
    {
        Native.GetCursorPos(out Native.POINT mouse);
        Native.RECT pane = GetPane();
        _grab = new Native.POINT { X = mouse.X - pane.Left, Y = mouse.Y - pane.Top };
        Pane.CaptureMouse();
    }

    private void OnDrag(object sender, MouseEventArgs e)
    {
        if (_grab is not Native.POINT grab)
            return;
        Native.GetCursorPos(out Native.POINT mouse);
        MovePane(mouse.X - grab.X, mouse.Y - grab.Y);
    }

    private void OnRelease(object sender, MouseButtonEventArgs e) => Pane.ReleaseMouseCapture();

    private void OnReleased(object sender, MouseEventArgs e)
    {
        if (_grab is null || e.OriginalSource != Pane)
            return;
        _grab = null;
        Native.RECT pane = GetPane();
        IntPtr monitor = Native.MonitorFromRect(ref pane, Native.MONITOR_DEFAULTTONEAREST);
        Native.RECT work = Native.GetMonitorInfo(monitor).Work;
        var place = new SoundPlace(Native.GetMonitorId(monitor), work.Right - pane.Right, pane.Top - work.Top);
        if (_settings.OpensSoundFromHome)
            _settings.SoundOpenPlace = place;
        else
            _settings.SoundPlace = place;
    }
}
