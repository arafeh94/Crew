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
/// The Crew logo with its three corners lighting up in turn toward the top right, the gradient slowly turning
/// behind them, and words melting in underneath. Shown while an agent builds a widget and while web content
/// (widgets, Discord) loads, on the page colour so nothing flashes white.
/// </summary>
public sealed class BuildingAnimation : Grid
{
    /// <summary>
    /// The logo's own colours, its gradient (red, orange, blue) and its white corners: the one place besides Syntax.cs
    /// and the file icons' marks that doesn't come from the theme. The agent timeline's logo uses them too.
    /// </summary>
    internal static readonly Color[] Logo = [Color.FromArgb(255, 0xFF, 0x4F, 0x6D), Color.FromArgb(255, 0xFF, 0x9A, 0x2E), Color.FromArgb(255, 0x4A, 0x8C, 0xFF)];
    internal static readonly Color LogoMark = Color.FromArgb(255, 255, 255, 255);

    private const double Size = 96;
    private static readonly TimeSpan Loop = TimeSpan.FromMilliseconds(1400);
    private readonly Storyboard _story = new() { RepeatBehavior = RepeatBehavior.Forever };
    private readonly LiquidMorphText _words;
    private readonly string _text;
    private readonly Polyline[] _corners = new Polyline[3];
    private bool _running;

    public BuildingAnimation(string words = "Agent Building")
    {
        _text = words;
        HorizontalAlignment = HorizontalAlignment.Center;
        VerticalAlignment = VerticalAlignment.Center;
        IsHitTestVisible = false;

        var turn = new RotateTransform { CenterX = 0.5, CenterY = 0.5 };
        // The logo's own colours (Logo).
        var gradient = new LinearGradientBrush
        {
            StartPoint = new Point(0, 0),
            EndPoint = new Point(1, 1),
            RelativeTransform = turn,
            GradientStops =
            {
                new GradientStop { Color = Logo[0], Offset = 0 },
                new GradientStop { Color = Logo[1], Offset = 0.5 },
                new GradientStop { Color = Logo[2], Offset = 1 },
            },
        };
        var tile = new Grid
        {
            Width = Size,
            Height = Size,
            CornerRadius = new CornerRadius(Size * 0.22),
            Background = gradient,
            HorizontalAlignment = HorizontalAlignment.Center,
        };
        var marks = new Canvas { Width = Size, Height = Size };
        for (var i = 0; i < 3; i++)
        {
            // i = 0 is the bottom-left corner, 2 the top-right one, like the logo.
            var x = Size * (0.22 + 0.13 * i);
            var y = Size * (0.48 - 0.13 * i);
            var arm = Size * 0.30;
            _corners[i] = new Polyline
            {
                Points = { new Point(x, y), new Point(x + arm, y), new Point(x + arm, y + arm) },
                Stroke = new SolidColorBrush(LogoMark),
                StrokeThickness = Size * 0.075,
                StrokeStartLineCap = PenLineCap.Round,
                StrokeEndLineCap = PenLineCap.Round,
                StrokeLineJoin = PenLineJoin.Round,
                Opacity = 0.35 + 0.325 * i,
            };
            marks.Children.Add(_corners[i]);
            var glow = new DoubleAnimationUsingKeyFrames { BeginTime = TimeSpan.FromMilliseconds(200 * i), Duration = Loop };
            glow.KeyFrames.Add(new LinearDoubleKeyFrame { KeyTime = TimeSpan.Zero, Value = 0.25 });
            glow.KeyFrames.Add(new EasingDoubleKeyFrame { KeyTime = TimeSpan.FromMilliseconds(400), Value = 1, EasingFunction = new SineEase() });
            glow.KeyFrames.Add(new EasingDoubleKeyFrame { KeyTime = TimeSpan.FromMilliseconds(900), Value = 0.25, EasingFunction = new SineEase() });
            glow.KeyFrames.Add(new LinearDoubleKeyFrame { KeyTime = Loop, Value = 0.25 });
            Storyboard.SetTarget(glow, _corners[i]);
            Storyboard.SetTargetProperty(glow, "Opacity");
            _story.Children.Add(glow);
        }
        tile.Children.Add(marks);

        var spin = new DoubleAnimation { From = 0, To = 360, Duration = TimeSpan.FromSeconds(6), RepeatBehavior = RepeatBehavior.Forever, EnableDependentAnimation = true };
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
            foreach (var c in _corners) c.Opacity = 1;
            _words.Text = _text;
            return;
        }
        _story.Begin();
        _words.Text = _text;
    }
}
