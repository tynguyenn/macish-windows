using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Media;

namespace MacishWindows;

/// <summary>A group of apps that opens from a spot on the wallpaper. Shows what's in a folder, and some shortcuts from the desktop.</summary>
public sealed record Shelf(string Folder, WallpaperHome Home)
{
    /// <summary>Paths of shortcuts that stay where they are, but show up here.</summary>
    public List<string> Extras { get; init; } = new();

    internal string Name => NameOf(Folder);

    internal static string NameOf(string folder) => Path.GetFileName(Path.TrimEndingDirectorySeparator(folder));

    internal List<ShelfItem> FindItems() => ShelfItem.In(Folder).Concat(Extras.Where(File.Exists)).Select(ShelfItem.For)
        .OrderBy(item => item.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
}

/// <summary>An app, game or anything else that can be opened.</summary>
public sealed class ShelfItem : INotifyPropertyChanged
{
    private static readonly Dictionary<string, ShelfItem> Known = new(StringComparer.OrdinalIgnoreCase); // So icons only load once.

    private ShelfItem(string path)
    {
        FilePath = path;
        Name = IsShortcut(path) ? Path.GetFileNameWithoutExtension(path) : Path.GetFileName(path);
        _ = LoadIcon();
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public string FilePath { get; }
    public string Name { get; }

    /// <summary>Null until it has loaded.</summary>
    public ImageSource? Icon { get; private set; }

    public static ShelfItem For(string path) => Known.TryGetValue(path, out ShelfItem? item) ? item : Known[path] = new ShelfItem(path);

    /// <summary>Everything in a folder that isn't hidden.</summary>
    public static List<string> In(string folder)
    {
        try
        {
            return new DirectoryInfo(folder).EnumerateFileSystemInfos()
                .Where(file => (file.Attributes & (FileAttributes.Hidden | FileAttributes.System)) == 0).Select(file => file.FullName).ToList();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return new List<string>(); // It may have been removed.
        }
    }

    public static bool IsShortcut(string path) => Path.GetExtension(path).ToLowerInvariant() is ".lnk" or ".url";

    private async Task LoadIcon()
    {
        Icon = await ShellIcon.LoadAsync(FilePath);
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Icon)));
    }

    public void Open()
    {
        try
        {
            Process.Start(new ProcessStartInfo(FilePath) { UseShellExecute = true })?.Dispose();
        }
        catch (Exception e) when (e is Win32Exception or FileNotFoundException)
        {
            // The app is gone, or the user said no to running it as an administrator.
        }
    }
}
