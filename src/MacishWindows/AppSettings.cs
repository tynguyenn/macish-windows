using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Win32;

namespace MacishWindows;

public enum SidebarSide { Left, Right, Bottom }
public enum SidebarBackground { Clear, Frosted }
public enum CardSize { Small, Medium, Large }
public enum SlideSpeed { Off, Fast, Normal, Slow }
public enum GlassLook { Glass, Frosted }

/// <summary>Where the sound control is: the gap to the top right corner of a monitor, in pixels.</summary>
public sealed record SoundPlace(string Monitor, int Right, int Top);

/// <summary>A part of the wallpaper that opens something, as fractions of its monitor.</summary>
public sealed record WallpaperHome(string Monitor, double X, double Y, double Width, double Height)
{
    /// <summary>In pixels. Null if the monitor isn't connected.</summary>
    internal Native.RECT? Find()
    {
        IntPtr monitor = Native.GetMonitors().Find(monitor => Native.GetMonitorId(monitor) == Monitor);
        if (monitor == IntPtr.Zero)
            return null;
        Native.RECT area = Native.GetMonitorInfo(monitor).Monitor;
        int left = area.Left + (int)Math.Round(X * area.Width), top = area.Top + (int)Math.Round(Y * area.Height);
        return new Native.RECT
        {
            Left = left, Top = top,
            Right = left + (int)Math.Round(Width * area.Width), Bottom = top + (int)Math.Round(Height * area.Height),
        };
    }

    internal static WallpaperHome From(Native.RECT box)
    {
        IntPtr monitor = Native.MonitorFromRect(ref box, Native.MONITOR_DEFAULTTONEAREST);
        Native.RECT area = Native.GetMonitorInfo(monitor).Monitor;
        double left = Math.Max(box.Left, area.Left), top = Math.Max(box.Top, area.Top);
        double right = Math.Min(box.Right, area.Right), bottom = Math.Min(box.Bottom, area.Bottom);
        return new WallpaperHome(Native.GetMonitorId(monitor), (left - area.Left) / area.Width, (top - area.Top) / area.Height,
            (right - left) / area.Width, (bottom - top) / area.Height);
    }
}

/// <summary>The user's choices. Every change is saved right away and announced through PropertyChanged.</summary>
public sealed class AppSettings : INotifyPropertyChanged
{
    private const string StartupKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string StartupName = "macish-windows";

