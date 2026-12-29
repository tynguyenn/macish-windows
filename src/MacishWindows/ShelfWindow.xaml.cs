using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Threading;

namespace MacishWindows;

/// <summary>The apps in one group, above the spot on the wallpaper that opened it. Closes for good after a click.</summary>
public partial class ShelfWindow : GlassWindow
{
    private const int InOneRow = 6, MostColumns = 7;
    private const double TallestList = 616; // Five and a half rows, so it's clear there's more.

    internal ShelfWindow(AppSettings settings, Shelf shelf, Native.RECT home) : base(settings)
    {
        InitializeComponent();
        SetParts(Body, Shadow, Pane);
        SetFade(0);
        Heading.Text = shelf.Name;
        List<ShelfItem> items = shelf.FindItems();
        Nothing.Visibility = items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        Apps.Tag = items.Count <= InOneRow ? Math.Max(items.Count, 1) : Math.Clamp((int)Math.Ceiling(Math.Sqrt(items.Count * 1.6)), 4, MostColumns);
        Apps.ItemsSource = items;
        Scroller.MaxHeight = Math.Min(TallestList, SystemParameters.WorkArea.Height * 0.7);
        ContentRendered += (_, _) => // Any earlier, and WPF would move it back.
        {
            PlaceAbove(home);
            GoOnTop();
            FadeIn();
        };
    }

    /// <summary>Closes it if the mouse was pressed outside of it.</summary>
    /// <returns>Whether that closed it.</returns>
    internal bool CloseFrom(Native.POINT point)
    {
        if (!IsOpen || GetPane().Contains(point))
            return false;
        FadeAway();
        return true;
    }

    private void FadeAway()
    {
        IsOpen = false;
        FadeOut(Close);
    }

    private void OnOpenApp(object sender, RoutedEventArgs e)
    {
        if (!IsOpen || ((FrameworkElement)sender).DataContext is not ShelfItem item)
            return;
        FadeAway();
        Dispatcher.BeginInvoke(DispatcherPriority.Background, item.Open); // Windows can take a moment, so let it start fading first.
    }
}
