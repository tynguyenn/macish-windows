using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Linq;

namespace MacishWindows;

/// <summary>One card in the sidebar, showing a group of one or more windows.</summary>
public sealed class Card : INotifyPropertyChanged
{
    private const int MaxPreviews = 3;

    internal Card(WindowGroup group) => Group = group;

    internal WindowGroup Group { get; }

    /// <summary>Back to front, because Windows draws later previews over earlier ones.</summary>
    public ObservableCollection<WindowItem> Windows { get; } = new();

    /// <summary>Not shown on the card, but screen readers use it.</summary>
    public string Title { get; private set; } = "";

    public event PropertyChangedEventHandler? PropertyChanged;

    public void SetHovered(bool hovered)
    {
        foreach (WindowItem item in Windows)
            item.IsHovered = hovered;
    }

    public void SetDragged(bool dragged)
    {
        foreach (WindowItem item in Windows)
            item.IsDragged = dragged;
    }

    internal void Update()
    {
        List<IntPtr> wanted = Enumerable.Reverse(Group.Open).ToList();
        if (!wanted.SequenceEqual(Windows.Select(item => item.Handle)))
        {
            // Add them all again, so the previews are registered in the right order.
            var known = Windows.ToDictionary(item => item.Handle);
            Windows.Clear();
            foreach (IntPtr hwnd in wanted)
                Windows.Add(known.GetValueOrDefault(hwnd) ?? new WindowItem(hwnd));
        }

        int previews = Math.Min(Windows.Count, MaxPreviews);
        for (int i = 0; i < Windows.Count; i++)
        {
            // Front to back.
            Windows[Windows.Count - 1 - i].Slot = new CardSlot(i < previews ? i : -1, previews, i, Windows.Count);
        }

        string names = string.Join(", ", Enumerable.Reverse(Windows).Select(item => item.AppName).Distinct());
        for (int i = 0; i < Windows.Count; i++)
            Windows[i].Caption = i == Windows.Count - 1 ? names : "";

        string title = string.Join(", ", Group.Open.Select(Native.GetTitle));
        if (title == Title)
            return;
        Title = title;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Title)));
    }
}

/// <summary>Where a window goes on its card. Depth 0 is the front, and -1 means no preview.</summary>
public readonly record struct CardSlot(int PreviewDepth, int PreviewCount, int IconIndex, int IconCount);
