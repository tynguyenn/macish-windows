using System;
using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace MacishWindows;

/// <summary>The choices that each monitor has its own version of.</summary>
public sealed class MonitorSettings : INotifyPropertyChanged
{
    public const double SmallestCard = 0.6, LargestCard = 1.6;

    private SidebarSide _side = SidebarSide.Left;
    private double _cardScale = 1;

    public event PropertyChangedEventHandler? PropertyChanged;

    public SidebarSide Side { get => _side; set => Set(ref _side, value); }

    /// <summary>1 is the normal size.</summary>
    public double CardScale
    {
        get => _cardScale;
        set => Set(ref _cardScale, Math.Round(Math.Clamp(value, SmallestCard, LargestCard), 2));
    }

    private void Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (Equals(field, value))
            return;
        field = value;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }
}
