using System;
using System.Runtime.InteropServices;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace MacishWindows;

/// <summary>
/// Name and icon of apps like Settings and Calculator. Their windows all belong to one
/// Windows program, so looking at the program itself gives the wrong ones.
/// </summary>
internal static class StoreApp
{
    private const string Host = "ApplicationFrameHost.exe";
    private const int IconSize = 256;

    public static bool IsHost(string? path) => path?.EndsWith(Host, StringComparison.OrdinalIgnoreCase) == true;

    /// <summary>Returns nulls if Windows doesn't know which app the window is from.</summary>
    public static (string? Name, ImageSource? Icon) Find(IntPtr hwnd)
    {
        try
        {
            if (GetAppId(hwnd) is not string id)
                return default;
            Guid wanted = typeof(IShellItem).GUID;
            if (SHCreateItemFromParsingName(@"shell:AppsFolder\" + id, IntPtr.Zero, ref wanted, out object item) != 0)
                return default;
            string? name = ((IShellItem)item).GetDisplayName(0, out string found) == 0 ? found : null;
            return (name, LoadIcon((IShellItemImageFactory)item));
        }
        catch (Exception e) when (e is COMException or InvalidCastException)
        {
            return default; // Only affects looks.
        }
    }

    private static string? GetAppId(IntPtr hwnd)
    {
        Guid wanted = typeof(IPropertyStore).GUID;
        if (SHGetPropertyStoreForWindow(hwnd, ref wanted, out IPropertyStore store) != 0)
            return null;
        var key = new PropertyKey { Format = new Guid("9F4C2855-9F79-4B39-A8D0-E1D42DE1D5F3"), Id = 5 }; // The app's ID.
        if (store.GetValue(ref key, out PropVariant value) != 0)
            return null;
        const ushort text = 31;
        string? id = value.Type == text ? Marshal.PtrToStringUni(value.Pointer) : null;
        PropVariantClear(ref value);
        return id;
    }

    private static ImageSource? LoadIcon(IShellItemImageFactory item)
    {
        const int iconOnly = 4;
        if (item.GetImage(new Native.SIZE { Width = IconSize, Height = IconSize }, iconOnly, out IntPtr bitmap) != 0)
            return null;
        IntPtr screen = GetDC(IntPtr.Zero);
        try
        {
            // Read the pixels ourselves, because WPF's own conversion loses the see-through parts.
            var header = new BitmapHeader { Size = Marshal.SizeOf<BitmapHeader>(), Width = IconSize, Height = -IconSize, Planes = 1, BitCount = 32 };
            var pixels = new byte[IconSize * IconSize * 4];
            if (GetDIBits(screen, bitmap, 0, IconSize, pixels, ref header, 0) != IconSize)
                return null;
            var image = BitmapSource.Create(IconSize, IconSize, 96, 96, PixelFormats.Pbgra32, null, pixels, IconSize * 4);
            image.Freeze();
            return image;
        }
        finally
        {
            ReleaseDC(IntPtr.Zero, screen);
            DeleteObject(bitmap);
        }
    }

    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    private struct PropertyKey
    {
        public Guid Format;
        public uint Id;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PropVariant
    {
        public ushort Type;
        private readonly ushort _reserved1, _reserved2, _reserved3;
        public IntPtr Pointer;
        private readonly IntPtr _rest;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BitmapHeader
    {
        public int Size, Width, Height;
        public short Planes, BitCount;
        public int Compression, ImageSize, XPerMeter, YPerMeter, ColorsUsed, ColorsImportant;
    }

    [ComImport, Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IPropertyStore
    {
        [PreserveSig] int GetCount(out uint count);
        [PreserveSig] int GetAt(uint index, out PropertyKey key);
        [PreserveSig] int GetValue(ref PropertyKey key, out PropVariant value);
    }

    [ComImport, Guid("43826D1E-E718-42EE-BC55-A1E261C37BFE"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellItem
    {
        [PreserveSig] int BindToHandler(IntPtr context, ref Guid handler, ref Guid wanted, out IntPtr result);
        [PreserveSig] int GetParent(out IShellItem parent);
        [PreserveSig] int GetDisplayName(uint kind, [MarshalAs(UnmanagedType.LPWStr)] out string name);
    }

    [ComImport, Guid("BCC18B79-BA16-442F-80C4-8A59C30C463B"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellItemImageFactory
    {
        [PreserveSig] int GetImage(Native.SIZE size, int flags, out IntPtr bitmap);
    }

    [DllImport("shell32.dll")] private static extern int SHGetPropertyStoreForWindow(IntPtr hwnd, ref Guid wanted, out IPropertyStore store);
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHCreateItemFromParsingName(string path, IntPtr context, ref Guid wanted, [MarshalAs(UnmanagedType.Interface)] out object item);
    [DllImport("ole32.dll")] private static extern int PropVariantClear(ref PropVariant value);
    [DllImport("user32.dll")] private static extern IntPtr GetDC(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern int ReleaseDC(IntPtr hwnd, IntPtr dc);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr handle);
    [DllImport("gdi32.dll")]
    private static extern int GetDIBits(IntPtr dc, IntPtr bitmap, uint start, uint lines, byte[] pixels, ref BitmapHeader header, uint usage);
}