    private static readonly string FilePath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "macish-windows", "settings.json");

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
    };

    private bool _loaded;
    private bool _sidebarEnabled = true;
    private bool _alwaysVisible;
    private bool _oneGroupAtATime = true;
    private bool _placeWindows = true;
    private bool _showScreenshots = true;
    private bool _screenshotShortcut = true;
    private bool _showNames;
    private bool _iconGrowsOnHover;
    private double _iconScale = 1, _tilt = 1, _edgePadding = 12, _dropDistance = 80, _holdDistance = 1.25;
    private bool _soundControl = true;
    private GlassLook _soundLook = GlassLook.Glass;
    private SoundPlace? _soundPlace, _soundOpenPlace;
    private WallpaperHome? _soundHome;
    private bool _soundHidden;
    private bool _clickWallpaper = true;
    private bool _clickWallpaperAllMonitors;
    private SidebarBackground _background = SidebarBackground.Clear;
    private SlideSpeed _slideSpeed = SlideSpeed.Normal;
    private SlideSpeed _swapSpeed = SlideSpeed.Normal;

    public event PropertyChangedEventHandler? PropertyChanged;

    public bool SidebarEnabled { get => _sidebarEnabled; set => Set(ref _sidebarEnabled, value); }
    public bool AlwaysVisible { get => _alwaysVisible; set => Set(ref _alwaysVisible, value); }
    public bool OneGroupAtATime { get => _oneGroupAtATime; set => Set(ref _oneGroupAtATime, value); }

    /// <summary>Whether windows dragged to another monitor go to their app's saved spot.</summary>
    public bool PlaceWindows { get => _placeWindows; set => Set(ref _placeWindows, value); }

    /// <summary>At most one for each app and monitor.</summary>
    public List<AppSpot> Spots { get; init; } = new();

    public AppSpot? FindSpot(string app, string monitor) => Spots.Find(spot => spot.IsFor(app, monitor));

    /// <summary>Replaces the app's earlier spot on that monitor.</summary>
    public void RememberSpot(AppSpot spot)
    {
        Spots.RemoveAll(other => other.IsFor(spot.App, spot.Monitor));
        Spots.Add(spot);
        Save();
    }

    public void ForgetSpot(AppSpot spot)
    {
        Spots.Remove(spot);
        Save();
    }

    /// <summary>Whether Alt+Shift+4 takes one.</summary>
    public bool ScreenshotShortcut { get => _screenshotShortcut; set => Set(ref _screenshotShortcut, value); }

    /// <summary>Whether new screenshots appear in the corner, to drag into an app.</summary>
    public bool ShowScreenshots { get => _showScreenshots; set => Set(ref _showScreenshots, value); }

    /// <summary>Whether cards show the names of their apps.</summary>
    public bool ShowNames { get => _showNames; set => Set(ref _showNames, value); }
    public bool IconGrowsOnHover { get => _iconGrowsOnHover; set => Set(ref _iconGrowsOnHover, value); }

    // The sliders in Settings have the same limits.

    /// <summary>1 is the normal size, on top of the size of the cards.</summary>
    public double IconScale { get => _iconScale; set => Set(ref _iconScale, Limit(value, 0.5, 2)); }

    /// <summary>How far cards lean: 0 is flat, and 1 is normal.</summary>
    public double Tilt { get => _tilt; set => Set(ref _tilt, Limit(value, 0, 2)); }

    /// <summary>Between the cards and the edge of the screen, in pixels at the normal card size.</summary>
    public double EdgePadding { get => _edgePadding; set => Set(ref _edgePadding, Limit(value, 0, 60)); }

    /// <summary>How close to the sidebar a dragged window goes into it, in pixels.</summary>
    public double DropDistance { get => _dropDistance; set => Set(ref _dropDistance, Limit(value, 0, 250)); }

    /// <summary>From the mouse to the corner of a window dragged out of the sidebar, in inches.</summary>
    public double HoldDistance { get => _holdDistance; set => Set(ref _holdDistance, Limit(value, 0.25, 3)); }

    public bool ClickWallpaper { get => _clickWallpaper; set => Set(ref _clickWallpaper, value); }
    public bool ClickWallpaperAllMonitors { get => _clickWallpaperAllMonitors; set => Set(ref _clickWallpaperAllMonitors, value); }
    public SidebarBackground Background { get => _background; set => Set(ref _background, value); }
    public SlideSpeed SlideSpeed { get => _slideSpeed; set => Set(ref _slideSpeed, value); }
    public SlideSpeed SwapSpeed { get => _swapSpeed; set => Set(ref _swapSpeed, value); }

    /// <summary>Whether the speaker and volume control is on the desktop.</summary>
    public bool SoundControl { get => _soundControl; set => Set(ref _soundControl, value); }
    public GlassLook SoundLook { get => _soundLook; set => Set(ref _soundLook, value); }

    /// <summary>Null until it's been moved.</summary>
    public SoundPlace? SoundPlace { get => _soundPlace; set => Set(ref _soundPlace, value); }

    /// <summary>Whether it stays hidden until its home is clicked.</summary>
    public bool SoundHidden { get => _soundHidden; set => Set(ref _soundHidden, value); }
    public WallpaperHome? SoundHome { get => _soundHome; set => Set(ref _soundHome, value); }

    /// <summary>Where it opens, if it's been moved away from its home.</summary>
    public SoundPlace? SoundOpenPlace { get => _soundOpenPlace; set => Set(ref _soundOpenPlace, value); }

    /// <summary>Whether <see cref="SoundHidden"/> is on and there's a home to open it from.</summary>
    [JsonIgnore]
    public bool OpensSoundFromHome => SoundHidden && SoundHome is not null;

    /// <summary>Which outputs the user chose to show or hide there. The others follow <see cref="SoundOutput.IsUsual"/>.</summary>
    public Dictionary<string, bool> SoundOutputsShown { get; init; } = new();

    public bool IsShown(SoundOutput output) => SoundOutputsShown.TryGetValue(output.Id, out bool shown) ? shown : output.IsUsual;

    public void ShowOutput(SoundOutput output, bool shown)
    {
        SoundOutputsShown[output.Id] = shown;
        Save();
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(SoundOutputsShown)));
    }

    /// <summary>At most one for each folder.</summary>
    public List<Shelf> Shelves { get; init; } = new();

    /// <summary>Adds a group of apps, or moves it to another part of the wallpaper.</summary>
    public void PutShelf(string folder, WallpaperHome home)
    {
        int index = Shelves.FindIndex(shelf => shelf.Folder == folder);
        if (index < 0)
            Shelves.Add(new Shelf(folder, home));
        else
            Shelves[index] = Shelves[index] with { Home = home };
        OnShelvesChanged();
    }

    public void RemoveShelf(string folder)
    {
        Shelves.RemoveAll(shelf => shelf.Folder == folder);
        OnShelvesChanged();
    }

    /// <summary>Shows a shortcut in one group, or in none.</summary>
    public void PutShortcut(string path, string? folder)
    {
        foreach (Shelf shelf in Shelves)
        {
            shelf.Extras.Remove(path);
            if (shelf.Folder == folder)
                shelf.Extras.Add(path);
        }
        OnShelvesChanged();
    }

    private void OnShelvesChanged()
    {
        Save();
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Shelves)));
    }

    /// <summary>Kept by Windows instead of in our file, so it always shows the real state.</summary>
    [JsonIgnore]
    public bool HideDesktopIcons
    {
        get => DesktopIcons.AreHidden;
        set
        {
            DesktopIcons.AreHidden = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(HideDesktopIcons)));
        }
    }

    /// <summary>By <see cref="Native.GetMonitorId"/>. Monitors that aren't connected keep their settings.</summary>
    public Dictionary<string, MonitorSettings> Monitors { get; init; } = new();

    // From before each monitor had its own settings. New monitors start with these.
    [JsonPropertyName("Side")] public SidebarSide DefaultSide { get; init; } = SidebarSide.Left;
    [JsonPropertyName("CardSize")] public CardSize DefaultCardSize { get; init; } = CardSize.Medium;

    // From when tilting could only be turned on or off.
    [JsonInclude, JsonPropertyName("TiltCards"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    internal bool? OldTiltCards { get; set; }

    private static double Limit(double value, double least, double most) => Math.Round(Math.Clamp(value, least, most), 2);

    public MonitorSettings ForMonitor(string id)
    {
        if (Monitors.TryGetValue(id, out MonitorSettings? monitor))
            return monitor;
        monitor = new MonitorSettings
        {
            Side = DefaultSide,
            CardScale = DefaultCardSize switch { CardSize.Small => 0.8, CardSize.Large => 1.25, _ => 1 },
        };
        monitor.PropertyChanged += (_, _) => Save();
        return Monitors[id] = monitor;
    }

    /// <summary>Kept in the Windows startup list instead of our file, so it always shows the real state.</summary>
    [JsonIgnore]
    public bool StartWithWindows
    {
        get
        {
            using RegistryKey? key = Registry.CurrentUser.OpenSubKey(StartupKey);
            return key?.GetValue(StartupName) is not null;
        }
        set
        {
            using RegistryKey key = Registry.CurrentUser.CreateSubKey(StartupKey);
            if (value)
                key.SetValue(StartupName, $"\"{Environment.ProcessPath}\"");
            else
                key.DeleteValue(StartupName, throwOnMissingValue: false);
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(StartWithWindows)));
        }
    }

    public static AppSettings Load()
    {
        AppSettings settings;
        try
        {
            settings = JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(FilePath), JsonOptions) ?? new AppSettings();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
        {
            settings = new AppSettings(); // First run, or an unreadable file: use the defaults.
        }
        foreach (MonitorSettings monitor in settings.Monitors.Values)
            monitor.PropertyChanged += (_, _) => settings.Save();
        if (settings.OldTiltCards == false)
            settings.Tilt = 0;
        settings.OldTiltCards = null;
        settings._loaded = true;
        return settings;
    }

    private void Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (Equals(field, value))
            return;
        field = value;
        if (_loaded)
            Save();
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }

    private void Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            // Write a copy first, so a crash can't leave a half-written file.
            string temporary = FilePath + ".tmp";
            File.WriteAllText(temporary, JsonSerializer.Serialize(this, JsonOptions));
            File.Move(temporary, FilePath, overwrite: true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // The change still applies until the app closes.
        }
    }
}
