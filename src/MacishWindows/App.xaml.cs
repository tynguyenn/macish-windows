using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Windows;
using Microsoft.Win32;
using Forms = System.Windows.Forms;

namespace MacishWindows;

public partial class App : Application
{
    private EventWaitHandle? _openSettingsSignal;
    private Forms.NotifyIcon? _tray;
    private AppSettings _settings = null!;
    private SettingsWindow? _settingsWindow;
    private WindowDragWatcher? _drags;
    private WallpaperClickWatcher? _wallpaper;
    private GameWatcher? _games;
    private ScreenshotWatcher? _screenshots;
    private ScreenshotShortcut? _shortcut;
    private SoundWidget? _sound;
    private ShelfWindow? _shelf;
    private bool _closedGlass; // By the mouse button that was just pressed.
    private readonly Dictionary<IntPtr, SidebarWindow> _sidebars = new(); // One per monitor.

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        // Opening the app while it's already running shows Settings in the running copy.
        _openSettingsSignal = new EventWaitHandle(false, EventResetMode.AutoReset, "MacishWindows.OpenSettings", out bool isFirst);
        if (!isFirst)
        {
            Native.AllowSetForegroundWindow(Native.ASFW_ANY); // Lets the running copy come to the front.
            _openSettingsSignal.Set();
            Shutdown();
            return;
        }
        ThreadPool.RegisterWaitForSingleObject(
            _openSettingsSignal, (_, _) => Dispatcher.BeginInvoke(OpenSettings), null, Timeout.Infinite, executeOnlyOnce: false);

        _settings = AppSettings.Load();

        var menu = new Forms.ContextMenuStrip();
        menu.Items.Add("Settings...", null, (_, _) => OpenSettings());
        menu.Items.Add(new Forms.ToolStripSeparator());
        menu.Items.Add("Quit Macish Windows", null, (_, _) => Shutdown());
        _tray = new Forms.NotifyIcon
        {
            Icon = LoadIcon(Forms.SystemInformation.SmallIconSize),
            Text = "Macish Windows",
            ContextMenuStrip = menu,
            Visible = true,
        };
        _tray.MouseClick += (_, args) =>
        {
            if (args.Button == Forms.MouseButtons.Left)
                OpenSettings();
        };

