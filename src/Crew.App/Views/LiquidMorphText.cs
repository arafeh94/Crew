using System.Diagnostics;
using Microsoft.Graphics.Canvas;
using Microsoft.Graphics.Canvas.Effects;
using Microsoft.Graphics.Canvas.Text;
using Microsoft.Graphics.Canvas.UI.Xaml;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.UI;

namespace Crew.App.Views;

/// <summary>
/// A button label that melts from one word into the next ("liquid morph") instead of swapping or cross-fading.
/// <para>
/// During a morph both words are drawn with Win2D: each blurred (radius min(2.5/p − 2.5, 30)) and faded (p^0.4) by
/// its share p of the 900 ms progress, then an alpha threshold (a steep colour matrix: alpha = 255·a − 140, clamped)
/// makes every pixel either solid or clear, so the blurred shapes join up and melt into each other. Idle, a plain
/// TextBlock shows the word crisp and anti-aliased, and the canvas is gone.
/// </para>
/// Setting <see cref="Text"/> mid-morph lets the morph finish, then goes straight to the latest value. With Windows
/// animations off, the text swaps instantly.
/// </summary>
public sealed class LiquidMorphText : Grid
{
    private const double FontSize = 12.5;
    private const int Spacing = 50; // CharacterSpacing, thousandths of an em: same as CrewButton
    private const float Threshold = 0.55f;
    private const double Pad = 14; // room for the blur round the text, inside the canvas

    private readonly TextBlock _rest;
    private readonly CanvasControl _canvas;
    private readonly Color _color;
    private readonly Stopwatch _clock = new();
    private string _shown, _target, _from = "", _to = "";
    private double _fromWidth, _toWidth;
    private bool _morphing;
    private TaskCompletionSource? _settled;

    public TimeSpan MorphDuration { get; set; } = TimeSpan.FromMilliseconds(900);

    public LiquidMorphText(string text, Color color)
    {
        _shown = _target = text;
        _color = color;
        _rest = Word(text);
        _rest.Foreground = new SolidColorBrush(color);
        _canvas = new CanvasControl
        {
            Margin = new Thickness(-Pad),
            IsHitTestVisible = false,
            Visibility = Visibility.Collapsed,
            ClearColor = Color.FromArgb(0, 0, 0, 0),
        };
        _canvas.Draw += Draw;
        VerticalAlignment = VerticalAlignment.Center;
        Children.Add(_rest);
        Children.Add(_canvas);
        Unloaded += (_, _) => Stop();
    }

    private static TextBlock Word(string text) => new()
    {
        Text = text,
        FontSize = FontSize,
        FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
        CharacterSpacing = Spacing,
        HorizontalAlignment = HorizontalAlignment.Center,
        VerticalAlignment = VerticalAlignment.Center,
        TextWrapping = TextWrapping.NoWrap,
    };

    /// <summary>The word shown; setting it melts the current word into it.</summary>
    public string Text
    {
        get => _target;
        set
        {
            _target = value;
            if (!new Windows.UI.ViewManagement.UISettings().AnimationsEnabled)
            {
                if (_morphing) Finish(next: false);
                _shown = _rest.Text = value;
                Settle();
                return;
            }
            if (!_morphing && value != _shown) Begin();
        }
    }

    /// <summary>Done when no morph is running and the latest text is the one shown.</summary>
    public Task WhenSettled()
    {
        if (!_morphing && _shown == _target) return Task.CompletedTask;
        _settled ??= new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        return _settled.Task;
    }

    private void Begin()
    {
        if (XamlRoot is null) { _shown = _rest.Text = _target; Settle(); return; } // not on screen: nothing to animate
        _from = _shown;
        _to = _target;
        _fromWidth = double.IsNaN(Width) ? _rest.ActualWidth : Width;
        var probe = Word(_to);
        probe.Measure(new Windows.Foundation.Size(double.PositiveInfinity, double.PositiveInfinity));
        _toWidth = probe.DesiredSize.Width;
        Width = _fromWidth;
        _morphing = true;
        _rest.Opacity = 0;
        _canvas.Visibility = Visibility.Visible;
        _clock.Restart();
        CompositionTarget.Rendering += Tick;
    }

