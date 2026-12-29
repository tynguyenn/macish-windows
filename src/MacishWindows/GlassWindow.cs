using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace MacishWindows;

/// <summary>A window that looks like a piece of glass on the desktop, and never takes the focus.</summary>
public abstract class GlassWindow : Window
{
    private const double Radius = 28, ShadowSize = 18;
    private const double HomeGap = 14; // Between it and the spot on the wallpaper that opens it.
    private const int FadeMilliseconds = 140;

    private static readonly DependencyProperty FadeProperty = DependencyProperty.Register("Fade", typeof(double), typeof(GlassWindow),
        new PropertyMetadata(1.0, (window, _) => ((GlassWindow)window).ApplyFade()));

    // Behind the controls, so white text is readable on a bright wallpaper.
    private static readonly Brush GlassTint = Frozen(0x66, 0x10), FrostTint = Frozen(0x78, 0x1C), NoGlassTint = Frozen(0xEE, 0x2A);

    private Border _pane = null!;
    private FrameworkElement _body = null!;
    private GlassPane? _glass;

    protected GlassWindow(AppSettings settings)
    {
        Settings = settings;
        Left = Top = -10000; // Out of sight until it's in place.
    }

    protected AppSettings Settings { get; }
    protected IntPtr Hwnd { get; private set; }

    /// <summary>The glass is only drawn while this is on.</summary>
    protected bool IsOpen { get; set; } = true;

    protected double Dpi => VisualTreeHelper.GetDpi(this).DpiScaleX;

    /// <summary>Call this right after InitializeComponent.</summary>
    /// <param name="body">Everything that fades.</param>
    /// <param name="pane">The glass itself, without the shadow around it.</param>
    protected void SetParts(FrameworkElement body, FrameworkElement shadow, Border pane)
    {
        _body = body;
        _pane = pane;
        shadow.SizeChanged += (_, _) =>
        {
            // Not under the glass, because it would show through.
            var all = new Rect(shadow.RenderSize);
            Rect middle = all;
            middle.Inflate(-ShadowSize, -ShadowSize);
            shadow.Clip = new CombinedGeometry(GeometryCombineMode.Exclude, new RectangleGeometry(all), new RectangleGeometry(middle, Radius, Radius));
        };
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
        Hwnd = new WindowInteropHelper(this).Handle;
        long style = Native.GetWindowLongPtr(Hwnd, Native.GWL_EXSTYLE).ToInt64();
        Native.SetWindowLongPtr(Hwnd, Native.GWL_EXSTYLE, new IntPtr(style | Native.WS_EX_TOOLWINDOW | Native.WS_EX_NOACTIVATE));
    }

    protected override void OnClosed(EventArgs e)
    {
        base.OnClosed(e);
        IsOpen = false;
        _glass?.Dispose();
        _glass = null;
    }

    // Showing and hiding

    protected void FadeIn() => BeginAnimation(FadeProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(FadeMilliseconds)));

    protected void FadeOut(Action done)
    {
        var fade = new DoubleAnimation(0, TimeSpan.FromMilliseconds(FadeMilliseconds));
        fade.Completed += (_, _) => done();
        BeginAnimation(FadeProperty, fade);
    }

    /// <summary>Stops fading. It's fully visible or invisible from now on.</summary>
    protected void SetFade(double fade)
    {
        BeginAnimation(FadeProperty, null);
        SetValue(FadeProperty, fade);
    }

    private void ApplyFade()
    {
        double fade = (double)GetValue(FadeProperty);
        _body.Opacity = fade;
        _glass?.SetOpacity(fade);
    }

    protected void SetShown(bool shown)
    {
        Native.SetWindowPos(Hwnd, IntPtr.Zero, 0, 0, 0, 0, Native.SWP_NOMOVE | Native.SWP_NOSIZE | Native.SWP_NOZORDER | Native.SWP_NOACTIVATE
            | (shown ? Native.SWP_SHOWWINDOW : Native.SWP_HIDEWINDOW));
        if (!shown)
            _glass?.Hide();
    }

    // Place on the screen

    /// <summary>The glass itself, without the shadow around it.</summary>
    private protected Native.RECT GetPane()
    {
        Point corner = _pane.PointToScreen(default), end = _pane.PointToScreen(new Point(_pane.ActualWidth, _pane.ActualHeight));
        return new Native.RECT
        {
            Left = (int)Math.Round(corner.X), Top = (int)Math.Round(corner.Y), Right = (int)Math.Round(end.X), Bottom = (int)Math.Round(end.Y),
        };
    }

    /// <summary>Goes right above a spot on the wallpaper, or below it if there's no room.</summary>
    private protected void PlaceAbove(Native.RECT home)
    {
        Native.RECT work = Native.GetMonitorInfo(Native.MonitorFromRect(ref home, Native.MONITOR_DEFAULTTONEAREST)).Work;
        Move(work.Left, work.Top); // First, so it takes on that monitor's scale.
        UpdateLayout();
        Native.RECT pane = GetPane();
        int gap = (int)Math.Round(HomeGap * Dpi), top = home.Top - gap - pane.Height;
        MovePane((home.Left + home.Right - pane.Width) / 2, top < work.Top ? home.Bottom + gap : top);
    }

    /// <summary>Moves the glass to a place, or as close as it can get without leaving the monitor.</summary>
    protected void MovePane(int left, int top)
    {
        Native.RECT pane = GetPane();
        var place = new Native.RECT { Left = left, Top = top, Right = left + pane.Width, Bottom = top + pane.Height };
        Native.RECT work = Native.GetMonitorInfo(Native.MonitorFromRect(ref place, Native.MONITOR_DEFAULTTONEAREST)).Work;
        left = Math.Max(Math.Min(left, work.Right - pane.Width), work.Left);
        top = Math.Max(Math.Min(top, work.Bottom - pane.Height), work.Top);
        Native.GetWindowRect(Hwnd, out Native.RECT window);
        Move(window.Left + left - pane.Left, window.Top + top - pane.Top);
        PlaceGlass();
    }

    protected void Move(int left, int top) =>
        Native.SetWindowPos(Hwnd, IntPtr.Zero, left, top, 0, 0, Native.SWP_NOSIZE | Native.SWP_NOZORDER | Native.SWP_NOACTIVATE);

    protected void GoOnTop()
    {
        Native.SetWindowPos(Hwnd, Native.HWND_TOPMOST, 0, 0, 0, 0, Native.SWP_NOMOVE | Native.SWP_NOSIZE | Native.SWP_NOACTIVATE);
        PlaceGlass();
    }

    /// <summary>Puts the glass right behind this window.</summary>
    protected void PlaceGlass()
    {
        if (Hwnd == IntPtr.Zero || !IsOpen || PresentationSource.FromVisual(this) is null)
            return;
        if (_glass is { IsAlive: false })
        {
            _glass.Dispose();
            _glass = null;
        }
        _glass ??= GlassPane.TryCreate();
        _glass?.SetOpacity((double)GetValue(FadeProperty));
        _glass?.Place(Hwnd, GetPane(), (float)(Radius * Dpi), Settings.SoundLook);
        _pane.Background = _glass is null ? NoGlassTint : Settings.SoundLook == GlassLook.Frosted ? FrostTint : GlassTint;
    }
}
