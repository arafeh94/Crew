using Crew.App.Services;
using Crew.Core.Widgets;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Markup;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Path = Microsoft.UI.Xaml.Shapes.Path;

namespace Crew.App.Views;

/// <summary>
/// A widget's (or file handler's) icon at a size and in a colour: its own drawing (<see cref="WidgetDrawing"/>) or a
/// glyph. Every widget icon in Crew is this, or <see cref="Source"/> on a tab. Each can change in place.
/// </summary>
internal sealed class WidgetIcon : Grid
{
    /// <summary>A drawing keeps a margin in its box that a glyph doesn't: this much larger, both look the same size.</summary>
    private const double DrawingScale = 1.18;
    private readonly FontIcon _glyph = new();
    private Viewbox? _drawing;
    private string _icon = "";
    private Brush? _brush;
    private double _size = 16;

    public WidgetIcon()
    {
        HorizontalAlignment = HorizontalAlignment.Center;
        VerticalAlignment = VerticalAlignment.Center;
        Children.Add(_glyph);
    }

    /// <summary>A glyph or a drawing, as <see cref="WidgetInfo.Icon"/> holds it.</summary>
    public string Icon
    {
        get => _icon;
        set
        {
            if (_icon == value) return;
            _icon = value;
            if (_drawing is not null) Children.Remove(_drawing);
            _drawing = WidgetDrawing.Is(value) ? Draw(value) : null;
            if (_drawing is not null) Children.Add(_drawing);
            var glyph = WidgetDrawing.Is(value) ? "" : value;
            _glyph.FontFamily = GlyphFont(glyph);
            _glyph.Glyph = glyph;
            _glyph.Visibility = _drawing is null ? Visibility.Visible : Visibility.Collapsed;
            Resize();
        }
    }

    /// <summary>The size, as a FontIcon's FontSize.</summary>
    public double IconSize
    {
        get => _size;
        set { _size = value; Resize(); }
    }

    public Brush? Foreground
    {
        get => _brush;
        set
        {
            _brush = value;
            _glyph.Foreground = value;
            if (_drawing?.Child is Canvas canvas)
                foreach (var path in canvas.Children.OfType<Path>())
                {
                    if (path.Fill is not null) path.Fill = value;
                    if (path.Stroke is not null) path.Stroke = value;
                }
        }
    }

    private void Resize()
    {
        _glyph.FontSize = _size;
        if (_drawing is not null) _drawing.Width = _drawing.Height = _size * DrawingScale;
    }

    private Viewbox? Draw(string icon)
    {
        try
        {
            var canvas = new Canvas { Width = WidgetDrawing.Size, Height = WidgetDrawing.Size };
            var brush = _brush ?? Theme.B(Theme.Current.Text1);
            foreach (var s in WidgetDrawing.Shapes(icon))
                canvas.Children.Add(new Path
                {
                    Data = (Geometry)XamlBindingHelper.ConvertValue(typeof(Geometry), "F1 " + s.Data), // F1: SVG's fill rule
                    Fill = s.Fill ? brush : null,
                    Stroke = s.Width > 0 ? brush : null,
                    StrokeThickness = s.Width,
                    StrokeStartLineCap = PenLineCap.Round,
                    StrokeEndLineCap = PenLineCap.Round,
                    StrokeLineJoin = PenLineJoin.Round,
                });
            return new Viewbox { Child = canvas };
        }
        catch (Exception ex) { Log.Write($"widget icon: {ex.Message}"); return null; }
    }

    /// <summary>
    /// The font of a glyph: Segoe Fluent Icons, or Segoe UI Symbol for one that isn't an icon-font glyph (a playing
    /// card), which the icon fonts draw as an empty box.
    /// </summary>
    private static FontFamily GlyphFont(string glyph) =>
        new(glyph.Length > 0 && char.IsHighSurrogate(glyph[0]) ? "Segoe UI Symbol" : "Segoe Fluent Icons,Segoe MDL2 Assets");

    /// <summary>
    /// The drawing a tab's icon shows, kept on the IconSource itself: a table in C# loses it, because WinUI hands back
    /// another wrapper for the same source once the first was collected.
    /// </summary>
    private static readonly DependencyProperty DrawingProperty =
        DependencyProperty.RegisterAttached("Drawing", typeof(string), typeof(WidgetIcon), new PropertyMetadata(null));

    /// <summary>
    /// The icon for a tab, which takes an IconSource and no element: a glyph, or the drawing as a picture. The tab
    /// colours a glyph itself; a picture needs <see cref="Follow"/> on the tab.
    /// </summary>
    public static IconSource Source(string icon)
    {
        if (!WidgetDrawing.Is(icon)) return new FontIconSource { Glyph = icon, FontFamily = GlyphFont(icon) };
        var source = new ImageIconSource();
        source.SetValue(DrawingProperty, icon);
        return source;
    }

    /// <summary>The drawing a tab's icon was made from by <see cref="Source"/>, or null for any other icon.</summary>
    public static string? DrawingOf(IconSource? source) => source?.GetValue(DrawingProperty) as string;

    /// <summary>A tab's icon for a second tab that stands in for it (the bottom panel's): a drawing is coloured by each on its own.</summary>
    public static IconSource? Copy(IconSource? source) => DrawingOf(source) is { } icon ? Source(icon) : source;

    /// <summary>Draws a tab's drawing in the colours the theme gives every tab's icon: one when it's selected, another when not.</summary>
    public static void Follow(TabViewItem tab)
    {
        var painting = false;
        void Paint()
        {
            if (painting || DrawingOf(tab.IconSource) is not { } icon) return;
            var picture = new SvgImageSource { RasterizePixelWidth = 64, RasterizePixelHeight = 64 };
            _ = LoadAsync(picture, WidgetDrawing.Colored(icon, tab.IsSelected ? Theme.Current.AccentText : Theme.Current.Text3));
            var source = new ImageIconSource { ImageSource = picture }; // a new one: a tab doesn't notice another picture in the one it has
            source.SetValue(DrawingProperty, icon);
            painting = true;
            tab.IconSource = source;
            painting = false;
        }
        // While the tab is being selected or loaded it keeps the icon it has: changed right after.
        void Later() => tab.DispatcherQueue.TryEnqueue(Paint);
        tab.RegisterPropertyChangedCallback(TabViewItem.IconSourceProperty, (_, _) => Paint());
        tab.RegisterPropertyChangedCallback(Microsoft.UI.Xaml.Controls.Primitives.SelectorItem.IsSelectedProperty, (_, _) => Later());
        tab.Loaded += (_, _) => Later();
        Paint();
    }

    private static async Task LoadAsync(SvgImageSource picture, string svg)
    {
        try
        {
            using var stream = new Windows.Storage.Streams.InMemoryRandomAccessStream();
            using (var writer = new Windows.Storage.Streams.DataWriter(stream))
            {
                writer.WriteBytes(System.Text.Encoding.UTF8.GetBytes(svg));
                await writer.StoreAsync();
                writer.DetachStream();
            }
            stream.Seek(0);
            if (await picture.SetSourceAsync(stream) is var status and not SvgImageSourceLoadStatus.Success) Log.Write($"widget icon: a tab's picture: {status}");
        }
        catch (Exception ex) { Log.Write($"widget icon: a tab's picture: {ex.Message}"); }
    }
}
