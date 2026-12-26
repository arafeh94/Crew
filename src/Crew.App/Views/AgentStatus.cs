using Crew.App.Services;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.UI.Xaml.Shapes;

namespace Crew.App.Views;

/// <summary>
/// What an agent is doing, in its conversation right under the last message (design T1): its name, the steps it took
/// (quiet, with a tick), the one it's on (bold, a pulsing dot), and how long it has been at it with the model. Once the
/// answer is being written the steps fold into "N steps", which opens them. One row per step, built when the step
/// comes and kept; hidden once it's done. A step is one line: a click opens a long command whole. The page tells it each step and what it's on.
/// </summary>
internal sealed class AgentStatus
{
    /// <summary>Steps shown before the older ones fold into "N steps".</summary>
    private const int Shown = 5;

    private readonly TextBlock _name;
    private readonly StackPanel _done = new() { Spacing = 6 };
    private readonly Button _fold;
    private readonly TextBlock _foldText = new() { FontSize = 12.5 };
    private readonly FontIcon _foldIcon = new() { Glyph = "\uE76C", FontSize = 9 };
    private readonly TextBlock _label = new() { FontSize = 13.5, FontWeight = FontWeights.SemiBold };
    private readonly TextBlock _detail = new() { FontSize = 13 };
    private readonly StepLine _current;
    private readonly TextBlock _meta = new() { FontSize = 11.5, Margin = new Thickness(20, 0, 0, 0) };
    private readonly DispatcherTimer _clock = new() { Interval = TimeSpan.FromSeconds(1) };
    private readonly Storyboard _pulse = new();
    private readonly List<FrameworkElement> _rows = [];
    private IReadOnlyList<string> _steps = [];
    private DateTimeOffset _started;
    private string? _by;
    private bool _writing, _open;

    public StackPanel Root { get; }

    public AgentStatus()
    {
        var p = Theme.Current;
        _name = new TextBlock { Text = "CLAUDE", FontSize = 10, FontWeight = FontWeights.SemiBold, CharacterSpacing = 100, Foreground = Theme.B(p.Text3) };
        _label.Foreground = Theme.B(p.Text1);
        _detail.Foreground = Theme.B(p.Text2);
        _meta.Foreground = Theme.B(p.Text3);
        _foldText.Foreground = _foldIcon.Foreground = Theme.B(p.Text3);
        _fold = WindowHelpers.CrewButton("", "", text: true);
        _fold.Content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Children = { Tick(), _foldText, _foldIcon } };
        _fold.HorizontalAlignment = HorizontalAlignment.Left;
        _fold.Padding = new Thickness(0, 2, 6, 2);
        _fold.Click += (_, _) => { _open = !_open; Arrange(); };

        var dot = new Ellipse { Width = 8, Height = 8, Fill = Theme.B(p.AccentText), VerticalAlignment = VerticalAlignment.Center };
        var fade = new DoubleAnimation { From = 1, To = 0.25, Duration = TimeSpan.FromMilliseconds(800), AutoReverse = true, RepeatBehavior = RepeatBehavior.Forever };
        Storyboard.SetTarget(fade, dot);
        Storyboard.SetTargetProperty(fade, "Opacity");
        _pulse.Children.Add(fade);
        _current = new StepLine(dot, _label, _detail);

