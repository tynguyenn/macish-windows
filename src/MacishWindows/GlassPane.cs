using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using Forms = System.Windows.Forms;

namespace MacishWindows;

/// <summary>
/// A piece of glass lying on the desktop. It draws a live copy of the desktop, moving wallpapers included,
/// and either bends it at the edges like a lens or blurs it. It only ever shows the desktop, so it has to
/// stay below other windows, or be a popup. Goes behind the window with the controls.
/// </summary>
internal sealed unsafe class GlassPane : Forms.NativeWindow, IDisposable
{
    private const int WM_NCHITTEST = 0x84, HTTRANSPARENT = -1;
    private const uint AsVisual = 0x4000000;
    private const int WS_POPUP = unchecked((int)0x80000000);
    private const int WS_EX_NOREDIRECTIONBITMAP = 0x200000;

    private const int Rings = 6;         // The edge bends in this many steps.
    private const float RingWidth = 2.6f;
    private const float Bend = 30;       // How far the image moves at the very edge, in pixels.
    private const float GlassBlur = 2, FrostBlur = 22; // The glass has a little too, which hides the steps.

    private readonly IntPtr _desktop;
    private readonly List<IntPtr> _objects = new();
    private readonly List<IntPtr> _thumbnails = new();
    private IntPtr _device, _target;
    private readonly List<(IntPtr Holder, IntPtr Thumbnail, float ScaleX, float ScaleY)> _copies = new();
    private Native.RECT _place, _desktopPlace;
    private float _radius;
    private GlassLook? _look;
    private IntPtr _fade;
    private float _opacity = 1;

    private GlassPane(IntPtr desktop, IntPtr device)
    {
        _desktop = desktop;
        _device = device;
        CreateHandle(new Forms.CreateParams
        {
            Caption = "macish-windows glass",
            Style = WS_POPUP,
            ExStyle = (int)(Native.WS_EX_TOOLWINDOW | Native.WS_EX_NOACTIVATE | Native.WS_EX_TRANSPARENT) | WS_EX_NOREDIRECTIONBITMAP,
        });
        IntPtr target;
        ((delegate* unmanaged<IntPtr, IntPtr, int, IntPtr*, int>)LiveCanvas.Method(device, 24))(device, Handle, 1, &target);
        _target = target;
    }

    /// <summary>Returns null where this can't be drawn, such as on Windows 10.</summary>
    public static GlassPane? TryCreate()
    {
        IntPtr desktop = Native.GetShellWindow();
        if (desktop == IntPtr.Zero || !LiveCanvas.CanTilt)
            return null;
        Guid desktopDevice = new("5F4633FE-1E08-4CB8-8C75-CE24333F5602");
        if (DCompositionCreateDevice3(IntPtr.Zero, ref desktopDevice, out IntPtr device) != 0)
            return null;
        var pane = new GlassPane(desktop, device);
        if (pane._target != IntPtr.Zero)
            return pane;
        pane.Dispose();
        return null;
    }

    /// <summary>Whether the desktop it copies is still there. It isn't after Explorer restarts.</summary>
    public bool IsAlive => Native.IsWindow(_desktop);

    /// <param name="behind">The window to stay right behind.</param>
    /// <param name="radius">Of the corners, in pixels.</param>
    /// <param name="look">Null for a plain copy of the desktop.</param>
    public void Place(IntPtr behind, Native.RECT place, float radius, GlassLook? look)
    {
        Native.GetWindowRect(_desktop, out Native.RECT desktop);
        bool sameShape = place.Width == _place.Width && place.Height == _place.Height && radius == _radius && look == _look
            && desktop.Width == _desktopPlace.Width && desktop.Height == _desktopPlace.Height;
        bool moved = !place.Equals(_place) || !desktop.Equals(_desktopPlace);
        _place = place;
        _desktopPlace = desktop;
        _radius = radius;
        _look = look;
        if (!sameShape)
            Draw();
        else if (moved)
            LineUp();
        Native.SetWindowPos(Handle, behind, place.Left, place.Top, place.Width, place.Height, Native.SWP_NOACTIVATE | Native.SWP_SHOWWINDOW);
    }

    /// <param name="opacity">From 0 to 1.</param>
    public void SetOpacity(double opacity)
    {
        _opacity = (float)opacity;
        ApplyOpacity();
        Commit();
    }

    private void ApplyOpacity()
    {
        if (_fade != IntPtr.Zero)
            ((delegate* unmanaged<IntPtr, float, int>)LiveCanvas.Method(_fade, 4))(_fade, _opacity);
    }

