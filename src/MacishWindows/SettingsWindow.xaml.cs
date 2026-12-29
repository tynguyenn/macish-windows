using System;
using System.Collections.Generic;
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

    public SettingsWindow(AppSettings settings)
    {
        _settings = settings;
        InitializeComponent();
        DataContext = settings;
        UpdateMonitors();
        Activated += (_, _) => UpdatePlacement(); // Windows may have moved.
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
        if (OpenWindows is null || !OpenWindows.IsVisible)
            return;
        OpenWindows.ItemsSource = OpenWindowChoice.FindAll(_settings, _knownWindows);
        List<SpotChoice> spots = SpotChoice.FindAll(_settings);
        SavedSpots.ItemsSource = spots;
        NoSpots.Visibility = spots.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void OnRememberSpot(object sender, RoutedEventArgs e)
    {
        if (((FrameworkElement)sender).DataContext is OpenWindowChoice choice)
            _settings.RememberSpot(choice.Spot);
        UpdatePlacement();
    }

    private void OnForgetSpot(object sender, RoutedEventArgs e)
    {
        if (((FrameworkElement)sender).DataContext is SpotChoice choice)
            _settings.ForgetSpot(choice.Spot);
        UpdatePlacement();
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
    }
}

/// <summary>Ties a row of radio buttons to one enum setting. The parameter is the button's value.</summary>
public sealed class EnumMatchConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
        value.ToString() == (string)parameter;

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        value is true ? Enum.Parse(targetType, (string)parameter) : Binding.DoNothing;
}
