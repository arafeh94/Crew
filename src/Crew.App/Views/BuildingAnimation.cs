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
/// The Crew logo with its three circles lighting up in turn, and words melting in underneath. Shown while an agent builds a widget and while web content
/// (widgets, Discord) loads, on the page colour so nothing flashes white.
/// </summary>
public sealed class BuildingAnimation : Grid
{
    /// <summary>
    /// The logo's own colours, top and bottom of each circle (orange, red, and the dark glass in front), its white check and
    /// the glass's light rim: the one place besides Syntax.cs and the file icons' marks that doesn't come from the theme.
    /// </summary>
    internal static readonly (Color Top, Color Bottom)[] Logo =
    [
        (Color.FromArgb(255, 0xF3, 0x9A, 0x35), Color.FromArgb(255, 0xD9, 0x59, 0x0F)),
        (Color.FromArgb(255, 0xE0, 0x53, 0x2F), Color.FromArgb(255, 0xA9, 0x2B, 0x1C)),
        (Color.FromArgb(189, 0x6B, 0x46, 0x58), Color.FromArgb(237, 0x35, 0x20, 0x2F)),
    ];
    private static readonly Color LogoCheck = Color.FromArgb(255, 255, 255, 255);
    private static readonly (Color Top, Color Bottom) LogoRim = (Color.FromArgb(191, 255, 255, 255), Color.FromArgb(31, 255, 255, 255));

    /// <summary>
    /// The logo at <paramref name="size"/>, as build\icon\crew.svg has it (256 x 256 there): the orange and the red circle,
    /// and the glass one with the check in front of them. The circles come apart so that they can light up in turn (the
    /// timeline's stay lit).
    /// </summary>
    internal static (Canvas Mark, UIElement[] Circles) DrawLogo(double size)
    {
        var unit = size / 256;
        static LinearGradientBrush Fade((Color Top, Color Bottom) c, double lean) => new()
        {
            StartPoint = new Point(0, 0),
            EndPoint = new Point(lean, 1),
            GradientStops = { new GradientStop { Color = c.Top, Offset = 0 }, new GradientStop { Color = c.Bottom, Offset = 1 } },
        };
        Ellipse Circle(double x, double y, double r, Brush? fill, Brush? rim = null)
        {
            var circle = new Ellipse { Width = 2 * r * unit, Height = 2 * r * unit, Fill = fill, Stroke = rim, StrokeThickness = rim is null ? 0 : 3 * unit };
            Canvas.SetLeft(circle, (x - r) * unit);
            Canvas.SetTop(circle, (y - r) * unit);
            return circle;
        }
        var check = new Polyline
        {
            Points = { new Point(97 * unit, 160 * unit), new Point(119 * unit, 182 * unit), new Point(160 * unit, 137 * unit) },
            Stroke = new SolidColorBrush(LogoCheck),
            StrokeThickness = 16 * unit,
            StrokeStartLineCap = PenLineCap.Round,
            StrokeEndLineCap = PenLineCap.Round,
            StrokeLineJoin = PenLineJoin.Round,
        };
        var glass = new Canvas { Width = size, Height = size, Children = { Circle(128, 158, 70, Fade(Logo[2], 0.3)), Circle(128, 158, 70, null, Fade(LogoRim, 0.6)), check } };
        UIElement[] circles = [Circle(86, 94, 66, Fade(Logo[0], 0)), Circle(170, 94, 66, Fade(Logo[1], 0)), glass];
        var mark = new Canvas { Width = size, Height = size, HorizontalAlignment = HorizontalAlignment.Center };
        foreach (var circle in circles) mark.Children.Add(circle);
        return (mark, circles);
    }

    private const double Size = 96;
    private static readonly TimeSpan Loop = TimeSpan.FromMilliseconds(1400);
    private readonly Storyboard _story = new() { RepeatBehavior = RepeatBehavior.Forever };
    private readonly LiquidMorphText _words;
    private readonly string _text;
    private readonly UIElement[] _circles;
    private bool _running;

    public BuildingAnimation(string words = "Agent Building")
    {
        _text = words;
        HorizontalAlignment = HorizontalAlignment.Center;
        VerticalAlignment = VerticalAlignment.Center;
        IsHitTestVisible = false;

        var (mark, circles) = DrawLogo(Size);
        _circles = circles;
        for (var i = 0; i < 3; i++)
        {
            var glow = new DoubleAnimationUsingKeyFrames { BeginTime = TimeSpan.FromMilliseconds(200 * i), Duration = Loop };
            glow.KeyFrames.Add(new LinearDoubleKeyFrame { KeyTime = TimeSpan.Zero, Value = 0.45 });
            glow.KeyFrames.Add(new EasingDoubleKeyFrame { KeyTime = TimeSpan.FromMilliseconds(400), Value = 1, EasingFunction = new SineEase() });
            glow.KeyFrames.Add(new EasingDoubleKeyFrame { KeyTime = TimeSpan.FromMilliseconds(900), Value = 0.45, EasingFunction = new SineEase() });
            glow.KeyFrames.Add(new LinearDoubleKeyFrame { KeyTime = Loop, Value = 0.45 });
            Storyboard.SetTarget(glow, _circles[i]);
            Storyboard.SetTargetProperty(glow, "Opacity");
            _story.Children.Add(glow);
        }

        _words = new LiquidMorphText("", Theme.Parse(Theme.Current.Text1))
        {
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 22, 0, 0),
            RenderTransformOrigin = new Point(0.5, 0.5),
            RenderTransform = new ScaleTransform { ScaleX = 1.5, ScaleY = 1.5 },
        };

        var stack = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center };
        stack.Children.Add(mark);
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
            foreach (var c in _circles) c.Opacity = 1;
            _words.Text = _text;
            return;
        }
        _story.Begin();
        _words.Text = _text;
    }
}
