using System;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;

namespace MacishWindows;

/// <summary>
/// A bar at the bottom of a monitor, while an app's window is put where it should go there. The window
/// can be moved and resized as often as needed before saving.
/// </summary>
public partial class SpotEditor : Window
{
    private const double LargestShare = 0.8; // Of the monitor, for a window that hasn't been there yet.

    private static SpotEditor? s_current;

    private readonly AppSettings _settings;
    private readonly AppChoice _app;
    private readonly MonitorChoice _choice;
    private readonly IntPtr _monitor;
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(200) };

    // For canceling.
    private readonly IntPtr _startMonitor;
    private readonly Native.RECT _startPlace;
    private readonly bool _startMinimized, _startMaximized;

    private SpotEditor(AppSettings settings, AppChoice app, MonitorChoice choice, IntPtr monitor)
    {
        _settings = settings;
        _app = app;
        _choice = choice;
        _monitor = monitor;
        _startMonitor = Native.GetHomeMonitor(app.Window);
        _startMinimized = Native.IsIconic(app.Window);
        _startMaximized = Native.GetPlacement(app.Window).ShowCmd == Native.SW_SHOWMAXIMIZED
            || Native.GetRestoreCommand(app.Window) == Native.SW_RESTORE;
        _startPlace = WindowPlacer.GetNormalPlace(app.Window);

        InitializeComponent();
        AppIcon.Source = app.Icon;
        _timer.Tick += (_, _) => Check();
        ContentRendered += (_, _) => MoveToMonitor();
    }

    /// <summary>The window being placed, or zero.</summary>
    internal static IntPtr Window => s_current?._app.Window ?? IntPtr.Zero;

    /// <summary>Brings the app's window to the monitor, and shows the bar.</summary>
    /// <param name="done">Called after saving or canceling.</param>
    internal static void Start(AppSettings settings, AppChoice app, MonitorChoice choice, Action done)
    {
        s_current?.Undo(); // Only one at a time.
        IntPtr monitor = Native.GetMonitors().Find(monitor => Native.GetMonitorId(monitor) == choice.Id);
        if (monitor == IntPtr.Zero || !Native.IsWindow(app.Window) || Native.IsHungAppWindow(app.Window))
            return;
        var editor = new SpotEditor(settings, app, choice, monitor);
        s_current = editor;
        editor.Closed += (_, _) =>
        {
            editor._timer.Stop();
            if (s_current == editor)
                s_current = null;
            done();
        };
        ((App)Application.Current).OpenWindow(app.Window, editor.FindStart());
        editor.Check();
        editor.Show();
        editor._timer.Start();
    }

    /// <summary>Its saved spot, where it is already, or the middle of the monitor.</summary>
    private Native.RECT FindStart()
    {
        Native.RECT work = Native.GetMonitorInfo(_monitor).Work;
        if (_settings.FindSpot(_app.App, _choice.Id) is AppSpot spot)
            return spot.On(work);
        if (_startMonitor == _monitor)
            return _startPlace;
        int width = Math.Min(_startPlace.Width, (int)(work.Width * LargestShare));
        int height = Math.Min(_startPlace.Height, (int)(work.Height * LargestShare));
        var place = new Native.RECT { Left = work.Left + (work.Width - width) / 2, Top = work.Top + (work.Height - height) / 2 };
        place.Right = place.Left + width;
        place.Bottom = place.Top + height;
        return place;
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        IntPtr hwnd = new WindowInteropHelper(this).Handle;
        long style = Native.GetWindowLongPtr(hwnd, Native.GWL_EXSTYLE).ToInt64();
        Native.SetWindowLongPtr(hwnd, Native.GWL_EXSTYLE, new IntPtr(style | Native.WS_EX_TOOLWINDOW | Native.WS_EX_NOACTIVATE));
    }

    private void MoveToMonitor()
    {
        IntPtr hwnd = new WindowInteropHelper(this).Handle;
        Native.RECT work = Native.GetMonitorInfo(_monitor).Work;
        Native.SetWindowPos(hwnd, Native.HWND_TOPMOST, work.Left, work.Top, 0, 0, Native.SWP_NOSIZE | Native.SWP_NOACTIVATE); // Takes on its scale.
        UpdateLayout();
        Native.GetWindowRect(hwnd, out Native.RECT size);
        Native.SetWindowPos(hwnd, Native.HWND_TOPMOST, work.Left + (work.Width - size.Width) / 2, work.Bottom - size.Height, 0, 0,
            Native.SWP_NOSIZE | Native.SWP_NOACTIVATE);
    }

    /// <summary>Only offers to save while the window is on the right monitor.</summary>
    private void Check()
    {
        if (!Native.IsWindow(_app.Window))
        {
            Close(); // The app was closed.
            return;
        }
        bool ready = !Native.IsIconic(_app.Window) && Native.GetHomeMonitor(_app.Window) == _monitor;
        SaveButton.IsEnabled = ready;
        Message.Text = ready ? $"Put {_app.Name} where you want it." : $"Bring {_app.Name} back to this monitor.";
    }

    private void OnSave(object sender, RoutedEventArgs e)
    {
        Check();
        if (!SaveButton.IsEnabled)
            return;
        if (WindowPlacer.Measure(_app.Window, _app.Name) is AppSpot spot)
        {
            _settings.RememberSpot(spot);
            if (_startMonitor != _monitor)
                WindowPlacer.Remember(_app.Window, _startMonitor, _startPlace, _startMaximized);
        }
        Close();
    }

    private void OnCancel(object sender, RoutedEventArgs e) => Undo();

    /// <summary>Puts the window back where it was.</summary>
    private void Undo()
    {
        var app = (App)Application.Current;
        if (Native.IsWindow(_app.Window) && !Native.IsHungAppWindow(_app.Window))
        {
            app.OpenWindow(_app.Window, _startPlace);
            if (_startMinimized)
                app.PutAway(_app.Window, _startMonitor, _startPlace, _startMaximized);
            else if (_startMaximized)
                Native.ShowWindowAsync(_app.Window, Native.SW_SHOWMAXIMIZED);
        }
        Close();
    }
}
