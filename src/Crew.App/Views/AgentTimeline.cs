using System.Diagnostics;
using Crew.App.Services;
using Crew.Core.Ai;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.UI.Xaml.Shapes;
using Windows.Foundation;
using Windows.UI;

namespace Crew.App.Views;

/// <summary>
/// What a building agent is doing, as a short timeline: the step it is on at the bottom, the last few done above it,
/// fading out toward the top. Each new step slides the list up one row. Steps that come faster than they can be read
/// wait their turn; when too many wait, it jumps to the newest.
/// </summary>
public sealed class AgentTimeline : Grid
{
    // One fixed column width: a column that widened as longer steps came moved sideways on screen (it is centred).
    private const double Column = 420, RowHeight = 62, Visible = 4, PulseRoom = 16;
    private static readonly double[] Fade = [0.3, 0.55, 0.8, 1];
    private static readonly TimeSpan Slide = TimeSpan.FromMilliseconds(500), Hold = TimeSpan.FromMilliseconds(700);

    private readonly StackPanel _rows = new() { VerticalAlignment = VerticalAlignment.Top };
    private readonly TranslateTransform _shift = new();
    private readonly Grid _viewport;
    private readonly TextBlock _request, _clock;
    private readonly Border[] _rings = new Border[2];
    private readonly Storyboard _ringStory = new();
    private readonly DispatcherTimer _tick = new() { Interval = TimeSpan.FromSeconds(1) };
    private readonly Stopwatch _elapsed = new();
    private readonly Queue<AgentStep> _waiting = new();
    private Row? _active;
    private Storyboard? _slide; // the slide up still running: its row that left the top is still in _rows
    private bool _pumping, _running;
    private int _generation;

    /// <param name="title">The heading over the steps: what the agent is doing.</param>
    public AgentTimeline(string title = "Agent Building")
    {
        HorizontalAlignment = HorizontalAlignment.Center;
        VerticalAlignment = VerticalAlignment.Center;
        IsHitTestVisible = false;

        var header = new StackPanel { Spacing = 14, HorizontalAlignment = HorizontalAlignment.Center };
        header.Children.Add(Logo());
        header.Children.Add(new TextBlock
        {
            Text = title,
            FontSize = 20,
            FontWeight = FontWeights.SemiBold,
            Foreground = Theme.B(Theme.Current.Text1),
            HorizontalAlignment = HorizontalAlignment.Center,
        });
        _request = new TextBlock { FontSize = 13, Foreground = Theme.B(Theme.Current.Text2), MaxWidth = 420, TextTrimming = TextTrimming.CharacterEllipsis, TextWrapping = TextWrapping.NoWrap };
        _clock = new TextBlock { FontSize = 13, Foreground = Theme.B(Theme.Current.Text2), Text = " · 0:00" };
        var sub = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center };
        sub.Children.Add(_request);
        sub.Children.Add(_clock);
        header.Children.Add(sub);

        _rows.RenderTransform = _shift;
        // Room inside the clip, around the rows, for the active dot's pulse: it grows past the node's left and top edges.
        // The rows sit on a Canvas, which never clips: in a panel, more rows than fit made the rows taller than their
        // slot, and WinUI clipped them to it, cutting the pulse at the rows' left edge. The viewport's own clip is the
        // only one.
        var canvas = new Canvas { Children = { _rows } };
        _viewport = new Grid { Height = RowHeight * Visible + PulseRoom, Padding = new Thickness(PulseRoom, PulseRoom, PulseRoom, 0), HorizontalAlignment = HorizontalAlignment.Center, Children = { canvas } };
        SetColumnWidth(Column);

        var stack = new StackPanel { Spacing = 36 - PulseRoom };
        stack.Children.Add(header);
        stack.Children.Add(_viewport);
        Children.Add(stack);

