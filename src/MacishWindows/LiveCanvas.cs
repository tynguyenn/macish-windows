using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;

namespace MacishWindows;

/// <summary>
/// Draws live copies of other windows on one of ours. Windows' public way to do this can only draw
/// flat rectangles, so this asks for the copy as a DirectComposition visual, which can be tilted.
/// That function isn't documented. Where it's missing, copies are drawn flat the public way.
/// </summary>
internal sealed unsafe class LiveCanvas : IDisposable
{
    private const int OldestBuild = 22000; // Windows 11. The function works differently on older versions.

    private static IntPtr s_device;
    private static bool s_tried;

    private readonly IntPtr _host;
    private readonly List<LiveCopy> _copies = new();
    private IntPtr _target, _root;

    public LiveCanvas(IntPtr host)
    {
        _host = host;
        if (!CanTilt)
            return;
        IntPtr target;
        var createTarget = (delegate* unmanaged<IntPtr, IntPtr, int, IntPtr*, int>)Method(s_device, 24);
        if (createTarget(s_device, host, 1, &target) != 0)
            return;
        _target = target;
        _root = CreateObject(6);
        ((delegate* unmanaged<IntPtr, IntPtr, int>)Method(_target, 3))(_target, _root);
    }

    /// <summary>Whether copies can lean, instead of being drawn flat.</summary>
    public static bool CanTilt
    {
        get
        {
            if (!s_tried)
            {
                s_tried = true;
                Guid desktopDevice = new("5F4633FE-1E08-4CB8-8C75-CE24333F5602");
                if (Environment.OSVersion.Version.Build >= OldestBuild
                    && NativeLibrary.TryLoad("dwmapi.dll", out IntPtr library) && GetProcAddress(library, 147) != IntPtr.Zero
                    && DCompositionCreateDevice2(IntPtr.Zero, ref desktopDevice, out IntPtr device) == 0)
                    s_device = device;
            }
            return s_device != IntPtr.Zero;
        }
    }

    /// <summary>Adds a hidden copy. Returns null if the window can't be copied.</summary>
    public LiveCopy? Add(IntPtr source)
    {
        LiveCopy? copy = LiveCopy.Create(this, _host, _root == IntPtr.Zero ? IntPtr.Zero : s_device, source);
        if (copy is not null)
            _copies.Add(copy);
        return copy;
    }

    /// <summary>Shows every change made since the last time, all in the same frame.</summary>
    public void Commit()
    {
        if (_root != IntPtr.Zero)
            ((delegate* unmanaged<IntPtr, int>)Method(s_device, 3))(s_device);
    }

    public void Dispose()
    {
        foreach (LiveCopy copy in _copies.ToList())
            copy.Dispose();
        Commit();
        Release(ref _root);
        Release(ref _target);
    }

    internal void Remove(LiveCopy copy)
    {
        if (_copies.Remove(copy))
            Arrange();
    }

    /// <summary>Puts the visible copies in order, highest layer on top.</summary>
    internal void Arrange()
    {
        if (_root == IntPtr.Zero)
            return;
        ((delegate* unmanaged<IntPtr, int>)Method(_root, 18))(_root); // RemoveAllVisuals
        var add = (delegate* unmanaged<IntPtr, IntPtr, int, IntPtr, int>)Method(_root, 16);
        foreach (LiveCopy copy in _copies.Where(copy => copy.IsShown).OrderBy(copy => copy.Layer))
            add(_root, copy.Visual, 0, IntPtr.Zero); // 0 puts it in front of the others.
    }

    /// <summary>Calls one of the device's "create" methods that take no other input.</summary>
    internal static IntPtr CreateObject(int method)
    {
        IntPtr created;
        int result = ((delegate* unmanaged<IntPtr, IntPtr*, int>)Method(s_device, method))(s_device, &created);
        return result == 0 ? created : IntPtr.Zero;
    }

    /// <summary>A COM object's method by its position, counting the three that every object has.</summary>
    internal static void* Method(IntPtr instance, int index) => (*(void***)instance)[index];

    internal static void Release(ref IntPtr instance)
    {
        if (instance != IntPtr.Zero)
            Marshal.Release(instance);
        instance = IntPtr.Zero;
    }

    [DllImport("dcomp.dll")] private static extern int DCompositionCreateDevice2(IntPtr renderer, ref Guid type, out IntPtr device);
    [DllImport("kernel32.dll")] private static extern IntPtr GetProcAddress(IntPtr module, IntPtr ordinal);
}

/// <summary>One live copy of a window. Changes show up at the next <see cref="LiveCanvas.Commit"/>.</summary>
internal sealed unsafe class LiveCopy : IDisposable
{
    private const uint Tiltable = 0x4000000;

    private readonly LiveCanvas _canvas;
    private IntPtr _thumbnail, _visual, _matrix;
    private Native.SIZE _source, _size;

    private LiveCopy(LiveCanvas canvas) => _canvas = canvas;

    public bool IsShown { get; private set; }

    public int Layer { get; private set; }

    internal IntPtr Visual => _visual;

    /// <summary>The window's size without its invisible border, or zero if it's gone.</summary>
    public Native.SIZE SourceSize =>
        Native.DwmQueryThumbnailSourceSize(_thumbnail, out Native.SIZE size) == 0 ? size : default;

