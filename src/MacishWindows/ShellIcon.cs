using System;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace MacishWindows;

/// <summary>Icons the way File Explorer shows them, but without the arrow on shortcuts.</summary>
internal static class ShellIcon
{
    private const int Large = 256, Small = 48;

    private static readonly Lazy<Dispatcher> Worker = new(StartWorker);

    /// <summary>The icon of a file, shortcut or folder.</summary>
    public static Task<ImageSource?> LoadAsync(string path) => Worker.Value.InvokeAsync(() => Load(path)).Task;

    /// <summary>Web shortcuts, which most games use, only have their icons on this kind of thread.</summary>
    private static Dispatcher StartWorker()
    {
        var started = new TaskCompletionSource<Dispatcher>();
        var thread = new Thread(() =>
        {
            started.SetResult(Dispatcher.CurrentDispatcher);
            Dispatcher.Run();
        }) { IsBackground = true, Name = "Icons" };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return started.Task.Result;
    }

    private static ImageSource? Load(string path)
    {
        try
        {
            if (LoadWebShortcut(path) is ImageSource icon)
                return icon;
            Guid wanted = typeof(IShellItemImageFactory).GUID;
            return StoreApp.SHCreateItemFromParsingName(path, IntPtr.Zero, ref wanted, out object item) == 0 ? Load(item) : null;
        }
        catch (Exception e) when (e is COMException or InvalidCastException)
        {
            return null; // Only affects looks.
        }
    }

    /// <summary>
    /// Games from Steam say which icon file they use. Windows sometimes remembers a globe from before that file was there.
    /// </summary>
    private static ImageSource? LoadWebShortcut(string path)
    {
        const string setting = "IconFile=";
        if (!path.EndsWith(".url", StringComparison.OrdinalIgnoreCase))
            return null;
        try
        {
            string? file = File.ReadLines(path).FirstOrDefault(line => line.StartsWith(setting, StringComparison.OrdinalIgnoreCase))?[setting.Length..];
            if (file is null || !file.EndsWith(".ico", StringComparison.OrdinalIgnoreCase) || !File.Exists(file))
                return null;
            using var icon = new System.Drawing.Icon(file, Large, Large); // Or the closest it has.
            var image = Imaging.CreateBitmapSourceFromHIcon(icon.Handle, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
            image.Freeze();
            return image;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or Win32Exception)
        {
            return null; // Windows may still have one.
        }
    }

    /// <param name="shellItem">What Windows calls an IShellItem.</param>
    public static ImageSource? Load(object shellItem)
    {
        var item = (IShellItemImageFactory)shellItem;
        byte[]? pixels = Read(item, Large);
        int size = Large;
        if (pixels is null || IsTiny(pixels))
            (pixels, size) = (Read(item, Small), Small);
        if (pixels is null)
            return null;
        var image = BitmapSource.Create(size, size, 96, 96, PixelFormats.Pbgra32, null, pixels, size * 4);
        image.Freeze();
        return image;
    }

    /// <summary>Windows doesn't enlarge small icons, but puts them in the middle of a frame.</summary>
    private static bool IsTiny(byte[] pixels)
    {
        const int near = Large * 5 / 16, far = Large - near;
        for (int i = near; i <= far; i++)
        {
            if (IsDrawn(i, near) || IsDrawn(i, far) || IsDrawn(near, i) || IsDrawn(far, i))
                return false;
        }
        return true;

        bool IsDrawn(int x, int y) => pixels[(y * Large + x) * 4 + 3] != 0;
    }

    private static byte[]? Read(IShellItemImageFactory item, int size)
    {
        const int iconOnly = 4;
        if (item.GetImage(new Native.SIZE { Width = size, Height = size }, iconOnly, out IntPtr bitmap) != 0)
            return null;
        IntPtr screen = GetDC(IntPtr.Zero);
        try
        {
            // Read the pixels ourselves, because WPF's own conversion loses the see-through parts.
            var header = new BitmapHeader { Size = Marshal.SizeOf<BitmapHeader>(), Width = size, Height = -size, Planes = 1, BitCount = 32 };
            var pixels = new byte[size * size * 4];
            return GetDIBits(screen, bitmap, 0, (uint)size, pixels, ref header, 0) == size ? pixels : null;
        }
        finally
        {
            ReleaseDC(IntPtr.Zero, screen);
            DeleteObject(bitmap);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BitmapHeader
    {
        public int Size, Width, Height;
        public short Planes, BitCount;
        public int Compression, ImageSize, XPerMeter, YPerMeter, ColorsUsed, ColorsImportant;
    }

    [ComImport, Guid("BCC18B79-BA16-442F-80C4-8A59C30C463B"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellItemImageFactory
    {
        [PreserveSig] int GetImage(Native.SIZE size, int flags, out IntPtr bitmap);
    }

    [DllImport("user32.dll")] private static extern IntPtr GetDC(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern int ReleaseDC(IntPtr hwnd, IntPtr dc);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr handle);
    [DllImport("gdi32.dll")]
    private static extern int GetDIBits(IntPtr dc, IntPtr bitmap, uint start, uint lines, byte[] pixels, ref BitmapHeader header, uint usage);
}
