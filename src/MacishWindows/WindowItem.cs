using System;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace MacishWindows;

/// <summary>One open window on a sidebar card.</summary>
public sealed class WindowItem : INotifyPropertyChanged
{
    private Rect _iconBounds;
    private bool _isHovered, _isDragged;

    public WindowItem(IntPtr handle)
    {
        Handle = handle;
        Icon = LoadIcon(handle);
    }

    public IntPtr Handle { get; }
    public ImageSource? Icon { get; }

    public CardSlot Slot { get; set; } = new(0, 1, 0, 1);

    /// <summary>Where the app icon goes, measured from the sidebar's top left corner.</summary>
    public Rect IconBounds { get => _iconBounds; set => Set(ref _iconBounds, value); }

    public bool IsHovered { get => _isHovered; set => Set(ref _isHovered, value); }

    /// <summary>While its copy follows the mouse, the card itself is left empty.</summary>
    public bool IsDragged { get => _isDragged; set => Set(ref _isDragged, value); }

    /// <summary>Where the preview is, in pixels from the sidebar's top left corner.</summary>
    internal Native.RECT PreviewBounds { get; set; }

    public event PropertyChangedEventHandler? PropertyChanged;

    private void Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (Equals(field, value))
            return;
        field = value;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }

    private static ImageSource? LoadIcon(IntPtr handle)
    {
        try
        {
            string? path = Native.GetProcessPath(handle);
            if (StoreApp.IsHost(path) && StoreApp.Find(handle).Icon is ImageSource own)
                return own;
            // The largest size, scaled down when drawn, so it stays sharp.
            using var icon = path is null ? null : System.Drawing.Icon.ExtractIcon(path, 0, 256);
            if (icon is null)
                return null;
            var image = Imaging.CreateBitmapSourceFromHIcon(icon.Handle, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
            image.Freeze();
            return image;
        }
        catch (Exception)
        {
            return null; // A missing icon only affects looks.
        }
    }
}
