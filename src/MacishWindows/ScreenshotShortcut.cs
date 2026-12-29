using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows.Interop;
using System.Windows.Threading;

namespace MacishWindows;

/// <summary>Alt+Shift+4 starts Windows' own screenshot tool, because the Mac shortcut is Command+Shift+4.</summary>
internal sealed class ScreenshotShortcut : IDisposable
{
    private const uint Alt = 0x1, Shift = 0x4, NoRepeat = 0x4000;
    private const uint Modifiers = Alt | Shift | NoRepeat;
    private const uint Key = '4';
    private const int HotkeyMessage = 0x0312, Id = 1;
    private const string Tool = "ms-screenclip:";
    private static readonly IntPtr MessageOnly = new(-3);

    private readonly HwndSource _window;
    // Another program may have the shortcut, and give it up later.
    private readonly DispatcherTimer _retry = new() { Interval = TimeSpan.FromSeconds(5) };

    public ScreenshotShortcut()
    {
        _window = new HwndSource(new HwndSourceParameters("macish-windows shortcut") { ParentWindow = MessageOnly, WindowStyle = 0 });
        _window.AddHook(OnMessage);
        _retry.Tick += (_, _) => Register();
        _retry.Start();
        Register();
    }

    public void Dispose()
    {
        _retry.Stop();
        UnregisterHotKey(_window.Handle, Id);
        _window.Dispose();
    }

    private void Register()
    {
        if (RegisterHotKey(_window.Handle, Id, Modifiers, Key))
            _retry.Stop();
    }

    private static IntPtr OnMessage(IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (message != HotkeyMessage)
            return IntPtr.Zero;
        handled = true;
        try
        {
            Process.Start(new ProcessStartInfo(Tool) { UseShellExecute = true })?.Dispose();
        }
        catch (Win32Exception)
        {
            // The screenshot tool was removed.
        }
        return IntPtr.Zero;
    }

    [DllImport("user32.dll")] private static extern bool RegisterHotKey(IntPtr hwnd, int id, uint modifiers, uint key);
    [DllImport("user32.dll")] private static extern bool UnregisterHotKey(IntPtr hwnd, int id);
}
