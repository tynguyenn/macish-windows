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
    private bool _tiltCards = true;
    private bool _clickWallpaper = true;
    private bool _clickWallpaperAllMonitors;
    private SidebarBackground _background = SidebarBackground.Clear;
    private SlideSpeed _slideSpeed = SlideSpeed.Normal;
    private SlideSpeed _swapSpeed = SlideSpeed.Normal;

    public event PropertyChangedEventHandler? PropertyChanged;

    public bool SidebarEnabled { get => _sidebarEnabled; set => Set(ref _sidebarEnabled, value); }
    public bool AlwaysVisible { get => _alwaysVisible; set => Set(ref _alwaysVisible, value); }
    public bool OneGroupAtATime { get => _oneGroupAtATime; set => Set(ref _oneGroupAtATime, value); }
    public bool TiltCards { get => _tiltCards; set => Set(ref _tiltCards, value); }
    public bool ClickWallpaper { get => _clickWallpaper; set => Set(ref _clickWallpaper, value); }
    public bool ClickWallpaperAllMonitors { get => _clickWallpaperAllMonitors; set => Set(ref _clickWallpaperAllMonitors, value); }
    public SidebarBackground Background { get => _background; set => Set(ref _background, value); }
    public SlideSpeed SlideSpeed { get => _slideSpeed; set => Set(ref _slideSpeed, value); }
    public SlideSpeed SwapSpeed { get => _swapSpeed; set => Set(ref _swapSpeed, value); }

    /// <summary>By <see cref="Native.GetMonitorId"/>. Monitors that aren't connected keep their settings.</summary>
    public Dictionary<string, MonitorSettings> Monitors { get; init; } = new();

    // From before each monitor had its own settings. New monitors start with these.
    [JsonPropertyName("Side")] public SidebarSide DefaultSide { get; init; } = SidebarSide.Left;
    [JsonPropertyName("CardSize")] public CardSize DefaultCardSize { get; init; } = CardSize.Medium;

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