    private void Commit() => ((delegate* unmanaged<IntPtr, int>)LiveCanvas.Method(_device, 3))(_device);

    public void Hide() =>
        Native.SetWindowPos(Handle, IntPtr.Zero, 0, 0, 0, 0,
            Native.SWP_NOMOVE | Native.SWP_NOSIZE | Native.SWP_NOZORDER | Native.SWP_NOACTIVATE | Native.SWP_HIDEWINDOW);

    public void Dispose()
    {
        _fade = IntPtr.Zero;
        Clear();
        LiveCanvas.Release(ref _target);
        LiveCanvas.Release(ref _device);
        DestroyHandle();
    }

    protected override void WndProc(ref Forms.Message m)
    {
        if (m.Msg == WM_NCHITTEST)
        {
            m.Result = new IntPtr(HTTRANSPARENT);
            return;
        }
        base.WndProc(ref m);
    }

    private void Clear()
    {
        foreach (IntPtr thumbnail in _thumbnails)
            Native.DwmUnregisterThumbnail(thumbnail);
        _thumbnails.Clear();
        foreach (IntPtr item in _objects)
            Marshal.Release(item);
        _objects.Clear();
    }

    private void Draw()
    {
        var oldThumbnails = new List<IntPtr>(_thumbnails);
        var oldObjects = new List<IntPtr>(_objects);
        _thumbnails.Clear();
        _objects.Clear();
        _copies.Clear();

        float width = _place.Width, height = _place.Height;
        IntPtr pane = CreateVisual();
        SetClip(pane, 0, 0, width, height, _radius);
        _fade = Create(_device, 21);
        ApplyOpacity();
        ((delegate* unmanaged<IntPtr, IntPtr, int>)LiveCanvas.Method(pane, 10))(pane, _fade); // SetEffect
        IntPtr blurred = CreateVisual();
        if (_look is not null)
            SetBlur(blurred, _look == GlassLook.Frosted ? FrostBlur : GlassBlur);
        Add(pane, blurred);

        if (_look is null)
        {
            AddDesktop(blurred, 1, 1);
        }
        else if (_look == GlassLook.Frosted)
        {
            // Some more all around, or the blur would fade out at the edges.
            const float extra = FrostBlur * 3;
            IntPtr copy = CreateVisual();
            SetClip(copy, -extra, -extra, width + extra, height + extra, 0);
            AddDesktop(copy, 1, 1);
            Add(blurred, copy);
        }
        else
        {
            // Each ring covers the one before, except for a thin edge, and moves the image less.
            for (int i = 0; i <= Rings; i++)
            {
                float inset = i == 0 ? -4 : i * RingWidth;
                float left = 1 - (float)i / Rings, bend = Bend * left * left;
                IntPtr ring = CreateVisual();
                SetClip(ring, inset, inset, width - inset, height - inset, Math.Max(_radius - inset, 0));
                AddDesktop(ring, width / (width - 2 * bend), height / (height - 2 * bend));
                Add(blurred, ring);
            }
        }

        ((delegate* unmanaged<IntPtr, IntPtr, int>)LiveCanvas.Method(_target, 3))(_target, pane); // SetRoot
        LineUp();
        foreach (IntPtr thumbnail in oldThumbnails)
            Native.DwmUnregisterThumbnail(thumbnail);
        foreach (IntPtr item in oldObjects)
            Marshal.Release(item);
    }

    /// <summary>Adds a copy of the desktop. <see cref="LineUp"/> puts it in place.</summary>
    private void AddDesktop(IntPtr parent, float scaleX, float scaleY)
    {
        var properties = new Native.THUMBNAIL_PROPERTIES
        {
            Flags = Native.DWM_TNP_RECTDESTINATION | Native.DWM_TNP_VISIBLE | AsVisual,
            Destination = new Native.RECT { Right = 1, Bottom = 1 }, // Until it's lined up.
            Visible = true,
        };
        if (DwmpCreateSharedThumbnailVisual(Handle, _desktop, 2, ref properties, _device, out IntPtr copy, out IntPtr thumbnail) != 0)
            return;
        _thumbnails.Add(thumbnail);
        _objects.Add(copy);

        IntPtr holder = CreateVisual();
        ((delegate* unmanaged<IntPtr, int, int>)LiveCanvas.Method(holder, 11))(holder, 1); // Smooth when enlarged.
        Add(holder, copy);
        Add(parent, holder);
        _copies.Add((holder, thumbnail, scaleX, scaleY));
    }