        _drags = new WindowDragWatcher();
        _ = new WindowPlacer(_settings, _drags);
        _games = new GameWatcher();
        UpdateSidebars();
        SystemEvents.DisplaySettingsChanged += OnDisplaysChanged;
        _settings.PropertyChanged += (_, change) =>
        {
            UpdateWatchers();
            if (change.PropertyName == nameof(AppSettings.SoundHidden) && _settings.SoundHidden && _settings.SoundHome is null)
                Dispatcher.BeginInvoke(ChooseSoundHome); // It needs a home to open from.
        };
        UpdateWatchers();
        foreach (Shelf shelf in _settings.Shelves)
            shelf.FindItems(); // Loads the icons, so they're ready when it opens.
    }

    private static System.Drawing.Icon LoadIcon(System.Drawing.Size size)
    {
        using System.IO.Stream file = GetResourceStream(new Uri("pack://application:,,,/app.ico")).Stream;
        return new System.Drawing.Icon(file, size);
    }

    private void OnDisplaysChanged(object? sender, EventArgs e) => Dispatcher.BeginInvoke(UpdateSidebars);

    /// <summary>Adds and removes sidebars as monitors come and go. Others keep their groups.</summary>
    private void UpdateSidebars()
    {
        List<IntPtr> monitors = Native.GetMonitors();
        foreach (IntPtr gone in _sidebars.Keys.Except(monitors).ToList())
        {
            _sidebars[gone].Close();
            _sidebars.Remove(gone);
        }
        foreach (IntPtr added in monitors.Except(_sidebars.Keys).ToList())
        {
            _sidebars[added] = new SidebarWindow(_settings, _settings.ForMonitor(Native.GetMonitorId(added)), _drags!, added);
            _sidebars[added].Show();
        }
        _settingsWindow?.UpdateMonitors();
        _sound?.GoHome();
    }

    private void UpdateWatchers()
    {
        UpdateWallpaperWatcher();
        if (_settings.SoundControl != _sound is not null)
        {
            _sound?.Close();
            _sound = _settings.SoundControl ? new SoundWidget(_settings) : null;
            _sound?.Show();
        }
        if (_settings.ShowScreenshots != _screenshots is not null)
        {
            _screenshots?.Dispose();
            _screenshots = _settings.ShowScreenshots ? new ScreenshotWatcher() : null;
        }
        if (_settings.ScreenshotShortcut != _shortcut is not null)
        {
            _shortcut?.Dispose();
            _shortcut = _settings.ScreenshotShortcut ? new ScreenshotShortcut() : null;
        }
    }

    /// <summary>Only watches the mouse while a setting needs it.</summary>
    private void UpdateWallpaperWatcher()
    {
        bool needed = _settings.ClickWallpaper || (_settings.SoundControl && _settings.OpensSoundFromHome) || _settings.Shelves.Count > 0;
        if (needed == _wallpaper is not null)
            return;
        _wallpaper?.Dispose();
        _wallpaper = null;
        if (!needed)
            return;
        _wallpaper = new WallpaperClickWatcher();
        _wallpaper.Pressed += OnPressed;
        _wallpaper.Clicked += OnWallpaperClicked;
    }

    private void OnPressed(Native.POINT point)
    {
        bool sound = _sound is not null && _sound.CloseFrom(point), shelf = _shelf is not null && _shelf.CloseFrom(point);
        _closedGlass = sound || shelf;
    }

    private void OnWallpaperClicked(Native.POINT point)
    {
        if (_closedGlass)
            return; // That's all this click was for.
        if (_sound is not null && _sound.IsHome(point))
            _sound.Open();
        else if (_settings.Shelves.Find(shelf => shelf.Home.Find() is Native.RECT home && home.Contains(point)) is Shelf shelf)
            OpenShelf(shelf);
        else if (_settings.ClickWallpaper
            && _sidebars.TryGetValue(Native.MonitorFromPoint(point, Native.MONITOR_DEFAULTTONEAREST), out SidebarWindow? sidebar))
            ToggleDesktop(sidebar);
    }

    /// <summary>Lets the user pick the part of the wallpaper that opens the sound control.</summary>
    internal void ChooseSoundHome()
    {
        var picker = new HomePicker("the sound control");
        picker.Picked += box =>
        {
            _settings.SoundOpenPlace = null;
            _settings.SoundHome = WallpaperHome.From(box);
            _settings.SoundHidden = true;
            _sound?.Open(); // To show where it will be.
        };
        picker.Closed += (_, _) =>
        {
            if (_settings.SoundHome is null)
                _settings.SoundHidden = false;
        };
        picker.Show();
        picker.Activate();
    }

    /// <summary>Lets the user pick the part of the wallpaper that opens a folder of apps.</summary>
    internal void ChooseShelfHome(string folder)
    {
        var picker = new HomePicker(Shelf.NameOf(folder));
        picker.Picked += box =>
        {
            _settings.PutShelf(folder, WallpaperHome.From(box));
            OpenShelf(_settings.Shelves.Find(shelf => shelf.Folder == folder)!); // To show where it will be.
        };
        picker.Show();
        picker.Activate();
    }

    private void OpenShelf(Shelf shelf)
    {
        if (shelf.Home.Find() is not Native.RECT home)
            return;
        _shelf?.Close();
        var opened = _shelf = new ShelfWindow(_settings, shelf, home);
        opened.Closed += (_, _) =>
        {
            if (_shelf == opened)
                _shelf = null;
        };
        opened.Show();
    }

    /// <summary>Opens a window at a place on screen, taking it out of its sidebar if it's in one.</summary>
    internal void OpenWindow(IntPtr hwnd, Native.RECT place)
    {
        IntPtr monitor = Native.MonitorFromRect(ref place, Native.MONITOR_DEFAULTTONEAREST);
        foreach (SidebarWindow sidebar in _sidebars.Values)
            sidebar.TakeOut(hwnd, monitor);
        Native.OpenAt(hwnd, place);
        Native.SetForegroundWindow(hwnd);
    }

    /// <summary>Puts a window back in the sidebar of the monitor it came from.</summary>
    internal void PutAway(IntPtr hwnd, IntPtr monitor, Native.RECT place, bool maximized)
    {
        if (_sidebars.TryGetValue(monitor, out SidebarWindow? sidebar))
            sidebar.PutAway(hwnd, place, maximized);
    }

    internal void ToggleDesktop(SidebarWindow clicked)
    {
        bool show = !clicked.IsDesktopShown;
        if (_settings.ClickWallpaperAllMonitors)
        {
            foreach (SidebarWindow other in _sidebars.Values.Where(other => other != clicked))
                other.SetDesktopShown(show);
        }
        clicked.SetDesktopShown(show); // Last, so its window ends up with the focus.
    }

    protected override void OnExit(ExitEventArgs e)
    {
        SystemEvents.DisplaySettingsChanged -= OnDisplaysChanged;
        foreach (SidebarWindow sidebar in _sidebars.Values)
            sidebar.Close(); // Brings back the windows it put away.
        _games?.Dispose();
        _drags?.Dispose();
        _wallpaper?.Dispose();
        _screenshots?.Dispose();
        _shortcut?.Dispose();
        _sound?.Close();
        _shelf?.Close();
        _tray?.Dispose();
        base.OnExit(e);
    }

    private void OpenSettings()
    {
        if (_settingsWindow is null)
        {
            _settingsWindow = new SettingsWindow(_settings);
            _settingsWindow.Closed += (_, _) => _settingsWindow = null;
            _settingsWindow.Show();
        }
        if (_settingsWindow.WindowState == WindowState.Minimized)
            _settingsWindow.WindowState = WindowState.Normal;
        _settingsWindow.Activate();
    }
}