    internal static LiveCopy? Create(LiveCanvas canvas, IntPtr host, IntPtr device, IntPtr source)
    {
        var copy = new LiveCopy(canvas);
        if (device == IntPtr.Zero)
            return Native.DwmRegisterThumbnail(host, source, out copy._thumbnail) == 0 ? copy : null;

        // The size isn't known until there's a copy, so start with any and correct it when it's placed.
        var properties = new Native.THUMBNAIL_PROPERTIES
        {
            Flags = Native.DWM_TNP_RECTDESTINATION | Native.DWM_TNP_VISIBLE | Tiltable,
            Destination = new Native.RECT { Right = 1, Bottom = 1 },
            Visible = true,
        };
        if (DwmpCreateSharedThumbnailVisual(host, source, 2, ref properties, device, out copy._visual, out copy._thumbnail) != 0)
            return null;
        copy._matrix = LiveCanvas.CreateObject(19);
        ((delegate* unmanaged<IntPtr, IntPtr, int>)LiveCanvas.Method(copy._visual, 10))(copy._visual, copy._matrix); // SetEffect
        return copy;
    }

    /// <param name="size">How many pixels to draw it with. Changing this isn't in step with the rest, so keep it steady while moving.</param>
    /// <param name="layer">Higher ones are drawn on top.</param>
    public void Show(Quad place, Native.SIZE size, int layer)
    {
        if (_visual == IntPtr.Zero)
        {
            SetProperties(Native.DWM_TNP_RECTDESTINATION | Native.DWM_TNP_VISIBLE, place.Bounds, default);
            IsShown = true;
            return;
        }

        Native.SIZE source = SourceSize;
        if (!size.Equals(_size) || !source.Equals(_source))
        {
            _size = size;
            _source = source;
            SetProperties(Native.DWM_TNP_RECTDESTINATION | Native.DWM_TNP_RECTSOURCE | Native.DWM_TNP_VISIBLE | Tiltable,
                new Native.RECT { Right = size.Width, Bottom = size.Height }, new Native.RECT { Right = source.Width, Bottom = source.Height });
        }
        Span<float> matrix = stackalloc float[16];
        FillMatrix(matrix, size.Width, size.Height, place);
        fixed (float* values = matrix)
            ((delegate* unmanaged<IntPtr, float*, int>)LiveCanvas.Method(_matrix, 3))(_matrix, values);

        if (IsShown && layer == Layer)
            return;
        IsShown = true;
        Layer = layer;
        _canvas.Arrange();
    }

    public void Hide()
    {
        if (!IsShown)
            return;
        IsShown = false;
        if (_visual == IntPtr.Zero)
            SetProperties(Native.DWM_TNP_VISIBLE, default, default, visible: false);
        else
            _canvas.Arrange();
    }

    public void Dispose()
    {
        IsShown = false;
        _canvas.Remove(this);
        if (_thumbnail != IntPtr.Zero)
            Native.DwmUnregisterThumbnail(_thumbnail);
        _thumbnail = IntPtr.Zero;
        LiveCanvas.Release(ref _matrix);
        LiveCanvas.Release(ref _visual);
    }

    private void SetProperties(uint flags, Native.RECT destination, Native.RECT source, bool visible = true)
    {
        var properties = new Native.THUMBNAIL_PROPERTIES { Flags = flags, Destination = destination, Source = source, Visible = visible };
        Native.DwmUpdateThumbnailProperties(_thumbnail, ref properties);
    }

    /// <summary>The perspective that maps a flat rectangle onto four corners, as rows of a 4 x 4 matrix.</summary>
    private static void FillMatrix(Span<float> m, double width, double height, Quad q)
    {
        double sumX = q.TopLeft.X - q.TopRight.X + q.BottomRight.X - q.BottomLeft.X;
        double sumY = q.TopLeft.Y - q.TopRight.Y + q.BottomRight.Y - q.BottomLeft.Y;
        double rightX = q.TopRight.X - q.BottomRight.X, rightY = q.TopRight.Y - q.BottomRight.Y;
        double bottomX = q.BottomLeft.X - q.BottomRight.X, bottomY = q.BottomLeft.Y - q.BottomRight.Y;
        double divisor = rightX * bottomY - bottomX * rightY;
        if (Math.Abs(divisor) < 1e-6 || width <= 0 || height <= 0)
            return; // Nothing to see at this size.
        double g = (sumX * bottomY - bottomX * sumY) / divisor, h = (rightX * sumY - sumX * rightY) / divisor;

        m[0] = (float)((q.TopRight.X - q.TopLeft.X + g * q.TopRight.X) / width);
        m[1] = (float)((q.TopRight.Y - q.TopLeft.Y + g * q.TopRight.Y) / width);
        m[3] = (float)(g / width);
        m[4] = (float)((q.BottomLeft.X - q.TopLeft.X + h * q.BottomLeft.X) / height);
        m[5] = (float)((q.BottomLeft.Y - q.TopLeft.Y + h * q.BottomLeft.Y) / height);
        m[7] = (float)(h / height);
        m[10] = 1;
        m[12] = (float)q.TopLeft.X;
        m[13] = (float)q.TopLeft.Y;
        m[15] = 1;
    }

    [DllImport("dwmapi.dll", EntryPoint = "#147")]
    private static extern int DwmpCreateSharedThumbnailVisual(IntPtr host, IntPtr source, uint flags, ref Native.THUMBNAIL_PROPERTIES properties,
        IntPtr device, out IntPtr visual, out IntPtr thumbnail);
}
