using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using Forms = System.Windows.Forms;

namespace MacishWindows;

/// <summary>Shows the wallpaper on every monitor, over all windows, to draw a box around a part of it.</summary>
internal sealed class HomePicker : Window
{
    private const int SmallestBox = 24;                  // Any smaller is a click, or a slip.
    private const int ClickWidth = 140, ClickHeight = 100; // The box around a click.

    private readonly Canvas _canvas = new() { Background = new SolidColorBrush(Color.FromArgb(1, 0, 0, 0)) };
    private readonly System.Windows.Shapes.Path _shade = new() { Fill = new SolidColorBrush(Color.FromArgb(0x66, 0, 0, 0)) };
    private readonly Border _box = new()
    {
        BorderBrush = Brushes.White, BorderThickness = new Thickness(2), CornerRadius = new CornerRadius(10), Visibility = Visibility.Hidden,
    };
    private readonly Border _hint = new()
    {
        Background = new SolidColorBrush(Color.FromArgb(0xF0, 0x24, 0x24, 0x24)), CornerRadius = new CornerRadius(18), Padding = new Thickness(22, 12, 22, 13),
    };
    private readonly Native.RECT _screen;
    private IntPtr _hwnd;
    private GlassPane? _wallpaper;
    private Native.POINT? _start;
    private bool _done;

    /// <param name="thing">What it's for, such as "the sound control".</param>
    public HomePicker(string thing)
    {
        System.Drawing.Rectangle all = Forms.SystemInformation.VirtualScreen;
        _screen = new Native.RECT { Left = all.Left, Top = all.Top, Right = all.Right, Bottom = all.Bottom };
        Title = "macish-windows home picker";
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        Background = Brushes.Transparent;
        ShowInTaskbar = false;
        Topmost = true;
        Cursor = Cursors.Cross;
        Left = Top = -10000; // Out of sight until it's in place.
        Width = Height = 100;
        _hint.Child = new TextBlock
        {
            Text = $"Draw a box around the spot that should open {thing}. Press Esc to cancel.",
            Foreground = Brushes.White, FontSize = 15, FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI"),
        };
        _canvas.Children.Add(_shade);
        _canvas.Children.Add(_box);
        _canvas.Children.Add(_hint);
        Content = _canvas;
        ContentRendered += (_, _) => Cover();
        SizeChanged += (_, _) => Draw(null);
        Deactivated += (_, _) => Finish(null);
    }

    /// <summary>Raised with the box, in pixels. Not if it was canceled.</summary>
    public event Action<Native.RECT>? Picked;

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        var source = (HwndSource)PresentationSource.FromVisual(this);
        _hwnd = source.Handle;
        Native.MakeClear(source);
        Native.MarkNotFullscreen(_hwnd);
        long style = Native.GetWindowLongPtr(_hwnd, Native.GWL_EXSTYLE).ToInt64();
        Native.SetWindowLongPtr(_hwnd, Native.GWL_EXSTYLE, new IntPtr(style | Native.WS_EX_TOOLWINDOW));
    }

    protected override void OnClosed(EventArgs e)
    {
        _done = true;
        _wallpaper?.Dispose();
        base.OnClosed(e);
    }

    private void Cover()
    {
        // Without the copy, such as on Windows 10, windows that are in the way stay visible.
        _wallpaper = GlassPane.TryCreate();
        _wallpaper?.Place(Native.HWND_TOPMOST, _screen, 0, look: null);
        Native.SetWindowPos(_hwnd, Native.HWND_TOPMOST, _screen.Left, _screen.Top, _screen.Width, _screen.Height, 0);
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        Press();
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        Follow();
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonUp(e);
        Release();
    }

    protected override void OnMouseRightButtonDown(MouseButtonEventArgs e) => Finish(null);

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.Key == Key.Escape)
            Finish(null);
    }

    private void Press()
    {
        Native.GetCursorPos(out Native.POINT mouse);
        _start = mouse;
        CaptureMouse();
    }

    private void Follow()
    {
        if (_start is Native.POINT start)
            Draw(GetBox(start));
    }

    private void Release()
    {
        if (_start is not Native.POINT start)
            return;
        Native.RECT box = GetBox(start);
        if (box.Width < SmallestBox || box.Height < SmallestBox)
        {
            box = new Native.RECT { Left = start.X - ClickWidth / 2, Top = start.Y - ClickHeight / 2 };
            box.Right = box.Left + ClickWidth;
            box.Bottom = box.Top + ClickHeight;
        }
        Finish(box);
    }

    private static Native.RECT GetBox(Native.POINT start)
    {
        Native.GetCursorPos(out Native.POINT mouse);
        return new Native.RECT
        {
            Left = Math.Min(start.X, mouse.X), Top = Math.Min(start.Y, mouse.Y), Right = Math.Max(start.X, mouse.X), Bottom = Math.Max(start.Y, mouse.Y),
        };
    }

    private void Finish(Native.RECT? box)
    {
        if (_done)
            return; // Closing also deactivates it.
        _done = true;
        Close();
        if (box is Native.RECT picked)
            Picked?.Invoke(picked);
    }

    /// <summary>Darkens everything except the box, and puts the hint at the top of the main monitor.</summary>
    private void Draw(Native.RECT? box)
    {
        Geometry shade = new RectangleGeometry(new Rect(RenderSize));
        if (box is Native.RECT chosen)
        {
            var place = new Rect(ToHere(chosen.Left, chosen.Top), ToHere(chosen.Right, chosen.Bottom));
            shade = new CombinedGeometry(GeometryCombineMode.Exclude, shade, new RectangleGeometry(place, 10, 10));
            Canvas.SetLeft(_box, place.X);
            Canvas.SetTop(_box, place.Y);
            _box.Width = place.Width;
            _box.Height = place.Height;
            _box.Visibility = Visibility.Visible;
        }
        _shade.Data = shade;

        _hint.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        System.Drawing.Rectangle main = Forms.Screen.PrimaryScreen?.WorkingArea ?? default;
        Point middle = ToHere(main.Left + main.Width / 2, main.Top);
        Canvas.SetLeft(_hint, middle.X - _hint.DesiredSize.Width / 2);
        Canvas.SetTop(_hint, middle.Y + 60);
    }

    private Point ToHere(int x, int y)
    {
        double dpi = VisualTreeHelper.GetDpi(this).DpiScaleX;
        return new Point((x - _screen.Left) / dpi, (y - _screen.Top) / dpi);
    }
}
