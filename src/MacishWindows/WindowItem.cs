using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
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
    private string _caption = "";
    private CaptionPlace _captionPlace = new(0, 0, 0, 12, 0, TextAlignment.Left);
    private bool _isHovered, _isDragged;

    public WindowItem(IntPtr handle)
    {
        Handle = handle;
        (AppName, Icon) = FindApp(handle);
    }

    public IntPtr Handle { get; }
    public ImageSource? Icon { get; }
    public string AppName { get; }

    public CardSlot Slot { get; set; } = new(0, 1, 0, 1);

    /// <summary>Where the app icon goes, measured from the sidebar's top left corner.</summary>
    public Rect IconBounds { get => _iconBounds; set => Set(ref _iconBounds, value); }

    /// <summary>The names of the card's apps. Empty for all but its front window.</summary>
    public string Caption { get => _caption; set => Set(ref _caption, value); }

    public CaptionPlace CaptionPlace { get => _captionPlace; set => Set(ref _captionPlace, value); }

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

    private static (string Name, ImageSource? Icon) FindApp(IntPtr handle)
    {
        string? path = Native.GetProcessPath(handle);
        (string? name, ImageSource? icon) = StoreApp.IsHost(path) ? StoreApp.Find(handle) : default;
        return (name ?? FindName(path) ?? Native.GetTitle(handle), icon ?? LoadIcon(path));
    }

    private static string? FindName(string? path)
    {
        if (path is null || StoreApp.IsHost(path))
            return null;
        try
        {
            string? name = FileVersionInfo.GetVersionInfo(path).FileDescription;
            if (name == "Windows Explorer")
                return "File Explorer"; // What everyone knows it as.
            return string.IsNullOrWhiteSpace(name) ? Path.GetFileNameWithoutExtension(path) : name.Trim();
        }
        catch (IOException)
        {
            return null;
        }
    }

    private static ImageSource? LoadIcon(string? path)
    {
        try
        {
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

/// <summary>Where a card's name goes, measured from the sidebar's top left corner. Tilted to match the preview above it.</summary>
public readonly record struct CaptionPlace(double X, double Y, double Width, double FontSize, double Angle, TextAlignment Alignment);