        Root = new StackPanel { Spacing = 6, Visibility = Visibility.Collapsed, Children = { _name, _fold, _done, _current.Root, _meta } };
        _clock.Tick += (_, _) => ShowClock();
        // Not ticking or pulsing for a page that isn't on screen.
        Root.Unloaded += (_, _) => { _clock.Stop(); _pulse.Stop(); };
        Root.Loaded += (_, _) => { if (Root.Visibility == Visibility.Visible) { _clock.Start(); _pulse.Begin(); } };
    }

    /// <summary>
    /// It works: since <paramref name="since"/>, by <paramref name="by"/> (the model), on this. <paramref name="steps"/>:
    /// the steps it took so far, oldest first (the last is the one it's on while it's still "Thinking"); "Writing" folds them.
    /// </summary>
    /// <param name="named">What it said stands over this under its name already.</param>
    public void Show(string label, string detail, DateTimeOffset since, string? by, IReadOnlyList<string> steps, bool named = false)
    {
        (_started, _by) = (since, by);
        _writing = label == "Writing";
        // A list that isn't the one shown, grown, is another run's: its rows start over (a few, at most once a thread switch).
        if (!ReferenceEquals(steps, _steps) || steps.Count < _rows.Count)
        {
            _done.Children.Clear();
            _rows.Clear();
            _open = false;
        }
        _steps = steps;
        var onStep = label == "Thinking" && steps.Count > 0;
        var done = onStep ? steps.Count - 1 : steps.Count;
        for (var i = _rows.Count; i < done; i++)
        {
            var p = Theme.Current;
            var line = new StepLine(Tick(), new TextBlock { FontSize = 13, Foreground = Theme.B(p.Text3) },
                new TextBlock { FontSize = 12.5, Foreground = Theme.B(p.Text3) });
            var (verb, what) = Split(steps[i]);
            line.Set(verb, what);
            _rows.Add(line.Root);
            _done.Children.Add(line.Root);
        }
        var (now, on) = onStep ? Split(steps[^1]) : (label, detail);
        _current.Set(now, on);
        _name.Visibility = _writing || named ? Visibility.Collapsed : Visibility.Visible; // the answer above it carries the name
        Arrange();
        Root.Visibility = Visibility.Visible;
        ShowClock();
        _clock.Start();
        _pulse.Begin();
    }

    public void Hide()
    {
        _clock.Stop();
        _pulse.Stop();
        Root.Visibility = Visibility.Collapsed;
    }

    /// <summary>Which step rows show: the last few while it works, none once it writes, all when "N steps" is open.</summary>
    private void Arrange()
    {
        var keep = _open ? _rows.Count : _writing ? 0 : Shown;
        for (var i = 0; i < _rows.Count; i++) _rows[i].Visibility = i >= _rows.Count - keep ? Visibility.Visible : Visibility.Collapsed;
        var hidden = _rows.Count - Math.Min(keep, _rows.Count);
        _fold.Visibility = _rows.Count > 0 && (hidden > 0 || _open) ? Visibility.Visible : Visibility.Collapsed;
        _foldText.Text = _rows.Count == 1 ? "1 step" : $"{_rows.Count} steps";
        _foldIcon.Glyph = _open ? "\uE70D" : "\uE76C";
        _done.Visibility = _rows.Count - hidden > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private static FontIcon Tick() => new() { Glyph = "\uE73E", FontSize = 11, Foreground = Theme.B(Theme.Current.Text3), VerticalAlignment = VerticalAlignment.Center };

    /// <summary>"Reading src/app.rs" → ("Reading", "src/app.rs"): the verb, and what it acts on.</summary>
    private static (string Verb, string What) Split(string step)
    {
        var space = step.IndexOf(' ');
        return space < 0 ? (step, "") : (step[..space], step[(space + 1)..]);
    }

    private void ShowClock()
    {
        var t = DateTimeOffset.Now - _started;
        var time = t.TotalHours >= 1 ? t.ToString(@"h\:mm\:ss") : t.ToString(@"m\:ss");
        _meta.Text = string.Join(" · ", new[] { time, _by }.Where(x => !string.IsNullOrEmpty(x)));
    }

    /// <summary>
    /// A step's row: its mark, the verb and what it acts on, cut to one line. A click shows all of it (a long command,
    /// every line of a script) and another folds it; the right-click menu copies it.
    /// </summary>
    private sealed class StepLine
    {
        private readonly TextBlock _verb, _what;
        private string _full = "";
        private bool _open;

        public Border Root { get; }

        public StepLine(FrameworkElement mark, TextBlock verb, TextBlock what)
        {
            (_verb, _what) = (verb, what);
            _what.TextTrimming = TextTrimming.CharacterEllipsis;
            var row = new Grid { ColumnSpacing = 8 };
            foreach (var w in new[] { new GridLength(12), GridLength.Auto, new GridLength(1, GridUnitType.Star) })
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = w });
            // The mark stays by the first line when the row is open.
            row.Children.Add(new Grid { Height = 18, VerticalAlignment = VerticalAlignment.Top, Children = { mark } });
            Grid.SetColumn(_verb, 1);
            Grid.SetColumn(_what, 2);
            row.Children.Add(_verb);
            row.Children.Add(_what);
            Root = WindowHelpers.Pressable(new Border { Background = Theme.B(Theme.Current.Card2, 0), CornerRadius = new CornerRadius(4), Child = row },
                () => { _open = !_open; Draw(); });
            var menu = new MenuFlyout();
            menu.Items.Add(WindowHelpers.MenuItem("Copy", "\uE8C8", () => WindowHelpers.CopyText(_full)));
            Root.ContextFlyout = menu;
        }

        public void Set(string verb, string what)
        {
            if (_verb.Text == verb && _full == what) return; // the same step: open stays open
            (_verb.Text, _full, _open) = (verb, what, false);
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(Root, $"{verb} {what}".Trim());
            Draw();
        }

        private void Draw()
        {
            var end = _full.IndexOf('\n');
            _what.Text = _open || end < 0 ? _full : _full[..end].TrimEnd() + " …";
            _what.TextWrapping = _open ? TextWrapping.Wrap : TextWrapping.NoWrap;
        }
    }
}
