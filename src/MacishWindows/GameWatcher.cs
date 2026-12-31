using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows.Threading;

namespace MacishWindows;

/// <summary>
/// Knows which windows are games that take over the whole screen, and keeps a picture of each. Windows has
/// none for them once they're minimized. These games also leave full screen when anything is drawn over them.
/// </summary>
internal sealed class GameWatcher : IDisposable
{
    private const int FirstPictureMilliseconds = 8000; // In case the game is left in a way we don't notice.
    private const int WindowedMilliseconds = 5000;     // Games need a while to get back to full screen.
    private const int PictureWidth = 960;

    /// <summary>The games that are open, and their pictures once there are any.</summary>
    private static readonly Dictionary<IntPtr, StillPicture?> Games = new();

    private readonly DispatcherTimer _look = new() { Interval = TimeSpan.FromMilliseconds(200) };
    private readonly DispatcherTimer _keys = new(DispatcherPriority.Send) { Interval = TimeSpan.FromMilliseconds(15) };
    private IntPtr _playing;
    private long _playingSince, _windowedSince; // Compared with Environment.TickCount64.
    private bool _wasLeaving, _taking;

    public GameWatcher()
    {
        _look.Tick += (_, _) => Look();
        _keys.Tick += (_, _) => WatchKeys();
        _look.Start();
    }

    public static bool IsGame(IntPtr hwnd) => Games.ContainsKey(hwnd);

    /// <summary>What to copy to show a window: the picture we took if it's a game, and otherwise the window itself.</summary>
    public static IntPtr FindSource(IntPtr hwnd) => Games.GetValueOrDefault(hwnd)?.Handle ?? hwnd;

    public void Dispose()
    {
        _look.Stop();
        _keys.Stop();
        foreach (StillPicture? picture in Games.Values)
            picture?.Dispose();
        Games.Clear();
    }

    private void Look()
    {
        foreach (IntPtr closed in Games.Keys.Where(hwnd => !Native.IsWindow(hwnd)).ToList())
            Forget(closed);

        long now = Environment.TickCount64;
        IntPtr foreground = Native.GetForegroundWindow();
        if (Native.IsGameFullscreen() && WindowTracker.IsAppWindow(foreground))
        {
            Games.TryAdd(foreground, null);
            if (_playing != foreground)
            {
                _playing = foreground;
                _playingSince = now;
            }
            if (Games[foreground] is null && now - _playingSince > FirstPictureMilliseconds)
                TakePicture();
            _windowedSince = 0;
            _keys.Start();
            return;
        }

        _playing = IntPtr.Zero;
        _keys.Stop();
        if (!IsGame(foreground) || Native.IsIconic(foreground))
            _windowedSince = 0;
        else if (_windowedSince == 0)
            _windowedSince = now;
        else if (now - _windowedSince > WindowedMilliseconds)
            Forget(foreground); // It was switched to a window, which can be treated like any other.
    }

    /// <summary>
    /// Takes the picture when Alt or the Windows key goes down, right before the game is left. Taking one every
    /// so often would be simpler, but could make the game stutter.
    /// </summary>
    private void WatchKeys()
    {
        bool leaving = Native.IsKeyDown(Native.VK_MENU) || Native.IsKeyDown(Native.VK_LWIN) || Native.IsKeyDown(Native.VK_RWIN);
        if (leaving && !_wasLeaving)
            TakePicture();
        _wasLeaving = leaving;
    }

    private async void TakePicture()
    {
        IntPtr game = _playing;
        if (_taking || game == IntPtr.Zero)
            return;
        _taking = true;
        using Bitmap? picture = await Task.Run(() => Capture(game));
        _taking = false;
        if (picture is null || !Games.TryGetValue(game, out StillPicture? before))
            return;
        Games[game] = StillPicture.PutOutOfSight(picture);
        LivePreview.Renew(game);
        before?.Dispose();
    }

    /// <summary>Returns null if the game is no longer what's on screen.</summary>
    private static Bitmap? Capture(IntPtr game)
    {
        Native.RECT area = Native.GetMonitorInfo(Native.GetHomeMonitor(game)).Monitor;
        if (area.Width <= 0 || area.Height <= 0)
            return null;
        try
        {
            using var full = new Bitmap(area.Width, area.Height, PixelFormat.Format32bppRgb);
            using (Graphics graphics = Graphics.FromImage(full))
                graphics.CopyFromScreen(area.Left, area.Top, 0, 0, full.Size);
            if (Native.GetForegroundWindow() != game || Native.IsIconic(game) || IsBlack(full))
                return null;

            var small = new Bitmap(PictureWidth, Math.Max(1, PictureWidth * area.Height / area.Width), PixelFormat.Format32bppRgb);
            using (Graphics graphics = Graphics.FromImage(small))
            {
                graphics.InterpolationMode = InterpolationMode.HighQualityBilinear;
                graphics.DrawImage(full, 0, 0, small.Width, small.Height);
            }
            return small;
        }
        catch (Exception e) when (e is Win32Exception or ArgumentException or ExternalException)
        {
            return null; // The screen can't be read, such as while it's locked.
        }
    }

    /// <summary>Some games can't be captured. The app's icon is better than a black card.</summary>
    private static bool IsBlack(Bitmap picture)
    {
        const int points = 24;
        for (int x = 0; x < points; x++)
        {
            for (int y = 0; y < points; y++)
            {
                Color color = picture.GetPixel(x * picture.Width / points, y * picture.Height / points);
                if (color.R + color.G + color.B > 24)
                    return false;
            }
        }
        return true;
    }

    private static void Forget(IntPtr hwnd)
    {
        if (!Games.Remove(hwnd, out StillPicture? picture))
            return;
        LivePreview.Renew(hwnd);
        picture?.Dispose();
    }
}