        _tick.Tick += (_, _) => { ShowClock(); _active?.Tick(); };
        Loaded += (_, _) => { if (_running) Animate(); };
        Unloaded += (_, _) => _ringStory.Stop();
    }

    private static bool Motion => new Windows.UI.ViewManagement.UISettings().AnimationsEnabled;

    /// <summary>Starts a fresh timeline for a request, with one step until the agent reports its own.</summary>
    public void Start(string request)
    {
        _generation++;
        _running = true;
        _waiting.Clear();
        _pumping = false;
        _slide?.Stop(); // else it holds the rows shifted up a row
        _slide = null;
        _rows.Children.Clear();
        _shift.Y = 0;
        SetColumnWidth(Column);
        _active = null;
        _request.Text = OneLine(request);
        _elapsed.Restart();
        ShowClock();
        _tick.Start();
        Advance(new AgentStep(0, "Starting the agent", ""), animate: false);
        if (XamlRoot is not null) Animate();
    }

    public void Stop()
    {
        _generation++;
        _running = false;
        _waiting.Clear();
        _tick.Stop();
        _elapsed.Stop();
        _ringStory.Stop();
    }

    /// <summary>Adds the agent's latest step. Call on the UI thread.</summary>
    public void Push(AgentStep step)
    {
        if (!_running) return;
        // A step already on screen or waiting can come again with its detail: update it where it is.
        foreach (var child in _rows.Children)
            if (child is FrameworkElement { Tag: Row row } && row.Id == step.Id) { row.Update(step); return; }
        if (_waiting.Any(w => w.Id == step.Id))
        {
            var kept = _waiting.Select(w => w.Id == step.Id ? step : w).ToList();
            _waiting.Clear();
            foreach (var w in kept) _waiting.Enqueue(w);
            return;
        }
        _waiting.Enqueue(step);
        if (!_pumping) _ = PumpAsync();
    }

    private async Task PumpAsync()
    {
        var generation = _generation;
        _pumping = true;
        try
        {
            while (_waiting.Count > 0 && generation == _generation)
            {
                // Too far behind to show each one: go straight to what it is doing now.
                while (_waiting.Count > 3) _waiting.Dequeue();
                Advance(_waiting.Dequeue(), animate: true);
                await Task.Delay(Slide + Hold);
            }
        }
        finally { if (generation == _generation) _pumping = false; }
    }

    private void Advance(AgentStep step, bool animate)
    {
        // The last slide hasn't finished (its Completed late or lost): finish it now, so at most Visible rows stay.
        if (_slide is { } pending)
        {
            _slide = null;
            pending.Stop();
            _shift.Y = 0;
        }
        while (_rows.Children.Count > Visible) _rows.Children.RemoveAt(0);
        _active?.Done();
        _active = new Row(step);
        _rows.Children.Add(_active.Root);
        var count = _rows.Children.Count;
        if (count <= Visible)
        {
            SetFades(count);
            if (animate) FadeIn(_active.Root);
            return;
        }
        if (!animate || !Motion)
        {
            _rows.Children.RemoveAt(0);
            SetFades(_rows.Children.Count);
            if (animate) FadeIn(_active.Root);
            return;
        }

        // Slide everything up one row, fading each to its new place; then drop the row that left the top.
        var story = new Storyboard();
        var move = new DoubleAnimationUsingKeyFrames();
        move.KeyFrames.Add(new SplineDoubleKeyFrame { KeyTime = Slide, Value = -RowHeight, KeySpline = new KeySpline { ControlPoint1 = new Point(0.2, 0.7), ControlPoint2 = new Point(0.2, 1) } });
        Storyboard.SetTarget(move, _shift);
        Storyboard.SetTargetProperty(move, "Y");
        story.Children.Add(move);
        for (var i = 0; i < count; i++)
        {
            var fade = new DoubleAnimation { To = i == 0 ? 0 : Fade[Math.Clamp(i - 1, 0, Fade.Length - 1)], Duration = Slide };
            Storyboard.SetTarget(fade, _rows.Children[i]);
            Storyboard.SetTargetProperty(fade, "Opacity");
            story.Children.Add(fade);
        }
        var generation = _generation;
        story.Completed += (_, _) =>
        {
            if (generation != _generation || _slide != story) return; // a newer step already finished it
            _slide = null;
            story.Stop();
            if (_rows.Children.Count > 0) _rows.Children.RemoveAt(0);
            _shift.Y = 0;
            SetFades(_rows.Children.Count);
        };
        _slide = story;
        story.Begin();
    }

    /// <summary>
    /// The column is as wide as its widest step, so dots and words sit centred under the title rather than at the
    /// left of a wide, mostly empty column. It only grows during a round, so the line doesn't jump about.
    /// </summary>
    private void SetColumnWidth(double width)
    {
        _viewport.Width = width + 2 * PulseRoom;
        _rows.Width = width; // on the Canvas, the rows don't stretch to the column by themselves
        _viewport.Clip = new RectangleGeometry { Rect = new Rect(0, 0, width + 2 * PulseRoom, RowHeight * Visible + PulseRoom) };
    }

    /// <summary>A full column fades toward the top; a short one shows every row plainly.</summary>
    private void SetFades(int count)
    {
        for (var i = 0; i < count; i++)
            _rows.Children[i].Opacity = count < Visible ? 1 : Fade[Math.Clamp(i + (int)Visible - count, 0, Fade.Length - 1)];
    }

    private static void FadeIn(UIElement row)
    {
        if (!Motion) return;
        var target = row.Opacity;
        var story = new Storyboard();
        var fade = new DoubleAnimation { From = 0, To = target, Duration = TimeSpan.FromMilliseconds(200) };
        Storyboard.SetTarget(fade, row);
        Storyboard.SetTargetProperty(fade, "Opacity");
        story.Children.Add(fade);
        story.Begin();
    }

    private void ShowClock()
    {
        var t = _elapsed.Elapsed;
        _clock.Text = $" · {(int)t.TotalMinutes}:{t.Seconds:00}";
    }

    private static string OneLine(string s)
    {
        var line = s.Split('\n').Select(l => l.Trim()).FirstOrDefault(l => l.Length > 0) ?? "";
        return line.Length > 0 ? line : "Your widget";
    }

    private void Animate()
    {
        if (!Motion) return;
        _ringStory.Begin();
        _active?.Pulse();
    }

    private Grid Logo()
    {
        const double size = 72;
        var holder = new Grid { Width = size, Height = size, HorizontalAlignment = HorizontalAlignment.Center };
        string[] ringColours = [Theme.Current.Accent, Theme.Current.AccentText];
        for (var i = 0; i < 2; i++)
        {
            var scale = new ScaleTransform();
            _rings[i] = new Border
            {
                CornerRadius = new CornerRadius(20),
                BorderThickness = new Thickness(2),
                BorderBrush = Theme.B(ringColours[i]),
                Opacity = 0,
                RenderTransformOrigin = new Point(0.5, 0.5),
                RenderTransform = scale,
            };
            holder.Children.Add(_rings[i]);
            var begin = TimeSpan.FromSeconds(i);
            var loop = new Duration(TimeSpan.FromSeconds(2));
            Add(new DoubleAnimation { From = 1, To = 1.55, Duration = loop, BeginTime = begin, RepeatBehavior = RepeatBehavior.Forever }, scale, "ScaleX");
            Add(new DoubleAnimation { From = 1, To = 1.55, Duration = loop, BeginTime = begin, RepeatBehavior = RepeatBehavior.Forever }, scale, "ScaleY");
            Add(new DoubleAnimation { From = 0.55, To = 0, Duration = loop, BeginTime = begin, RepeatBehavior = RepeatBehavior.Forever }, _rings[i], "Opacity");
        }

        // The logo's own colours: the one place besides Syntax.cs that doesn't come from the theme.
        var tile = new Grid
        {
            Width = size,
            Height = size,
            CornerRadius = new CornerRadius(18),
            Background = new LinearGradientBrush
            {
                StartPoint = new Point(0, 0.4),
                EndPoint = new Point(1, 0.6),
                GradientStops =
                {
                    new GradientStop { Color = Color.FromArgb(255, 0xFF, 0x4F, 0x6D), Offset = 0 },
                    new GradientStop { Color = Color.FromArgb(255, 0xFF, 0x9A, 0x2E), Offset = 0.5 },
                    new GradientStop { Color = Color.FromArgb(255, 0x4A, 0x8C, 0xFF), Offset = 1 },
                },
            },
        };
        var marks = new Canvas { Width = size, Height = size };
        for (var i = 0; i < 3; i++)
        {
            var x = size * (0.22 + 0.13 * i);
            var y = size * (0.48 - 0.13 * i);
            var arm = size * 0.30;
            marks.Children.Add(new Polyline
            {
                Points = { new Point(x, y), new Point(x + arm, y), new Point(x + arm, y + arm) },
                Stroke = new SolidColorBrush(Color.FromArgb(255, 255, 255, 255)),
                StrokeThickness = size * 0.075,
                StrokeStartLineCap = PenLineCap.Round,
                StrokeEndLineCap = PenLineCap.Round,
                StrokeLineJoin = PenLineJoin.Round,
                Opacity = 0.35 + 0.325 * i,
            });
        }
        tile.Children.Add(marks);
        holder.Children.Add(tile);
        return holder;
    }

    private void Add(Timeline animation, DependencyObject target, string property)
    {
        Storyboard.SetTarget(animation, target);
        Storyboard.SetTargetProperty(animation, property);
        _ringStory.Children.Add(animation);
    }

    /// <summary>One step: a node on the line, what the agent is doing, and on what.</summary>
    private sealed class Row
    {
        private const double NodeTop = 10;
        public readonly Grid Root;
        private readonly Grid _node = new() { Width = 20, Height = 20, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, NodeTop - 10, 0, 0) };
        private readonly Rectangle _line;
        private readonly TextBlock _title, _detail;
        private string _text;
        private bool _done;
        private readonly Stopwatch _took = Stopwatch.StartNew();
        private readonly TextBlock _time = new() { FontSize = 12.5, Foreground = Theme.B(Theme.Current.Text3), VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(10, 0, 0, 1) };
        private readonly Storyboard _pulse = new() { RepeatBehavior = RepeatBehavior.Forever };
        public readonly int Id;

        public Row(AgentStep step)
        {
            Id = step.Id;
            _text = step.Title;
            Root = new Grid { Height = RowHeight, ColumnSpacing = 16, Tag = this };
            Root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(20) });
            Root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            // The line runs through every row; on the step in progress it stops at the node.
            _line = new Rectangle { Width = 2, Height = NodeTop, VerticalAlignment = VerticalAlignment.Top, HorizontalAlignment = HorizontalAlignment.Center, Fill = Theme.B(Theme.Current.Border) };
            Root.Children.Add(_line);
            Root.Children.Add(_node);

            _title = new TextBlock
            {
                Text = _text + "…",
                FontSize = 15,
                FontWeight = FontWeights.SemiBold,
                Foreground = Theme.B(Theme.Current.Text1),
                TextTrimming = TextTrimming.CharacterEllipsis,
                TextWrapping = TextWrapping.NoWrap,
            };
            var words = new StackPanel { Spacing = 3 };
            // The title, then how long this step has taken: a long step visibly ticks instead of looking frozen.
            // The title takes what is left beside the time (a long one ends in "…"): sized to its text, it made the row
            // wider than the column, and WinUI clips an overflowing row to its bounds, cutting the dot's pulse on the left.
            var heading = new Grid { HorizontalAlignment = HorizontalAlignment.Left };
            heading.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            heading.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            SetColumn(_time, 1);
            heading.Children.Add(_title);
            heading.Children.Add(_time);
            words.Children.Add(heading);
            _detail = new TextBlock
            {
                FontSize = 12.5,
                Foreground = Theme.B(Theme.Current.Text3),
                TextTrimming = TextTrimming.CharacterEllipsis,
                TextWrapping = TextWrapping.NoWrap,
            };
            words.Children.Add(_detail);
            Update(step);
            SetColumn(words, 1);
            Root.Children.Add(words);

            var halo = new Ellipse { Width = 14, Height = 14, Fill = Theme.B(Theme.Current.Accent), Opacity = 0, RenderTransformOrigin = new Point(0.5, 0.5), RenderTransform = new ScaleTransform() };
            var dot = new Ellipse { Width = 14, Height = 14, Fill = Theme.B(Theme.Current.Accent), Stroke = Theme.B(Theme.Current.Accent, 0x55), StrokeThickness = 3 };
            _node.Children.Add(halo);
            _node.Children.Add(dot);
            var loop = new Duration(TimeSpan.FromMilliseconds(1600));
            foreach (var axis in new[] { "ScaleX", "ScaleY" })
            {
                var grow = new DoubleAnimation { From = 1, To = 2.2, Duration = loop };
                Storyboard.SetTarget(grow, halo.RenderTransform);
                Storyboard.SetTargetProperty(grow, axis);
                _pulse.Children.Add(grow);
            }
            var fade = new DoubleAnimation { From = 0.5, To = 0, Duration = loop };
            Storyboard.SetTarget(fade, halo);
            Storyboard.SetTargetProperty(fade, "Opacity");
            _pulse.Children.Add(fade);
            Root.Loaded += (_, _) => Pulse();
        }

        public void Pulse()
        {
            if (_line.Height == RowHeight || !Motion) return;
            _pulse.Begin();
        }

        /// <summary>The same step again, now with what it works on.</summary>
        public void Update(AgentStep step)
        {
            _text = step.Title;
            _title.Text = _done ? _text : _text + "…";
            _detail.Text = step.Detail;
            _detail.Visibility = step.Detail.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        /// <summary>Shows the time spent so far, once it is long enough to matter.</summary>
        public void Tick()
        {
            var t = _took.Elapsed;
            _time.Text = t.TotalSeconds < 3 ? "" : t.TotalMinutes < 1 ? $"{(int)t.TotalSeconds}s" : $"{(int)t.TotalMinutes}:{t.Seconds:00}";
        }

        public void Done()
        {
            Tick();
            _took.Stop();
            _done = true;
            _pulse.Stop();
            _line.Height = RowHeight;
            _title.Text = _text;
            _title.FontWeight = FontWeights.Medium;
            _title.Foreground = Theme.B(Theme.Current.Text2);
            _node.Children.Clear();
            _node.Children.Add(new Ellipse { Width = 20, Height = 20, Fill = Theme.B(Theme.Current.Card2) });
            _node.Children.Add(new FontIcon { Glyph = "", FontSize = 10, FontWeight = FontWeights.Bold, Foreground = Theme.B(Theme.Current.Text2) });
        }
    }
}
