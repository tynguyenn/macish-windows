using System;
using System.Collections.Specialized;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.VisualBasic.FileIO;

namespace MacishWindows;

/// <summary>
/// A new screenshot in the bottom right corner, like on a Mac. Dragging it into an app takes it out of the
/// Screenshots folder. Left alone, it goes away and the file stays. Clicking opens it.
/// </summary>
internal sealed class ScreenshotPopup : Window
{
    private const double LargestWidth = 240, LargestHeight = 170, SmallestSide = 48;
    private const double Shadow = 18;      // Room around the picture.
    private const double DraggedScale = 0.5, DraggedOpacity = 0.8; // So it doesn't hide where it's going.
    private const double MoveMilliseconds = 200;
    private static readonly TimeSpan Visible = TimeSpan.FromSeconds(5);

    private readonly string _path, _copy;
    private readonly Border _card;
    private readonly ScaleTransform _scale = new();
    private readonly TranslateTransform _slide = new();
    private readonly DispatcherTimer _timer = new() { Interval = Visible };
    private IntPtr _hwnd;
    private Native.RECT _home;
    private Point? _pressed;
    private bool _dragging, _leaving;

    /// <param name="copy">The file that's handed to other apps, because the one at <paramref name="path"/> goes away.</param>
    public ScreenshotPopup(string path, string copy, BitmapSource picture)
    {
        _path = path;
        _copy = copy;

        double fit = Math.Min(Math.Min(LargestWidth / picture.PixelWidth, LargestHeight / picture.PixelHeight), 1);
        _card = new Border
        {
            Width = Math.Max(picture.PixelWidth * fit, SmallestSide),
            Height = Math.Max(picture.PixelHeight * fit, SmallestSide),
            Margin = new Thickness(Shadow),
            CornerRadius = new CornerRadius(8),
            BorderBrush = new SolidColorBrush(Color.FromArgb(0xB0, 0xFF, 0xFF, 0xFF)),
            BorderThickness = new Thickness(1),
            Background = new ImageBrush(picture) { Stretch = Stretch.Uniform },
            Effect = new DropShadowEffect { BlurRadius = Shadow, ShadowDepth = 3, Direction = 270, Opacity = 0.5 },
            RenderTransform = new TransformGroup { Children = { _scale, _slide } },
            Cursor = Cursors.Hand,
        };
        RenderOptions.SetBitmapScalingMode(_card, BitmapScalingMode.HighQuality);

        Title = "macish-windows screenshot";
        Content = _card;
        SizeToContent = SizeToContent.WidthAndHeight;
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ShowInTaskbar = false;
        ShowActivated = false;
        Topmost = true;
        Left = Top = -10000; // Out of sight until its size is known.

        _timer.Tick += (_, _) => Dismiss();
        _card.MouseEnter += (_, _) => _timer.Stop();
        _card.MouseLeave += (_, _) => RestartTimer();
        ContentRendered += (_, _) => Appear(); // Any earlier, and WPF would move it back.
    }

    /// <summary>Slides out of the screen. The file stays where it is.</summary>
    public void Dismiss()
    {
        if (_leaving)
            return;
        _leaving = true;
        _timer.Stop();
        if (!_dragging) // Otherwise, once it's dropped.
            Leave();
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        _hwnd = new WindowInteropHelper(this).Handle;
        SetStyle(Native.WS_EX_TOOLWINDOW | Native.WS_EX_NOACTIVATE, true);
    }

    protected override void OnClosed(EventArgs e)
    {
        base.OnClosed(e);
        _timer.Stop();
    }

    private void SetStyle(long flags, bool on)
    {
        long style = Native.GetWindowLongPtr(_hwnd, Native.GWL_EXSTYLE).ToInt64();
        Native.SetWindowLongPtr(_hwnd, Native.GWL_EXSTYLE, new IntPtr(on ? style | flags : style & ~flags));
    }

    /// <summary>On the monitor with the mouse, which is where the screenshot was just taken.</summary>
    private void Appear()
    {
        Native.GetCursorPos(out Native.POINT mouse);
        Native.RECT work = Native.GetMonitorInfo(Native.MonitorFromPoint(mouse, Native.MONITOR_DEFAULTTONEAREST)).Work;
        MoveTo(work.Left, work.Top); // First, so it takes on that monitor's scale.
        UpdateLayout();
        Native.GetWindowRect(_hwnd, out Native.RECT size);
        _home = new Native.RECT { Left = work.Right - size.Width, Top = work.Bottom - size.Height, Right = work.Right, Bottom = work.Bottom };
        MoveTo(_home.Left, _home.Top);
        Slide(ActualWidth, 0);
        RestartTimer();
    }

