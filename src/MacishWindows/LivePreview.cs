using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;

namespace MacishWindows;

/// <summary>
/// Reserves space for a live preview, drawn over this element through the sidebar's <see cref="LiveCanvas"/>.
/// Because it's drawn on top, nothing in our UI can overlap it.
/// </summary>
public sealed class LivePreview : FrameworkElement
{
    public static readonly DependencyProperty SourceProperty = DependencyProperty.Register(
        nameof(Source), typeof(IntPtr), typeof(LivePreview),
        new PropertyMetadata(IntPtr.Zero, (d, _) => ((LivePreview)d).Register()));

    private const double CornerIconSize = 36;
    private const double LoneIconSize = 52;
    private const double StackStep = 0.13;  // Share of the card's height that each stacked preview shows.
    private const double IconInset = 6; // Gap between the icon and the screen edge.

    public static readonly DependencyProperty EdgeProperty = DependencyProperty.Register(
        nameof(Edge), typeof(SidebarSide), typeof(LivePreview),
        new PropertyMetadata(SidebarSide.Left, (d, _) => ((LivePreview)d).Reposition()));

    public static readonly DependencyProperty ZoomProperty = DependencyProperty.Register(
        nameof(Zoom), typeof(double), typeof(LivePreview),
        new PropertyMetadata(1.0, (d, _) => ((LivePreview)d).Reposition()));

    private static readonly List<LivePreview> Active = new();

    private LiveCopy? _copy;
    private Native.RECT _lastRect;
    private (Quad, Native.SIZE, int) _shown;

    public LivePreview()
    {
        Loaded += (_, _) => { Active.Add(this); Register(); };
        Unloaded += (_, _) => { Active.Remove(this); Unregister(); };
        LayoutUpdated += (_, _) => Reposition();
    }

    public IntPtr Source
    {
        get => (IntPtr)GetValue(SourceProperty);
        set => SetValue(SourceProperty, value);
    }

    /// <summary>The side of the screen that previews and icons line up against.</summary>
    public SidebarSide Edge
    {
        get => (SidebarSide)GetValue(EdgeProperty);
        set => SetValue(EdgeProperty, value);
    }

    /// <summary>Grows the preview, but not its icon, away from the screen edge.</summary>
    public double Zoom
    {
        get => (double)GetValue(ZoomProperty);
        set => SetValue(ZoomProperty, value);
    }

    /// <summary>Picks up source windows that were resized.</summary>
    public static void RepositionAll()
    {
        foreach (LivePreview preview in Active)
            preview.Reposition();
    }

    /// <summary>Starts a window's previews over, after what they should copy has changed.</summary>
    public static void Renew(IntPtr source)
    {
        foreach (LivePreview preview in Active.FindAll(preview => preview.Source == source))
            preview.Register();
    }

    private void Register()
    {
        Unregister();
        if (!IsLoaded || Source == IntPtr.Zero || Window.GetWindow(this) is not SidebarWindow sidebar)
            return;
        _copy = sidebar.Canvas.Add(Source);
        Reposition();
    }

    private void Unregister()
    {
        _copy?.Dispose();
        _copy = null;
        _lastRect = default;
    }

    private void Reposition()
    {
        if (_copy is null || PresentationSource.FromVisual(this) is not HwndSource host || Window.GetWindow(this) is not SidebarWindow sidebar)
            return;

        if (ActualWidth <= 0 || ActualHeight <= 0)
            return;

        var toPixels = host.CompositionTarget.TransformToDevice;
        Rect area = TransformToAncestor(host.RootVisual).TransformBounds(new Rect(RenderSize));
        double cardScale = area.Height / ActualHeight;
        var zoom = Matrix.Identity;
        zoom.ScaleAt(Zoom, Zoom,
            Edge switch { SidebarSide.Left => area.Left, SidebarSide.Right => area.Right, _ => area.X + area.Width / 2 },
            Edge == SidebarSide.Bottom ? area.Bottom : area.Y + area.Height / 2);
        area.Transform(zoom);
        area.Transform(toPixels);

        // Minimized windows still have a picture: how they looked before.
        var item = DataContext as WindowItem;
        CardSlot slot = item?.Slot ?? new CardSlot(0, 1, 0, 1);
        Native.SIZE size = _copy.SourceSize;
        bool visible = slot.PreviewDepth >= 0 && size.Width > 0 && size.Height > 0;

        Native.RECT rect = _lastRect;
        if (visible)
        {
            // Groups are a stack: each preview is a bit smaller, and the ones behind peek out above.
            double shrink = 1 - StackStep * (slot.PreviewCount - 1);
            double lift = area.Height * StackStep * slot.PreviewDepth;
            double scale = Math.Min(area.Width / size.Width, area.Height / size.Height) * shrink;
            double width = size.Width * scale, height = size.Height * scale;
            rect.Left = (int)Math.Round(Edge switch
            {
                SidebarSide.Left => area.Left,
                SidebarSide.Right => area.Right - width,
                _ => area.X + (area.Width - width) / 2,
            });
            rect.Top = (int)Math.Round(slot.PreviewCount > 1 || Edge == SidebarSide.Bottom ? area.Bottom - lift - height : area.Y + (area.Height - height) / 2);
            rect.Right = rect.Left + (int)Math.Round(width);
            rect.Bottom = rect.Top + (int)Math.Round(height);
        }
        PlaceIcon(sidebar, slot, visible, rect, area, cardScale, host.CompositionTarget.TransformFromDevice);
        if (item is not null)
        {
            item.PreviewBounds = rect;
            visible &= !item.IsDragged;
        }
        _lastRect = rect;
        if (!visible)
        {
            if (_copy.IsShown)
            {
                _copy.Hide();
                sidebar.Canvas.Commit();
            }
            return;
        }

        // Keep drawing it with the same number of pixels while it grows.
        var pixels = new Native.SIZE { Width = (int)Math.Round(rect.Width / Zoom), Height = (int)Math.Round(rect.Height / Zoom) };
        var place = (sidebar.LeanInWindow(rect), pixels, -slot.PreviewDepth);
        if (_copy.IsShown && place.Equals(_shown))
            return;
        _shown = place;
        _copy.Show(place.Item1, place.pixels, place.Item3);
        sidebar.Canvas.Commit();
    }

