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

    public SettingsWindow(AppSettings settings)
    {
        _settings = settings;
        InitializeComponent();
        DataContext = settings;
        UpdateMonitors();
    }

    /// <summary>Redraws the map of monitors, after one was plugged in, removed or rearranged.</summary>
    public void UpdateMonitors()
    {
        MonitorSettings? selected = (MonitorMap.SelectedItem as MonitorChoice)?.Settings;
        List<MonitorChoice> monitors = MonitorChoice.FindAll(_settings);
        MonitorMap.ItemsSource = monitors;
        MonitorMap.SelectedItem = monitors.FirstOrDefault(monitor => monitor.Settings == selected) ?? monitors.FirstOrDefault();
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
