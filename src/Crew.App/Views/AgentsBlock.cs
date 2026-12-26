using Crew.App.Services;
using Crew.Core.Ai;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace Crew.App.Views;

/// <summary>
/// The agents that help with an answer (Ask Claude): "3 agents · 1 done" over a row for each, with its time and what it's
/// on now. A click on a row opens its steps and what it reported back. Open while they work; over a finished answer
/// it's one line, which a click opens. A row is built once, when its agent starts, and changed in place.
/// </summary>
internal sealed class AgentsBlock
{
    private readonly TextBlock _title = new() { FontSize = 13, FontWeight = FontWeights.SemiBold }, _note = new() { FontSize = 12, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
    private readonly FontIcon _chevron = new() { FontSize = 10, VerticalAlignment = VerticalAlignment.Center };
    private readonly StackPanel _list = new() { Spacing = 2, Padding = new Thickness(5, 6, 5, 6) };
    private readonly Border _body;
    private readonly List<Row> _rows = [];
    private readonly DispatcherTimer _clock = new() { Interval = TimeSpan.FromSeconds(1) };
    private AgentRuns _runs = new();
    private bool? _open;
    private bool _working;

    public Border Root { get; }

    public AgentsBlock()
    {
        var p = Theme.Current;
        _title.Foreground = Theme.B(p.Text1);
        _note.Foreground = _chevron.Foreground = Theme.B(p.Text3);
        var head = new Grid { ColumnSpacing = 8 };
        foreach (var w in new[] { GridLength.Auto, GridLength.Auto, new GridLength(1, GridUnitType.Star), GridLength.Auto }) head.ColumnDefinitions.Add(new ColumnDefinition { Width = w });
        var column = 0;
        foreach (var e in new FrameworkElement[] { Mark(p.Text2), _title, _note, _chevron })
        {
            Grid.SetColumn(e, column++);
            head.Children.Add(e);
        }
        var top = WindowHelpers.Pressable(new Border { Background = Theme.B(p.Card2, 0), CornerRadius = new CornerRadius(9), Padding = new Thickness(11, 9, 12, 9), Child = head },
            () => { _open = !IsOpen; Arrange(); });
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(top, "Agents");
        _body = new Border { BorderBrush = Theme.B(p.Border), BorderThickness = new Thickness(0, 1, 0, 0), Child = _list };
        Root = new Border
        {
            Background = Theme.B(p.Page),
            BorderBrush = Theme.B(p.Border),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10),
            Child = new StackPanel { Children = { top, _body } },
        };
        _clock.Tick += (_, _) => ShowTimes();
        // Not ticking for a page that isn't on screen.
        Root.Unloaded += (_, _) => _clock.Stop();
        Root.Loaded += (_, _) => { if (_runs.Running > 0) _clock.Start(); };
    }

    private bool IsOpen => _open ?? _working;

    /// <summary>Shows how the agents are now; <paramref name="working"/>: the answer is still on its way.</summary>
    public void Show(AgentRuns runs, bool working)
    {
        (_runs, _working) = (runs, working);
        for (var i = _rows.Count; i < runs.All.Count; i++)
        {
            var row = new Row(runs.All[i]);
            _rows.Add(row);
            _list.Children.Add(row.Root);
        }
        foreach (var row in _rows) row.Show();
        Arrange();
        if (runs.Running == 0) _clock.Stop();
        else if (Root.IsLoaded) _clock.Start();
    }

    private void Arrange()
    {
        _body.Visibility = IsOpen ? Visibility.Visible : Visibility.Collapsed;
        _chevron.Glyph = IsOpen ? "\uE70E" : "\uE70D";
        ShowTimes();
    }

    private void ShowTimes()
    {
        var all = _runs.All;
        int Count(string state) => all.Count(a => a.State == state);
        _title.Text = all.Count == 1 ? "1 agent" : $"{all.Count} agents";
        var parts = new List<string>();
        if (_working)
        {
            if (Count("done") is > 0 and var done) parts.Add($"{done} done");
        }
        else parts.Add(Took(_runs.Took(DateTimeOffset.Now)));
        if (Count("failed") is > 0 and var failed) parts.Add($"{failed} failed");
        if (Count("stopped") is > 0 and var stopped) parts.Add($"{stopped} stopped");
        _note.Text = string.Join(" \u00B7 ", parts);
        foreach (var row in _rows) row.ShowTime();
    }