    /// <summary>Lines the copies up with the real desktop, enlarged from the middle of the pane, and shows every change.</summary>
    private void LineUp()
    {
        // Only the part behind the glass. Copying the whole desktop this many times would keep the graphics card busy.
        int extra = _look == GlassLook.Frosted ? (int)(FrostBlur * 3) : (int)(GlassBlur * 3) + 1;
        var part = new Native.RECT
        {
            Left = Math.Max(_place.Left - _desktopPlace.Left - extra, 0),
            Top = Math.Max(_place.Top - _desktopPlace.Top - extra, 0),
            Right = Math.Min(_place.Right - _desktopPlace.Left + extra, _desktopPlace.Width),
            Bottom = Math.Min(_place.Bottom - _desktopPlace.Top + extra, _desktopPlace.Height),
        };
        var properties = new Native.THUMBNAIL_PROPERTIES
        {
            Flags = Native.DWM_TNP_RECTDESTINATION | Native.DWM_TNP_RECTSOURCE | Native.DWM_TNP_VISIBLE | AsVisual,
            Destination = new Native.RECT { Right = part.Width, Bottom = part.Height },
            Source = part,
            Visible = true,
        };
        float left = _desktopPlace.Left + part.Left - _place.Left, top = _desktopPlace.Top + part.Top - _place.Top;
        float middleX = _place.Width / 2f, middleY = _place.Height / 2f;
        float* matrix = stackalloc float[6];
        foreach ((IntPtr holder, IntPtr thumbnail, float scaleX, float scaleY) in _copies)
        {
            Native.DwmUpdateThumbnailProperties(thumbnail, ref properties);
            matrix[0] = scaleX;
            matrix[1] = matrix[2] = 0;
            matrix[3] = scaleY;
            matrix[4] = middleX + (left - middleX) * scaleX;
            matrix[5] = middleY + (top - middleY) * scaleY;
            ((delegate* unmanaged<IntPtr, float*, int>)LiveCanvas.Method(holder, 8))(holder, matrix); // SetTransform
        }
        Commit();
    }

    private IntPtr CreateVisual() => Create(_device, 6);

    private IntPtr Create(IntPtr device, int method)
    {
        IntPtr created;
        Marshal.ThrowExceptionForHR(((delegate* unmanaged<IntPtr, IntPtr*, int>)LiveCanvas.Method(device, method))(device, &created));
        _objects.Add(created);
        return created;
    }

    /// <summary>Puts a visual in front of the parent's others.</summary>
    private static void Add(IntPtr parent, IntPtr child) =>
        ((delegate* unmanaged<IntPtr, IntPtr, int, IntPtr, int>)LiveCanvas.Method(parent, 16))(parent, child, 0, IntPtr.Zero);

    private void SetClip(IntPtr visual, float left, float top, float right, float bottom, float radius)
    {
        IntPtr clip = Create(_device, 22);
        // Each has two versions, and the second one takes a number.
        float[] values = [left, top, right, bottom, radius, radius, radius, radius, radius, radius, radius, radius];
        for (int i = 0; i < values.Length; i++)
            ((delegate* unmanaged<IntPtr, float, int>)LiveCanvas.Method(clip, 4 + i * 2))(clip, values[i]);
        ((delegate* unmanaged<IntPtr, IntPtr, int>)LiveCanvas.Method(visual, 13))(visual, clip);
    }

    private void SetBlur(IntPtr visual, float amount)
    {
        Guid effects = new("0987CB06-F916-48BF-8D35-CE7641781BD9");
        if (Marshal.QueryInterface(_device, in effects, out IntPtr device) != 0)
            return;
        _objects.Add(device);
        IntPtr blur = Create(device, 24);
        ((delegate* unmanaged<IntPtr, float, int>)LiveCanvas.Method(blur, 5))(blur, amount);
        ((delegate* unmanaged<IntPtr, IntPtr, int>)LiveCanvas.Method(visual, 10))(visual, blur); // SetEffect
    }

    [DllImport("dcomp.dll")] private static extern int DCompositionCreateDevice3(IntPtr renderer, ref Guid type, out IntPtr device);

    [DllImport("dwmapi.dll", EntryPoint = "#147")]
    private static extern int DwmpCreateSharedThumbnailVisual(IntPtr host, IntPtr source, uint flags, ref Native.THUMBNAIL_PROPERTIES properties,
        IntPtr device, out IntPtr visual, out IntPtr thumbnail);
}
