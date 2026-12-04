using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.Foundation;

namespace Crew.App.Views;

/// <summary>
/// Shows its one child bigger or smaller, layout included, like a browser's zoom: the child is laid out in the space
/// divided by the scale, then drawn scaled up to fill it (WinUI has no LayoutTransform). Text stays sharp.
/// </summary>
public sealed class ZoomPanel : Panel
{
    private const double MinZoom = 0.25; // 0 or less would divide the layout by zero
    private double _scale;

    public ZoomPanel(UIElement child, double scale)
    {
        _scale = Math.Max(MinZoom, scale);
        Children.Add(child);
    }

    public double Zoom
    {
        get => _scale;
        set
        {
            value = Math.Max(MinZoom, value);
            if (Math.Abs(value - _scale) < 0.001) return;
            _scale = value;
            InvalidateMeasure();
            InvalidateArrange();
        }
    }

    protected override Size MeasureOverride(Size available)
    {
        var child = Children[0];
        child.Measure(new Size(available.Width / _scale, available.Height / _scale));
        return new Size(child.DesiredSize.Width * _scale, child.DesiredSize.Height * _scale);
    }

    protected override Size ArrangeOverride(Size final)
    {
        var child = Children[0];
        child.RenderTransform = new ScaleTransform { ScaleX = _scale, ScaleY = _scale };
        child.Arrange(new Rect(0, 0, final.Width / _scale, final.Height / _scale));
        return final;
    }
}