    private double Progress => Math.Min(1, _clock.Elapsed.TotalMilliseconds / MorphDuration.TotalMilliseconds);

    private static double Ease(double t) => t < 0.5 ? 2 * t * t : 1 - Math.Pow(-2 * t + 2, 2) / 2;

    private void Tick(object? sender, object e)
    {
        var t = Progress;
        Width = _fromWidth + (_toWidth - _fromWidth) * Ease(t);
        _canvas.Invalidate();
        if (t >= 1) Finish(next: true);
    }

    private void Finish(bool next)
    {
        CompositionTarget.Rendering -= Tick;
        _morphing = false;
        _shown = _rest.Text = _to;
        _rest.Opacity = 1;
        _canvas.Visibility = Visibility.Collapsed;
        Width = double.NaN;
        if (next && _target != _shown) Begin(); // the latest value only, not every one set meanwhile
        else Settle();
    }

    private void Stop()
    {
        if (_morphing) Finish(next: false);
        _shown = _rest.Text = _target;
        Settle();
    }

    private void Settle()
    {
        if (_morphing || _shown != _target) return;
        var done = _settled;
        _settled = null;
        done?.TrySetResult();
    }

    private static string? _family;

    /// <summary>The font XAML uses for text (Segoe UI Variable on Windows 11), as DirectWrite names it.</summary>
    private static string Family()
    {
        if (_family is not null) return _family;
        var names = CanvasTextFormat.GetSystemFontFamilies();
        return _family = names.Contains("Segoe UI Variable Text") ? "Segoe UI Variable Text" : "Segoe UI";
    }

    private void Draw(CanvasControl sender, CanvasDrawEventArgs args)
    {
        if (!_morphing) return;
        var p = Ease(Progress);
        var w = (float)sender.ActualWidth;
        var h = (float)sender.ActualHeight;
        var made = new List<IDisposable>();
        try
        {
            ICanvasImage Layer(string text, double share)
            {
                var list = new CanvasCommandList(sender);
                made.Add(list);
                using (var ds = list.CreateDrawingSession())
                using (var format = new CanvasTextFormat
                {
                    FontFamily = Family(),
                    FontSize = (float)FontSize,
                    FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                    HorizontalAlignment = CanvasHorizontalAlignment.Center,
                    VerticalAlignment = CanvasVerticalAlignment.Center,
                    WordWrapping = CanvasWordWrapping.NoWrap,
                })
                using (var layout = new CanvasTextLayout(ds, text, format, w, h))
                {
                    layout.SetCharacterSpacing(0, text.Length, 0, (float)(FontSize * Spacing / 1000.0), 0);
                    ds.DrawTextLayout(layout, 0, 0, Colors.White); // not a theme colour: a mask, the threshold paints the label's colour
                }
                var radius = share <= 0 ? 30 : Math.Min(2.5 / share - 2.5, 30);
                var blur = new GaussianBlurEffect
                {
                    Source = list,
                    BlurAmount = (float)(radius / 2), // a radius → standard deviation
                    BorderMode = EffectBorderMode.Soft,
                    Optimization = EffectOptimization.Speed,
                };
                made.Add(blur);
                var fade = new OpacityEffect { Source = blur, Opacity = (float)Math.Pow(Math.Max(share, 0), 0.4) };
                made.Add(fade);
                return fade;
            }

            var both = new CompositeEffect { Sources = { Layer(_from, 1 - p), Layer(_to, p) } };
            made.Add(both);
            // The threshold: alpha above 0.55 becomes solid, below it clear; the colour is the label's.
            var solid = new ColorMatrixEffect
            {
                Source = both,
                ClampOutput = true,
                AlphaMode = CanvasAlphaMode.Premultiplied,
                ColorMatrix = new Matrix5x4
                {
                    M44 = 255,
                    M54 = -Threshold * 255,
                    M51 = _color.R / 255f,
                    M52 = _color.G / 255f,
                    M53 = _color.B / 255f,
                },
            };
            made.Add(solid);
            args.DrawingSession.DrawImage(solid);
        }
        finally
        {
            foreach (var d in made) d.Dispose();
        }
    }

    private static class Colors
    {
        public static readonly Color White = Color.FromArgb(255, 255, 255, 255); // not a theme colour: the mask's colour
    }
}
