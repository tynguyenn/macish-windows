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
        menu.Items.Add("Quit macish-windows", null, (_, _) => Shutdown());
        _tray = new Forms.NotifyIcon
        {
            Icon = System.Drawing.SystemIcons.Application,
            Text = "macish-windows",
            ContextMenuStrip = menu,
            Visible = true,
        };
        _tray.MouseClick += (_, args) =>
        {
            if (args.Button == Forms.MouseButtons.Left)
                OpenSettings();
        };

        _drags = new WindowDragWatcher();
        UpdateSidebars();
        SystemEvents.DisplaySettingsChanged += OnDisplaysChanged;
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
            _sidebars[added] = new SidebarWindow(_settings, _drags!, added);
            _sidebars[added].Show();
        }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        SystemEvents.DisplaySettingsChanged -= OnDisplaysChanged;
        foreach (SidebarWindow sidebar in _sidebars.Values)
            sidebar.Close(); // Brings back the windows it put away.
        _drags?.Dispose();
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
