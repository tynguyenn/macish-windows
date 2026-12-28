using System;

namespace MacishWindows;

/// <summary>
/// Makes another app's window invisible until disposed, while live copies of it still show.
/// Used when a small copy stands in for a window that's being dragged.
/// </summary>
internal sealed class WindowVeil : IDisposable
{
    private readonly IntPtr _hwnd;
    private readonly bool _wasLayered;
    private readonly uint _color, _flags;
    private readonly byte _alpha = 255;
    private bool _lifted;

    private WindowVeil(IntPtr hwnd, bool wasLayered, uint color, byte alpha, uint flags)
    {
        _hwnd = hwnd;
        _wasLayered = wasLayered;
        _color = color;
        _alpha = alpha;
        _flags = flags;
    }

    /// <summary>Returns null if this window can't be hidden, such as one running as administrator.</summary>
    public static WindowVeil? TryCreate(IntPtr hwnd)
    {
        long style = Native.GetWindowLongPtr(hwnd, Native.GWL_EXSTYLE).ToInt64();
        bool wasLayered = (style & Native.WS_EX_LAYERED) != 0;
        uint color = 0, flags = 0;
        byte alpha = 255;
        if (wasLayered)
        {
            if (!Native.GetLayeredWindowAttributes(hwnd, out color, out alpha, out flags))
                return null; // It draws its own transparency, which we couldn't put back.
        }
        else
        {
            Native.SetWindowLongPtr(hwnd, Native.GWL_EXSTYLE, new IntPtr(style | Native.WS_EX_LAYERED));
        }

        var veil = new WindowVeil(hwnd, wasLayered, color, alpha, flags);
        if (Native.SetLayeredWindowAttributes(hwnd, color, 0, flags | Native.LWA_ALPHA))
            return veil;
        veil.Dispose();
        return null;
    }

    public void Dispose()
    {
        if (_lifted)
            return;
        _lifted = true;
        if (_wasLayered)
        {
            Native.SetLayeredWindowAttributes(_hwnd, _color, _alpha, _flags);
            return;
        }
        Native.SetLayeredWindowAttributes(_hwnd, 0, 255, Native.LWA_ALPHA);
        long style = Native.GetWindowLongPtr(_hwnd, Native.GWL_EXSTYLE).ToInt64();
        Native.SetWindowLongPtr(_hwnd, Native.GWL_EXSTYLE, new IntPtr(style & ~Native.WS_EX_LAYERED));
        // Windows asks for a redraw after this change.
        Native.RedrawWindow(_hwnd, IntPtr.Zero, IntPtr.Zero,
            Native.RDW_INVALIDATE | Native.RDW_ERASE | Native.RDW_ALLCHILDREN | Native.RDW_FRAME);
    }
}
