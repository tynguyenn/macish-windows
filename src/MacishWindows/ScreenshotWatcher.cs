using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace MacishWindows;

/// <summary>Shows each new screenshot in the corner of the screen. Windows' own tools take and save them.</summary>
internal sealed class ScreenshotWatcher : IDisposable
{
    private static readonly TimeSpan Recent = TimeSpan.FromSeconds(15);
    private const int Attempts = 40, AttemptMilliseconds = 100; // It takes a moment until the file is complete.

    // Dragged screenshots leave their folder, but the app they went to may still need the file for a while.
    private static readonly string CopyFolder = Path.Combine(Path.GetTempPath(), "macish-windows");
    private static readonly TimeSpan KeepCopies = TimeSpan.FromDays(1);

    private readonly Dispatcher _dispatcher = Dispatcher.CurrentDispatcher;
    private readonly FileSystemWatcher? _watcher;
    private ScreenshotPopup? _popup;
    private string? _latest;
    private bool _disposed;

    public ScreenshotWatcher()
    {
        DeleteOldCopies();
        try
        {
            string folder = FindFolder();
            Directory.CreateDirectory(folder);
            _watcher = new FileSystemWatcher(folder);
            _watcher.Created += OnFile;
            _watcher.Renamed += OnFile;
            _watcher.EnableRaisingEvents = true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or COMException)
        {
            // No folder to watch, so there's nothing to show.
        }
    }

    public void Dispose()
    {
        _disposed = true;
        _watcher?.Dispose();
        _popup?.Dismiss();
    }

    private static string FindFolder()
    {
        SHGetKnownFolderPath(new Guid("B7BEDE81-DF94-4682-A7D8-57A52620B86F"), 0, IntPtr.Zero, out string folder);
        return folder;
    }

    private void OnFile(object sender, FileSystemEventArgs e)
    {
        if (Path.GetExtension(e.FullPath).ToLowerInvariant() is ".png" or ".jpg" or ".jpeg")
            _dispatcher.BeginInvoke(() => Show(e.FullPath));
    }

    private async void Show(string path)
    {
        if (path == _latest)
            return; // Reported twice.
        _latest = path;
        for (int i = 0; i < Attempts && !_disposed && path == _latest; i++)
        {
            if (TryLoad(path, out BitmapSource? picture, out string copy))
            {
                if (picture is null)
                    return;
                _popup?.Dismiss();
                ScreenshotPopup popup = _popup = new ScreenshotPopup(path, copy, picture);
                popup.Closed += (_, _) =>
                {
                    if (_popup == popup)
                        _popup = null;
                };
                popup.Show();
                return;
            }
            await Task.Delay(AttemptMilliseconds);
        }
    }

    /// <summary>Returns false if the file isn't complete yet. There's no picture if it isn't a new screenshot.</summary>
    private static bool TryLoad(string path, out BitmapSource? picture, out string copy)
    {
        picture = null;
        copy = Path.Combine(CopyFolder, Path.GetFileName(path));
        try
        {
            // Older pictures that are copied or synced into the folder aren't new screenshots.
            if (DateTime.UtcNow - File.GetLastWriteTimeUtc(path) > Recent)
                return true;
            using (FileStream file = new(path, FileMode.Open, FileAccess.Read, FileShare.Read)) // Fails while it's being written.
                picture = BitmapFrame.Create(file, BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
            Directory.CreateDirectory(CopyFolder);
            File.Copy(path, copy, overwrite: true);
            File.SetLastWriteTimeUtc(copy, DateTime.UtcNow);
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or NotSupportedException or FormatException)
        {
            picture = null;
            return false;
        }
    }

    private static void DeleteOldCopies()
    {
        try
        {
            if (!Directory.Exists(CopyFolder))
                return;
            foreach (string file in Directory.GetFiles(CopyFolder))
            {
                if (DateTime.UtcNow - File.GetLastWriteTimeUtc(file) > KeepCopies)
                    File.Delete(file);
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // In use. They go next time.
        }
    }

    [DllImport("shell32.dll", PreserveSig = false)]
    private static extern void SHGetKnownFolderPath([MarshalAs(UnmanagedType.LPStruct)] Guid id, uint flags, IntPtr token, [MarshalAs(UnmanagedType.LPWStr)] out string path);
}