    /// <summary>
    /// At the screen edge, over the preview's bottom corner. Groups get a row of icons.
    /// A window alone without a preview gets a larger icon, centered.
    /// </summary>
    private void PlaceIcon(SidebarWindow sidebar, CardSlot slot, bool hasPreview, Native.RECT preview, Rect area, double cardScale, Matrix fromPixels)
    {
        if (DataContext is not WindowItem item)
            return;
        bool alone = slot.IconCount == 1;
        double size = (alone && !hasPreview ? LoneIconSize : CornerIconSize) * cardScale * sidebar.Settings.IconScale;
        double inset = IconInset * cardScale;
        area.Transform(fromPixels);

        // Squeeze long rows together so they fit on the card.
        bool named = sidebar.Settings.ShowNames;
        double room = area.Width * (named && Edge != SidebarSide.Bottom ? 0.6 : 1); // Names go beside the icons.
        double step = alone ? 0 : Math.Clamp((room - inset - size) / (slot.IconCount - 1), 0, size * 0.85);
        if (named && slot.IconIndex == 0)
        {
            double line = (alone && hasPreview ? preview.Bottom * fromPixels.M22 : area.Bottom);
            item.CaptionPlace = PlaceCaption(area, line, hasPreview ? sidebar.LeanInWindow(preview) : null, inset + size + step * (slot.IconCount - 1), cardScale, fromPixels);
        }
        inset += step * slot.IconIndex;

        double bottom = alone ? preview.Bottom * fromPixels.M22 : area.Bottom;
        bool atBottom = alone ? hasPreview : slot.PreviewCount > 0;
        double x = Edge == SidebarSide.Left ? area.Left + inset : area.Right - inset - size;
        if (Edge == SidebarSide.Bottom && hasPreview)
            x = preview.Right * fromPixels.M11 - size * 0.7 - step * slot.IconIndex; // Sticks out sideways instead of down.
        double y = !atBottom ? area.Top + (area.Height - size) / 2
            : Edge == SidebarSide.Bottom ? bottom - IconInset * cardScale - size
            : bottom - size * 0.7; // Mostly over the preview, sticking out a little.
        item.IconBounds = new Rect(x, y, size, size);
    }

    /// <summary>Right under the preview, along its tilted edge. In a column, it's next to the icons.</summary>
    /// <param name="line">The bottom of the preview.</param>
    /// <param name="icons">How far the icons reach from the screen edge.</param>
    private CaptionPlace PlaceCaption(Rect area, double line, Quad? preview, double icons, double cardScale, Matrix fromPixels)
    {
        double font = Math.Clamp(12 * cardScale, 11, 16);
        double left = area.Left, width = area.Width, slope = 0;
        if (Edge != SidebarSide.Bottom)
        {
            icons += 4;
            width = Math.Max(width - icons, 0);
            if (Edge == SidebarSide.Left)
                left += icons;
            if (preview is Quad quad && quad.BottomRight.X > quad.BottomLeft.X)
            {
                slope = (quad.BottomRight.Y - quad.BottomLeft.Y) / (quad.BottomRight.X - quad.BottomLeft.X);
                line = quad.BottomLeft.Y * fromPixels.M22 + slope * (left - quad.BottomLeft.X * fromPixels.M11);
            }
        }
        return new CaptionPlace(left, line + 1, width, font, Math.Atan(slope) * 180 / Math.PI, Edge switch
        {
            SidebarSide.Left => TextAlignment.Left,
            SidebarSide.Right => TextAlignment.Right,
            _ => TextAlignment.Center,
        });
    }
}
