using Crew.App.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.UI.Xaml.Shapes;
using Windows.Foundation;
using Windows.UI;

namespace Crew.App.Views;

/// <summary>
/// The Crew logo with its three birds circling the cell and lighting up in turn, and words melting in underneath. Shown while an agent builds a widget and while web content
/// (widgets, Discord) loads, on the page colour so nothing flashes white.
/// </summary>
public sealed class BuildingAnimation : Grid
{
    /// <summary>
    /// The logo's own colours, its tile (orange to deep red), its white birds and its mint cell: the one place besides
    /// Syntax.cs and the file icons' marks that doesn't come from the theme. The agent timeline's logo uses them too.
    /// </summary>
    internal static readonly Color[] Logo = [Color.FromArgb(255, 0xE8, 0x59, 0x1C), Color.FromArgb(255, 0xBF, 0x40, 0x12), Color.FromArgb(255, 0x92, 0x26, 0x0A)];
    internal static readonly Color LogoMark = Color.FromArgb(255, 255, 255, 255);
    internal static readonly Color[] LogoCell = [Color.FromArgb(255, 0x86, 0xF5, 0xCE), Color.FromArgb(255, 0x17, 0xD5, 0x94), Color.FromArgb(255, 0x0B, 0xCF, 0x8B)];

    /// <summary>The birds' corners (tip, notch and wings) in a tile of 1 × 1, clockwise from the top one, as build\icon\crew.svg has them.</summary>
    private static readonly (double X, double Y)[][] LogoBirds =
    [
        [(0.3438, 0.1216), (0.6631, 0.1717), (0.3888, 0.3421), (0.4413, 0.2207)],
        [(0.6906, 0.4928), (0.7709, 0.5990), (0.8959, 0.5621), (0.7009, 0.8172)],
        [(0.1295, 0.5250), (0.4126, 0.6728), (0.2799, 0.6963), (0.2446, 0.8267)],
    ];

    /// <summary>
    /// The logo at <paramref name="size"/>: its tile, the three birds, and what turns them around the cell (the timeline's
    /// stays still).
    /// </summary>
    internal static (Grid Tile, Polygon[] Birds, RotateTransform Turn) LogoTile(double size)
    {
        static LinearGradientBrush Fade(Color[] c) => new()
        {
            StartPoint = new Point(0, 0),
            EndPoint = new Point(1, 1),
            GradientStops = { new GradientStop { Color = c[0], Offset = 0 }, new GradientStop { Color = c[1], Offset = 0.5 }, new GradientStop { Color = c[2], Offset = 1 } },
        };
        static Polygon Shape(IEnumerable<(double X, double Y)> corners, double size, double round, Brush fill)
        {
            var shape = new Polygon { Fill = fill, Stroke = fill, StrokeThickness = size * round, StrokeLineJoin = PenLineJoin.Round };
            foreach (var (x, y) in corners) shape.Points.Add(new Point(x * size, y * size));
            return shape;
        }
        const double cx = 0.501, cy = 0.503; // the cell's middle
        var turn = new RotateTransform { CenterX = cx * size, CenterY = cy * size };
        var flock = new Canvas { Width = size, Height = size, RenderTransform = turn };
        var birds = LogoBirds.Select(b => Shape(b, size, 0.021, new SolidColorBrush(LogoMark))).ToArray();
        foreach (var bird in birds) flock.Children.Add(bird);
        var cell = new Canvas { Width = size, Height = size };
        cell.Children.Add(Shape(Enumerable.Range(0, 6).Select(k => (cx + 0.1138 * Math.Sin(k * Math.PI / 3), cy - 0.1138 * Math.Cos(k * Math.PI / 3))), size, 0.0455, Fade(LogoCell)));
        var tile = new Grid
        {
            Width = size,
            Height = size,
            CornerRadius = new CornerRadius(size * 0.216),
            Background = Fade(Logo),
            HorizontalAlignment = HorizontalAlignment.Center,
            Children = { cell, flock },
        };
        return (tile, birds, turn);
    }

    private const double Size = 96;
    private static readonly TimeSpan Loop = TimeSpan.FromMilliseconds(1400);
    private readonly Storyboard _story = new() { RepeatBehavior = RepeatBehavior.Forever };
    private readonly LiquidMorphText _words;
    private readonly string _text;
    private readonly Polygon[] _birds;
    private bool _running;

    public BuildingAnimation(string words = "Agent Building")
    {
        _text = words;
        HorizontalAlignment = HorizontalAlignment.Center;
        VerticalAlignment = VerticalAlignment.Center;
        IsHitTestVisible = false;

        var (tile, birds, turn) = LogoTile(Size);
        _birds = birds;
        for (var i = 0; i < 3; i++)
        {
            var glow = new DoubleAnimationUsingKeyFrames { BeginTime = TimeSpan.FromMilliseconds(200 * i), Duration = Loop };
            glow.KeyFrames.Add(new LinearDoubleKeyFrame { KeyTime = TimeSpan.Zero, Value = 0.45 });
            glow.KeyFrames.Add(new EasingDoubleKeyFrame { KeyTime = TimeSpan.FromMilliseconds(400), Value = 1, EasingFunction = new SineEase() });
            glow.KeyFrames.Add(new EasingDoubleKeyFrame { KeyTime = TimeSpan.FromMilliseconds(900), Value = 0.45, EasingFunction = new SineEase() });
            glow.KeyFrames.Add(new LinearDoubleKeyFrame { KeyTime = Loop, Value = 0.45 });
            Storyboard.SetTarget(glow, _birds[i]);
            Storyboard.SetTargetProperty(glow, "Opacity");
            _story.Children.Add(glow);
        }

        var spin = new DoubleAnimation { From = 0, To = 360, Duration = TimeSpan.FromSeconds(6), RepeatBehavior = RepeatBehavior.Forever };
        Storyboard.SetTarget(spin, turn);
        Storyboard.SetTargetProperty(spin, "Angle");
        _story.Children.Add(spin);

        _words = new LiquidMorphText("", Theme.Parse(Theme.Current.Text1))
        {
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 22, 0, 0),
            RenderTransformOrigin = new Point(0.5, 0.5),
            RenderTransform = new ScaleTransform { ScaleX = 1.5, ScaleY = 1.5 },
        };

        var stack = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center };
        stack.Children.Add(tile);
        stack.Children.Add(_words);
        Children.Add(stack);

        Loaded += (_, _) => { if (_running) Begin(); };
        Unloaded += (_, _) => _story.Stop();
    }

    public void Start()
    {
        _running = true;
        if (XamlRoot is not null) Begin();
    }

    public void Stop()
    {
        _running = false;
        _story.Stop();
    }

    private void Begin()
    {
        if (!new Windows.UI.ViewManagement.UISettings().AnimationsEnabled)
        {
            foreach (var b in _birds) b.Opacity = 1;
            _words.Text = _text;
            return;
        }
        _story.Begin();
        _words.Text = _text;
    }
}