    private static string Took(TimeSpan t) => t.TotalSeconds < 60 ? $"{Math.Max(1, (int)Math.Round(t.TotalSeconds))} s" : $"{(int)t.TotalMinutes} min {t.Seconds} s";

    /// <summary>One that splits its work into three: the agents' icon (here and on the limit in the ask box).</summary>
    public static FrameworkElement Mark(string colour) => new Microsoft.UI.Xaml.Shapes.Path
    {
        Data = (Geometry)Microsoft.UI.Xaml.Markup.XamlBindingHelper.ConvertValue(typeof(Geometry),
            "M1,8 A2,2 0 1 0 5,8 A2,2 0 1 0 1,8 M11,3 A1.7,1.7 0 1 0 14.4,3 A1.7,1.7 0 1 0 11,3 M11,8 A1.7,1.7 0 1 0 14.4,8 A1.7,1.7 0 1 0 11,8 M11,13 A1.7,1.7 0 1 0 14.4,13 A1.7,1.7 0 1 0 11,13 " +
            "M5,8 L11,8 M4.6,7 C7,6.5 8,3 11,3 M4.6,9 C7,9.5 8,13 11,13"),
        Stroke = Theme.B(colour),
        StrokeThickness = 1.2,
        Width = 16,
        Height = 16,
        VerticalAlignment = VerticalAlignment.Center,
    };

    /// <summary>One agent: how it is, its name, its time, and what it's on, or why it failed. A click opens all it did and said.</summary>
    private sealed class Row
    {
        private readonly AgentRun _agent;
        private readonly Grid _mark = new() { Width = 14, Height = 18, VerticalAlignment = VerticalAlignment.Top };
        private readonly TextBlock _title, _time, _step;
        private readonly StackPanel _detail = new() { Spacing = 4, Margin = new Thickness(22, 6, 0, 4), Visibility = Visibility.Collapsed };
        private readonly StackPanel _steps = new() { Spacing = 4 };
        private readonly StackPanel _report = new() { Spacing = 6, Visibility = Visibility.Collapsed };
        private readonly Border _said = new();
        private string? _state, _reported;
        private bool _open;

        public Border Root { get; }

        public Row(AgentRun agent)
        {
            var p = Theme.Current;
            _agent = agent;
            _title = new TextBlock { Text = agent.Title, FontSize = 13, TextTrimming = TextTrimming.CharacterEllipsis };
            _time = new TextBlock { FontSize = 11.5, Foreground = Theme.B(p.Text3), Margin = new Thickness(0, 1, 0, 0) };
            _step = new TextBlock { FontSize = 12, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(22, 1, 0, 0) };
            var line = new Grid { ColumnSpacing = 8 };
            foreach (var w in new[] { GridLength.Auto, new GridLength(1, GridUnitType.Star), GridLength.Auto }) line.ColumnDefinitions.Add(new ColumnDefinition { Width = w });
            Grid.SetColumn(_title, 1);
            Grid.SetColumn(_time, 2);
            line.Children.Add(_mark);
            line.Children.Add(_title);
            line.Children.Add(_time);
            _report.Children.Add(new Border { Height = 1, Background = Theme.B(p.Border), Margin = new Thickness(0, 4, 0, 2) });
            _report.Children.Add(new TextBlock { Text = "Reported back", FontSize = 11, FontWeight = FontWeights.SemiBold, Foreground = Theme.B(p.Text3) });
            _report.Children.Add(_said);
            _detail.Children.Add(_steps);
            _detail.Children.Add(_report);
            var head = WindowHelpers.Pressable(new Border { Background = Theme.B(p.Card2, 0), CornerRadius = new CornerRadius(6), Child = new StackPanel { Children = { line, _step } } }, Toggle);
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(head, "Agent: " + agent.Title);
            Root = new Border { CornerRadius = new CornerRadius(8), Padding = new Thickness(6, 5, 7, 5), Child = new StackPanel { Children = { head, _detail } } };
        }

