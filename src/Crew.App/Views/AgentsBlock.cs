using Crew.App.Services;
using Crew.Core.Ai;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace Crew.App.Views;

/// <summary>
/// The agents that help with an answer (Ask Claude): "3 agents · 1 done" over a row for each, with its time, what it's
/// on now (or for how long nothing happened) and a button that stops it alone. A click on a row opens its steps and what it reported back. Open while they work; over a finished answer
/// it's one line, which a click opens. A row is built once, when its agent starts, and changed in place. An open row has
/// its log and the files it changed (GitPage opens their diffs); one that waits for a permission shows what it wants to
/// do, with the answers under it.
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

    private readonly IRelay? _relay;
    private readonly Action<string, AgentChanges, AgentFile>? _openFile;
    private readonly Border _head;
    private readonly AgentQuestion _own;

    /// <param name="relay">Stops and answers its agents, and has their logs and changes. None: only what the answer kept.</param>
    /// <param name="openFile">Shows the diff of a file an agent (by its name) changed.</param>
    public AgentsBlock(IRelay? relay = null, Action<string, AgentChanges, AgentFile>? openFile = null)
    {
        (_relay, _openFile) = (relay, openFile);
        _own = new AgentQuestion(relay) { Root = { Margin = new Thickness(12, 10, 12, 12) } };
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
        var top = _head = WindowHelpers.Pressable(new Border { Background = Theme.B(p.Card2, 0), CornerRadius = new CornerRadius(9), Padding = new Thickness(11, 9, 12, 9), Child = head },
            () => { _open = !IsOpen; Arrange(); });
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(top, "Agents");
        _body = new Border { BorderBrush = Theme.B(p.Border), BorderThickness = new Thickness(0, 1, 0, 0), Child = _list };
        Root = new Border
        {
            Background = Theme.B(p.Page),
            BorderBrush = Theme.B(p.Border),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10),
            Child = new StackPanel { Children = { _own.Root, top, _body } },
        };
        _clock.Tick += (_, _) => ShowTimes();
        // Not ticking for a page that isn't on screen.
        Root.Unloaded += (_, _) => _clock.Stop();
        Root.Loaded += (_, _) => { if (_runs.Running > 0) _clock.Start(); };
    }

    private bool IsOpen => _rows.Count > 0 && (_open ?? _working);

    /// <summary>Shows how the agents are now; <paramref name="working"/>: the answer is still on its way.</summary>
    public void Show(AgentRuns runs, bool working)
    {
        (_runs, _working) = (runs, working);
        for (var i = _rows.Count; i < runs.All.Count; i++)
        {
            var row = new Row(runs.All[i], _relay, _openFile);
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
        _own.Show(_runs.Task, _runs.Asks, "Claude");
        _head.Visibility = _rows.Count > 0 ? Visibility.Visible : Visibility.Collapsed; // the asked model's own question alone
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
        var waits = _runs.Waits is { Length: > 0 } who ? $"{who} is waiting for you" : null;
        _note.Text = waits ?? string.Join(" \u00B7 ", parts);
        _note.Foreground = Theme.B(waits is null ? Theme.Current.Text3 : Theme.Current.WarningText);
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
        private readonly TextBlock? _role, _model;
        private readonly AgentDetail _detail;
        private string? _state;
        private readonly Button? _stop;
        private readonly AgentQuestion _question;

        public Border Root { get; }

        public Row(AgentRun agent, IRelay? relay, Action<string, AgentChanges, AgentFile>? openFile)
        {
            _detail = new AgentDetail(agent, relay, openFile) { Root = { Margin = new Thickness(22, 6, 0, 4) } };
            _question = new AgentQuestion(relay) { Root = { Margin = new Thickness(22, 4, 0, 6) } };
            var p = Theme.Current;
            _agent = agent;
            _title = new TextBlock { Text = agent.Name ?? agent.Title, FontSize = 13, TextTrimming = TextTrimming.CharacterEllipsis };
            _time = new TextBlock { FontSize = 11.5, Foreground = Theme.B(p.Text3), Margin = new Thickness(0, 1, 0, 0) };
            _step = new TextBlock { FontSize = 12, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(22, 1, 0, 0) };
            var line = new Grid { ColumnSpacing = 8 };
            foreach (var w in new[] { GridLength.Auto, new GridLength(1, GridUnitType.Star), GridLength.Auto }) line.ColumnDefinitions.Add(new ColumnDefinition { Width = w });
            // A named one: "Maya Researcher", and the model it runs on before its time; its part is on the line under it.
            FrameworkElement who = _title, when = _time;
            if (agent.Name is not null)
            {
                _role = new TextBlock { Text = agent.Role ?? "", FontSize = 13, Foreground = Theme.B(p.Text2), TextTrimming = TextTrimming.CharacterEllipsis };
                _model = new TextBlock { Text = RelayAgentCli.PlainName(agent.Model ?? ""), FontSize = 12, Foreground = Theme.B(p.Text3), MaxWidth = 170, TextTrimming = TextTrimming.CharacterEllipsis };
                var both = new Grid { ColumnSpacing = 7 };
                both.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                both.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                Grid.SetColumn(_role, 1);
                both.Children.Add(_title);
                both.Children.Add(_role);
                who = both;
                when = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, Children = { _model, _time } };
            }
            Grid.SetColumn(who, 1);
            Grid.SetColumn(when, 2);
            line.Children.Add(_mark);
            line.Children.Add(who);
            line.Children.Add(when);
            var head = WindowHelpers.Pressable(new Border { Background = Theme.B(p.Card2, 0), CornerRadius = new CornerRadius(6), Child = new StackPanel { Children = { line, _step } } }, Toggle);
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(head, "Agent: " + (agent.Name is null ? agent.Title : $"{agent.Name}, {agent.Role}: {agent.Title}"));
            head.Margin = new Thickness(0, 2, 0, 2);
            var top = new Grid();
            top.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            top.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            top.Children.Add(head);
            if (relay is not null && agent is { CanStop: true, IsRunning: true })
            {
                _stop = WindowHelpers.ToolButton(new Microsoft.UI.Xaml.Shapes.Rectangle { Width = 9, Height = 9, RadiusX = 1.5, RadiusY = 1.5, Fill = Theme.B(p.Text1) }, "Stop: " + (agent.Name ?? agent.Title), 24);
                _stop.Background = Theme.B(p.Card2);
                _stop.BorderBrush = Theme.B(p.Border);
                _stop.BorderThickness = new Thickness(1);
                _stop.VerticalAlignment = VerticalAlignment.Top;
                _stop.Margin = new Thickness(8, 0, 0, 0);
                _stop.Click += async (_, _) =>
                {
                    _stop.IsEnabled = false; // until its end comes, or it couldn't
                    if (!await relay.StopAgentAsync(agent.Id, CancellationToken.None)) _stop.IsEnabled = true;
                };
                Grid.SetColumn(_stop, 1);
                top.Children.Add(_stop);
            }
            Root = new Border { CornerRadius = new CornerRadius(8), Padding = new Thickness(6, 3, 7, 3), Child = new StackPanel { Children = { top, _question.Root, _detail.Root } } };
        }

        private void Toggle()
        {
            if (!_detail.On && !_detail.Any) return; // nothing to show: its CLI doesn't say what it did
            _detail.On = !_detail.On;
            Root.Background = _detail.On ? Theme.B(Theme.Current.Card) : null;
            Show();
        }

        public void Show()
        {
            var p = Theme.Current;
            var state = _agent.Asks is null ? _agent.State : "asks";
            if (_state != state)
            {
                if (state is not ("running" or "asks")) _detail.Ended();
                _state = state;
                _mark.Children.Clear();
                _mark.Children.Add(_state switch
                {
                    "asks" => new FontIcon { Glyph = "\uE814", FontSize = 14, Foreground = Theme.B(p.WarningText) },
                    "running" => new ProgressRing { Width = 13, Height = 13, MinWidth = 0, MinHeight = 0, IsActive = true, VerticalAlignment = VerticalAlignment.Center },
                    "done" => new FontIcon { Glyph = "\uE73E", FontSize = 12, Foreground = Theme.B(p.SuccessText) },
                    "stopped" => new FontIcon { Glyph = "\uE71A", FontSize = 11, Foreground = Theme.B(p.Text3) },
                    _ => new FontIcon { Glyph = "\uE711", FontSize = 11, Foreground = Theme.B(p.CriticalText) },
                });
                if (_stop is not null) _stop.Visibility = _agent.IsRunning ? Visibility.Visible : Visibility.Collapsed;
                _title.FontWeight = _agent.IsRunning || _agent.Name is not null ? FontWeights.SemiBold : FontWeights.Normal;
                _title.Foreground = Theme.B(_state is "done" or "stopped" ? p.Text2 : p.Text1);
            }
            _question.Show(_agent.Task, _agent.Asks);
            _detail.Show();
            ShowTime();
        }

        public void ShowTime()
        {
            var t = _agent.Took ?? DateTimeOffset.Now - _agent.Started;
            _time.Text = t.TotalHours >= 1 ? t.ToString(@"h\:mm\:ss") : t.ToString(@"m\:ss");
            ShowUnder();
        }

        /// <summary>The line under its name: what it's on, for how long nothing happened, or why it failed.</summary>
        private void ShowUnder()
        {
            var p = Theme.Current;
            _detail.Tick();
            var failed = _state == "failed";
            var quiet = _agent.Quiet(DateTimeOffset.Now);
            var on = _agent.IsRunning && _agent.Steps.Count > 0 && !_detail.On ? new WorkStep(_agent.Steps[^1], default).Title : "";
            var under = quiet is { } q ? $"No progress for {(int)q.TotalMinutes} min" + (on.Length > 0 ? " \u00B7 " + on : "")
                : failed && !_detail.On ? FirstLine(_agent.Report) : on;
            if (_agent.Name is not null) under = under.Length > 0 && under != _agent.Title ? $"{_agent.Title} \u00B7 {under}" : _agent.Title;
            if (_step.Text != under) _step.Text = under;
            _step.Foreground = Theme.B(failed ? p.CriticalText : quiet is not null ? p.WarningText : p.Text3);
            _step.Visibility = under.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        private static string FirstLine(string? s)
        {
            if (s is null) return "";
            var end = s.IndexOf('\n');
            return end < 0 ? s : s[..end].TrimEnd() + " \u2026";
        }
    }
}