    private void MoveTo(int x, int y) =>
        Native.SetWindowPos(_hwnd, Native.HWND_TOPMOST, x, y, 0, 0, Native.SWP_NOACTIVATE | SWP_NOSIZE);

    private const uint SWP_NOSIZE = 0x0001;

    private void Slide(double from, double to, Action? done = null)
    {
        var move = new DoubleAnimation(from, to, TimeSpan.FromMilliseconds(MoveMilliseconds))
        {
            EasingFunction = new CubicEase { EasingMode = to == 0 ? EasingMode.EaseOut : EasingMode.EaseIn },
        };
        if (done is not null)
            move.Completed += (_, _) => done();
        _slide.BeginAnimation(TranslateTransform.XProperty, move);
    }

    private void Leave() => Slide(0, ActualWidth, Close);

    private void RestartTimer()
    {
        _timer.Stop();
        if (!_leaving && !_dragging)
            _timer.Start();
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        _pressed = e.GetPosition(this);
        CaptureMouse();
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (_pressed is not Point start || _leaving)
            return;
        Vector moved = e.GetPosition(this) - start;
        if (Math.Abs(moved.X) < SystemParameters.MinimumHorizontalDragDistance && Math.Abs(moved.Y) < SystemParameters.MinimumVerticalDragDistance)
            return;
        ReleasePress();
        Drag(start);
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonUp(e);
        bool clicked = _pressed is not null;
        ReleasePress();
        if (clicked)
            Open();
    }

    private void ReleasePress()
    {
        _pressed = null;
        ReleaseMouseCapture();
    }

    private void Open()
    {
        try
        {
            Process.Start(new ProcessStartInfo(_path) { UseShellExecute = true })?.Dispose();
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or FileNotFoundException)
        {
            // Moved, or nothing opens pictures.
        }
        Dismiss();
    }

    /// <summary>Hands the picture to whichever app it's dropped on. Returns once it's let go.</summary>
    /// <param name="grab">Where it's held, in this window.</param>
    private void Drag(Point grab)
    {
        _dragging = true;
        _timer.Stop();
        SetStyle(Native.WS_EX_TRANSPARENT, true); // Or it would be dropped on itself.
        _scale.CenterX = grab.X - Shadow;
        _scale.CenterY = grab.Y - Shadow;
        _scale.ScaleX = _scale.ScaleY = DraggedScale;
        _card.Opacity = DraggedOpacity;
        GiveFeedback += Follow;

        var data = new DataObject();
        data.SetFileDropList(new StringCollection { _copy });
        DragDropEffects result = DragDrop.DoDragDrop(this, data, DragDropEffects.Copy);

        GiveFeedback -= Follow;
        _dragging = false;
        if (result != DragDropEffects.None)
        {
            Discard();
            _leaving = true;
            Close();
            return;
        }

        // Not dropped on anything that takes pictures, so go back to the corner.
        SetStyle(Native.WS_EX_TRANSPARENT, false);
        _scale.ScaleX = _scale.ScaleY = 1;
        _card.Opacity = 1;
        MoveTo(_home.Left, _home.Top);
        if (_leaving)
            Leave();
        else
            RestartTimer();

        void Follow(object sender, GiveFeedbackEventArgs e)
        {
            double dpi = VisualTreeHelper.GetDpi(this).DpiScaleX;
            Native.GetCursorPos(out Native.POINT mouse);
            MoveTo(mouse.X - (int)Math.Round(grab.X * dpi), mouse.Y - (int)Math.Round(grab.Y * dpi));
        }
    }

    /// <summary>To the Recycle Bin rather than gone for good, in case it was dropped in the wrong place.</summary>
    private void Discard()
    {
        try
        {
            FileSystem.DeleteFile(_path, UIOption.OnlyErrorDialogs, RecycleOption.SendToRecycleBin);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or OperationCanceledException)
        {
            // It just stays in the folder.
        }
    }
}