        private bool HasDetail => _agent.Steps.Count > 0 || _agent.Report is not null;

        private void Toggle()
        {
            if (!_open && !HasDetail) return; // nothing to show: its CLI doesn't say what it did
            _open = !_open;
            Root.Background = _open ? Theme.B(Theme.Current.Card) : null;
            Show();
        }

        public void Show()
        {
            var p = Theme.Current;
            if (_state != _agent.State)
            {
                _state = _agent.State;
                _mark.Children.Clear();
                _mark.Children.Add(_state switch
                {
                    "running" => new ProgressRing { Width = 13, Height = 13, MinWidth = 0, MinHeight = 0, IsActive = true, VerticalAlignment = VerticalAlignment.Center },
                    "done" => new FontIcon { Glyph = "\uE73E", FontSize = 12, Foreground = Theme.B(p.SuccessText) },
                    "stopped" => new FontIcon { Glyph = "\uE71A", FontSize = 11, Foreground = Theme.B(p.Text3) },
                    _ => new FontIcon { Glyph = "\uE711", FontSize = 11, Foreground = Theme.B(p.CriticalText) },
                });
                _title.FontWeight = _agent.IsRunning ? FontWeights.SemiBold : FontWeights.Normal;
                _title.Foreground = Theme.B(_state is "done" or "stopped" ? p.Text2 : p.Text1);
            }
            var failed = _state == "failed";
            var under = _open ? "" : failed ? FirstLine(_agent.Report) : _agent.IsRunning && _agent.Steps.Count > 0 ? FirstLine(Short(_agent.Steps[^1])) : "";
            _step.Text = under;
            _step.Foreground = Theme.B(failed ? p.CriticalText : p.Text3);
            _step.Visibility = under.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
            _detail.Visibility = _open ? Visibility.Visible : Visibility.Collapsed;
            if (_open)
            {
                for (var i = _steps.Children.Count; i < _agent.Steps.Count; i++) _steps.Children.Add(Step(_agent.Steps[i]));
                if (_agent.Report is { } report && report != _reported) _said.Child = RichText.Render(_reported = report, [], [], whole: true);
                _report.Visibility = _reported is null ? Visibility.Collapsed : Visibility.Visible;
            }
            ShowTime();
        }

        public void ShowTime()
        {
            var t = _agent.Took ?? DateTimeOffset.Now - _agent.Started;
            _time.Text = t.TotalHours >= 1 ? t.ToString(@"h\:mm\:ss") : t.ToString(@"m\:ss");
        }

        /// <summary>"Reading src/app.rs": the verb, then dimmer what it acts on.</summary>
        private static TextBlock Step(string step)
        {
            step = Short(step);
            var p = Theme.Current;
            var space = step.IndexOf(' ');
            var (verb, what) = space < 0 ? (step, "") : (step[..space], FirstLine(step[space..]));
            var line = new TextBlock { FontSize = 12, TextTrimming = TextTrimming.CharacterEllipsis, Foreground = Theme.B(p.Text3) };
            line.Inlines.Add(new Microsoft.UI.Xaml.Documents.Run { Text = verb, Foreground = Theme.B(p.Text2) });
            line.Inlines.Add(new Microsoft.UI.Xaml.Documents.Run { Text = what });
            return line;
        }

        /// <summary>A command without going to its folder first: "Running cd "C:/…/shop_web" && git log" is git log.</summary>
        private static string Short(string step) =>
            System.Text.RegularExpressions.Regex.Replace(step, @"^Running (cd|Set-Location) (""[^""]*""|'[^']*'|\S+)\s*(&&|;|\n)\s*(?=\S)", "Running ");

        private static string FirstLine(string? s)
        {
            if (s is null) return "";
            var end = s.IndexOf('\n');
            return end < 0 ? s : s[..end].TrimEnd() + " \u2026";
        }
    }
}
