using System;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace MacishWindows;

/// <summary>One open window, as shown on a sidebar card.</summary>
public sealed class WindowItem : INotifyPropertyChanged
{
    private string _title;
    private Rect _iconBounds;
    private bool _isHovered;

    public WindowItem(IntPtr handle, string title)
    {
        Handle = handle;
        _title = title;
        Icon = LoadIcon(handle);
    }

    public IntPtr Handle { get; }
    public ImageSource? Icon { get; }

    /// <summary>Not shown on the card, but screen readers use it.</summary>
    public string Title { get => _title; set => Set(ref _title, value); }

    /// <summary>Where the app icon goes, measured from the sidebar's top left corner.</summary>
    public Rect IconBounds { get => _iconBounds; set => Set(ref _iconBounds, value); }

    public bool IsHovered { get => _isHovered; set => Set(ref _isHovered, value); }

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
