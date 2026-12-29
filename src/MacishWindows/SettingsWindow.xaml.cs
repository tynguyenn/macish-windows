using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Interop;

namespace MacishWindows;

public partial class SettingsWindow : Window
{
    private readonly AppSettings _settings;
    private readonly Dictionary<IntPtr, WindowItem> _knownWindows = new();
    private List<AppChoice> _openApps = new();
    private AppChoice? _picked; // Being added, until it has a monitor.

    public SettingsWindow(AppSettings settings)
    {
        _settings = settings;
        InitializeComponent();
        DataContext = settings;
        UpdateMonitors();
        Activated += (_, _) =>
        {
            UpdatePlacement(); // Windows may have moved.
            UpdateOutputs();
            UpdateShelves();
        };
        settings.PropertyChanged += OnSettingChanged;
        Closed += (_, _) => settings.PropertyChanged -= OnSettingChanged;
    }

    private void OnSettingChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(AppSettings.Shelves))
            UpdateShelves();
    }

    /// <summary>Redraws the map of monitors, after one was plugged in, removed or rearranged.</summary>
    public void UpdateMonitors()
    {
        MonitorSettings? selected = (MonitorMap.SelectedItem as MonitorChoice)?.Settings;
        List<MonitorChoice> monitors = MonitorChoice.FindAll(_settings);
        MonitorMap.ItemsSource = monitors;
        MonitorMap.SelectedItem = monitors.FirstOrDefault(monitor => monitor.Settings == selected) ?? monitors.FirstOrDefault();
        UpdatePlacement();
    }

    private void UpdatePlacement()
    {
        if (SavedSpots is null || !SavedSpots.IsVisible)
            return;
        _openApps = AppChoice.FindAll(_knownWindows);
        List<SpotChoice> spots = SpotChoice.FindAll(_settings, _openApps);
        Show(SavedSpots, spots);
        NoSpots.Visibility = spots.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        if (_picked is null)
            Show(AppChoices, _openApps);
    }

    /// <summary>
    /// Only redraws a list if it changed. This runs when the window is activated, which can be the start of
    /// a click on one of its buttons, and a new button would miss the rest of the click.
    /// </summary>
    private static void Show<T>(ItemsControl list, List<T> items)
    {
        if (list.ItemsSource is not List<T> shown || !shown.SequenceEqual(items))
            list.ItemsSource = items;
    }

    // Adding an app: pick it, pick a monitor, and then put its window in place.

    private void OnAddApp(object sender, RoutedEventArgs e)
    {
        _picked = null;
        UpdatePlacement();
        ShowAddPanel(_openApps.Count > 0 ? "Which app?" : "Open the app first, then come back here.");
    }

    private void OnPickApp(object sender, RoutedEventArgs e)
    {
        if (((FrameworkElement)sender).DataContext is not AppChoice app)
            return;
        _picked = app;
        List<MonitorChoice> monitors = MonitorChoice.FindAll(_settings);
        if (monitors.Count == 1)
        {
            Place(_picked, monitors[0]);
            return;
        }
        MonitorChoices.ItemsSource = monitors;
        ShowAddPanel($"Which monitor should {_picked.Name} have a spot on?");
    }

    private void OnPickMonitor(object sender, RoutedEventArgs e)
    {
        if (_picked is not null && ((FrameworkElement)sender).DataContext is MonitorChoice monitor)
            Place(_picked, monitor);
    }

    private void OnCancelAdd(object sender, RoutedEventArgs e) => HideAddPanel();

    private void OnChangeSpot(object sender, RoutedEventArgs e)
    {
        if (((FrameworkElement)sender).DataContext is not SpotChoice { Spot: AppSpot spot })
            return;
        AppChoice? app = _openApps.Find(app => app.App.Equals(spot.App, StringComparison.OrdinalIgnoreCase));
        MonitorChoice? monitor = MonitorChoice.FindAll(_settings).Find(monitor => monitor.Id == spot.Monitor);
        if (app is not null && monitor is not null)
            Place(app, monitor);
    }

    private void OnForgetSpot(object sender, RoutedEventArgs e)
    {
        if (((FrameworkElement)sender).DataContext is SpotChoice choice)
            _settings.ForgetSpot(choice.Spot);
        UpdatePlacement();
    }

    private void Place(AppChoice app, MonitorChoice monitor)
    {
        HideAddPanel();
        SpotEditor.Start(_settings, app, monitor, done: UpdatePlacement);
    }

    private void ShowAddPanel(string question)
    {
        AddQuestion.Text = question;
        AppChoices.Visibility = _picked is null ? Visibility.Visible : Visibility.Collapsed;
        MonitorChoices.Visibility = _picked is null ? Visibility.Collapsed : Visibility.Visible;
        AddPanel.Visibility = Visibility.Visible;
        AddApp.IsEnabled = false;
    }

    private void HideAddPanel()
    {
        _picked = null;
        AddPanel.Visibility = Visibility.Collapsed;
        AddApp.IsEnabled = true;
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        int dark = 1; // Dark title bar, to match the window.
        Native.DwmSetWindowAttribute(new WindowInteropHelper(this).Handle, Native.DWMWA_USE_IMMERSIVE_DARK_MODE, ref dark, sizeof(int));
    }

    private void OnPageChanged(object sender, SelectionChangedEventArgs e)
    {
        if (PageHost is null)
            return; // Fires once while the window is still loading.
        for (int i = 0; i < PageHost.Children.Count; i++)
            PageHost.Children[i].Visibility = i == Pages.SelectedIndex ? Visibility.Visible : Visibility.Collapsed;
        UpdateLayout();
        UpdatePlacement();
        UpdateOutputs();
        UpdateShelves();
    }

    private void UpdateOutputs()
    {
        if (Outputs is not null && Outputs.IsVisible)
            Show(Outputs, SoundOutputs.FindAll().ConvertAll(output => new OutputChoice(_settings, output)));
    }

    private void OnResetSoundPlace(object sender, RoutedEventArgs e)
    {
        if (_settings.OpensSoundFromHome)
            _settings.SoundOpenPlace = null;
        else
            _settings.SoundPlace = null;
    }

    private void OnChooseSoundHome(object sender, RoutedEventArgs e) => ((App)Application.Current).ChooseSoundHome();

    // Groups of apps

    private void UpdateShelves()
    {
        if (Shelves is null || !AddShelf.IsVisible)
            return;
        Show(Shelves, _settings.Shelves.ConvertAll(shelf => new ShelfChoice(shelf.Folder, shelf.Name, shelf.FindItems().Count)));
        NoShelves.Visibility = _settings.Shelves.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        Show(FolderChoices, DesktopIcons.FindFolders().Where(folder => !_settings.Shelves.Exists(shelf => shelf.Folder == folder))
            .Select(folder => new ShelfChoice(folder, Shelf.NameOf(folder), 0)).ToList());

        string groups = string.Join('|', _settings.Shelves.Select(shelf => shelf.Folder));
        List<LooseShortcut> loose = DesktopIcons.FindShortcuts().ConvertAll(path => new LooseShortcut(
            _settings, ShelfItem.For(path), groups, _settings.Shelves.Find(shelf => shelf.Extras.Contains(path))?.Folder));
        Show(LooseShortcuts, loose);
        LoosePart.Visibility = loose.Count > 0 && _settings.Shelves.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void OnAddShelf(object sender, RoutedEventArgs e) => ShowShelfPanel(true);

    private void OnCancelShelf(object sender, RoutedEventArgs e) => ShowShelfPanel(false);

    private void ShowShelfPanel(bool shown)
    {
        AddShelfPanel.Visibility = shown ? Visibility.Visible : Visibility.Collapsed;
        AddShelf.IsEnabled = !shown;
    }

    private void OnPickFolder(object sender, RoutedEventArgs e)
    {
        if (((FrameworkElement)sender).DataContext is ShelfChoice choice)
            ChooseShelfHome(choice.Folder);
    }

    private void OnPickOtherFolder(object sender, RoutedEventArgs e)
    {
        var dialog = new Microsoft.Win32.OpenFolderDialog { Title = "Choose a folder of apps" };
        if (dialog.ShowDialog(this) == true)
            ChooseShelfHome(dialog.FolderName);
    }

    private void OnRemoveShelf(object sender, RoutedEventArgs e)
    {
        if (((FrameworkElement)sender).DataContext is ShelfChoice choice)
            _settings.RemoveShelf(choice.Folder);
    }

    private void ChooseShelfHome(string folder)
    {
        ShowShelfPanel(false);
        ((App)Application.Current).ChooseShelfHome(folder);
    }
}

/// <summary>A sound output, and whether it's on the desktop control.</summary>
public sealed record OutputChoice(AppSettings Settings, SoundOutput Output)
{
    public bool IsShown { get => Settings.IsShown(Output); set => Settings.ShowOutput(Output, value); }
}

/// <summary>Ties a row of radio buttons to one enum setting. The parameter is the button's value.</summary>
public sealed class EnumMatchConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
        value.ToString() == (string)parameter;

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        value is true ? Enum.Parse(targetType, (string)parameter) : Binding.DoNothing;
}
