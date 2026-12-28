using Crew.App.Services;
using Crew.Core.Ai;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using static Crew.App.Views.WindowHelpers;

namespace Crew.App.Views;

/// <summary>
/// The Agents panel (the bottom panel's, from its button in the sidebar): every agent at work now, whichever conversation
/// or repository it helps, those that need an answer first, each with Stop or Answer; beside them the picked one's question,
/// or its log and the files it changed. A row is built once, when its agent starts, and changed in place.
/// </summary>
internal sealed class AgentsPanel
{
    private readonly AgentsFeed _feed;
    private readonly Action<WorkingAgent, string, AgentChanges, AgentFile> _openFile;
    private readonly TextBlock _summary = new() { FontSize = 12.5, VerticalAlignment = VerticalAlignment.Center };
    private readonly Button _stopAll = CrewButton("", "Stop all");
    private readonly StackPanel _list = new() { Spacing = 2, Padding = new Thickness(8) };
    private readonly Grid _body = new();
    private readonly TextBlock _empty = new() { Text = "No agents are working", FontSize = 13, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
    private readonly Border _side = new();
    private readonly Dictionary<string, Row> _rows = [];
    private readonly DispatcherTimer _clock = new() { Interval = TimeSpan.FromSeconds(1) };
    /// <summary>The agent the person picked; without one, the first of the list shows.</summary>
    private string? _picked;
    private bool _shown;

    public Grid Root { get; } = new();

    public AgentsPanel(AgentsFeed feed, Action hide, Action<WorkingAgent, string, AgentChanges, AgentFile> openFile)
    {
        (_feed, _openFile) = (feed, openFile);
        var p = Theme.Current;
        _summary.Foreground = _empty.Foreground = Theme.B(p.Text2);
        _stopAll.Padding = new Thickness(12, 4, 12, 4);
        _stopAll.Click += async (_, _) => await StopAllAsync();
        var head = PanelHead.Bar(hide, PanelHead.Title("Agents"), _summary, null, _stopAll);

        _body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(3, GridUnitType.Star) });
        _body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(2, GridUnitType.Star) });
        _body.Children.Add(new ScrollViewer { Content = _list, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        _side.BorderBrush = Theme.B(p.Border);
        _side.BorderThickness = new Thickness(1, 0, 0, 0);
        Grid.SetColumn(_side, 1);
        _body.Children.Add(_side);

        Root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        Root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        Grid.SetRow(_body, 1);
        Grid.SetRow(_empty, 1);
        Root.Children.Add(head);
        Root.Children.Add(_body);
        Root.Children.Add(_empty);
        _clock.Tick += (_, _) => { foreach (var row in _rows.Values) row.Tick(); };
    }

    /// <summary>On screen or not: it only follows the agents while it is.</summary>
    public bool Shown
    {
        set
        {
            if (_shown == value) return;
            _shown = _feed.Open = value;
            if (value) { Show(); _clock.Start(); }
            else _clock.Stop();
        }
    }

    public void Show()
    {
        if (!_shown) return;
        var all = _feed.All;
        foreach (var gone in _rows.Keys.Except(all.Select(a => a.Key)).ToList())
        {
            _list.Children.Remove(_rows[gone].Root);
            _rows.Remove(gone);
        }
        for (var i = 0; i < all.Count; i++)
        {
            if (!_rows.TryGetValue(all[i].Key, out var row) || !ReferenceEquals(row.Agent, all[i]))
            {
                if (row is not null) _list.Children.Remove(row.Root);
                row = _rows[all[i].Key] = new Row(all[i], _feed.Relay, Pick, _openFile);
            }
            var at = _list.Children.IndexOf(row.Root);
            if (at != i)
            {
                if (at >= 0) _list.Children.RemoveAt(at);
                _list.Children.Insert(i, row.Root);
            }
            row.Show();
        }
        if (_picked is not null && !_rows.ContainsKey(_picked)) _picked = null;
        var shown = _picked ?? all.FirstOrDefault()?.Key;
        foreach (var (key, row) in _rows) row.Pick(key == shown);
        var side = shown is null ? null : _rows[shown].Side;
        if (!ReferenceEquals(_side.Child, side)) _side.Child = side;
        _summary.Text = WorkingAgents.Summary(all);
        _stopAll.Visibility = _body.Visibility = all.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        _empty.Visibility = all.Count > 0 ? Visibility.Collapsed : Visibility.Visible;
    }

    private void Pick(string key)
    {
        _picked = key;
        Show();
    }

    private async Task StopAllAsync()
    {
        var all = _feed.All;
        if (all.Count == 0) return;
        var (question, note) = WorkingAgents.StopAllWords(all);
        if (!await InlineConfirm.AtAsync(_stopAll, question, "Stop", note, [.. all.Select(a => $"{a.Name} \u00B7 {a.Where}")], glyph: "\uE71A")) return;
        // Those it asked about: one that started meanwhile isn't stopped. A conversation once, not once an agent.
        var stops = all.Where(a => a.StopAll is not null).DistinctBy(a => a.Conversation).Select(a => a.StopAll!()).Concat(all.Where(a => a.StopAll is null && a.Stop is not null).Select(a => a.Stop!())).ToList();
        if ((await Task.WhenAll(stops)).Count(s => !s) is > 0 and var left) Toast(Root, left == 1 ? "1 agent couldn't be stopped" : $"{left} agents couldn't be stopped", error: true);
    }

    /// <summary>An agent's row, and what shows beside the list while it's picked.</summary>
    private sealed class Row
    {
        private readonly TextBlock _doing, _time, _whereText;
        private readonly Border _dot;
        private readonly Button _act = CrewButton("", "Stop"), _answer = CrewButton("", "Answer", primary: true);
        private readonly Border _fill;
        private readonly AgentDetail _detail;
        private readonly AgentQuestion _question;
        private readonly TextBlock _sideTitle, _sideNote;
        private readonly TextBlock _beforeTitle = new() { Text = "Before this", FontSize = 12, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 12, 0, 0) };
        private readonly StackPanel _before = new() { Spacing = 6 };
        private RelayQuestion? _asked;
        private bool _picked;

        public WorkingAgent Agent { get; }
        public Grid Root { get; }
        public ScrollViewer Side { get; }

        public Row(WorkingAgent agent, IRelay relay, Action<string> pick, Action<WorkingAgent, string, AgentChanges, AgentFile> openFile)
        {
            Agent = agent;
            var p = Theme.Current;
            var run = agent.Run;
            var model = RelayAgentCli.PlainName(run.Model ?? "");
            var who = string.Join(" \u00B7 ", new[] { run.Role, model }.Where(s => s is { Length: > 0 }));

            // An initial for one with a name; the agents' icon for one Relay only has a task for.
            var circle = new Border
            {
                Width = 32, Height = 32, CornerRadius = new CornerRadius(16), Background = Theme.B(p.Border),
                Child = run.Name is { Length: > 0 } name
                    ? new TextBlock { Text = name[..1].ToUpperInvariant(), FontSize = 13.5, FontWeight = FontWeights.SemiBold, Foreground = Theme.B(p.Text1), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center }
                    : new FontIcon { Glyph = "\uE99A", FontSize = 14, Foreground = Theme.B(p.Text1) },
            };
            _dot = new Border { Width = 13, Height = 13, CornerRadius = new CornerRadius(6.5), BorderThickness = new Thickness(2), HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 0, -2, -2) };
            var avatar = new Grid { Width = 32, Height = 32, Children = { circle, _dot } };

            static TextBlock Line(double size, string colour) => new() { FontSize = size, Foreground = Theme.B(colour), TextTrimming = TextTrimming.CharacterEllipsis, MaxLines = 1 };
            static StackPanel Two(FrameworkElement top, FrameworkElement under) => new() { Spacing = 2, VerticalAlignment = VerticalAlignment.Center, Children = { top, under } };
            var title = Line(13.5, p.Text1);
            title.Text = agent.Name;
            title.FontWeight = FontWeights.SemiBold;
            var part = Line(12.5, p.Text2);
            part.Text = who;
            _doing = Line(13, p.Text1);
            _whereText = Line(12.5, p.Text2);
            FrameworkElement where = _whereText;
            if (agent.Open is { } open)
            {
                var link = new Button { Content = _whereText, Padding = new Thickness(0), MinHeight = 0, MinWidth = 0, BorderThickness = new Thickness(0), HorizontalAlignment = HorizontalAlignment.Left };
                var clear = Theme.B(p.Card2, 0);
                Paint(link, clear, clear, clear, Theme.B(p.Text2), Theme.B(p.AccentText), clear, clear);
                _whereText.ClearValue(TextBlock.ForegroundProperty); // the button's: the accent under the pointer
                AutomationProperties.SetName(link, "Open the conversation");
                link.Click += (_, _) => open();
                where = link;
            }
            _time = Line(12.5, p.Text2);
            _time.VerticalAlignment = VerticalAlignment.Center;
            _time.HorizontalAlignment = HorizontalAlignment.Right;
            _act.Padding = _answer.Padding = new Thickness(12, 4, 12, 4);
            _act.HorizontalAlignment = _answer.HorizontalAlignment = HorizontalAlignment.Right;
            AutomationProperties.SetName(_act, "Stop: " + agent.Name);
            AutomationProperties.SetName(_answer, "Answer: " + agent.Name);
            _answer.Click += (_, _) => pick(agent.Key);
            _act.Click += async (_, _) =>
            {
                if (agent.Stop is not { } stop) return;
                _act.IsEnabled = false; // until it leaves the list, or it couldn't
                if (!await stop()) _act.IsEnabled = true;
            };

            var line = new Grid { ColumnSpacing = 14 };
            foreach (var w in new[] { GridLength.Auto, new GridLength(2, GridUnitType.Star), new GridLength(3, GridUnitType.Star), new GridLength(70), new GridLength(84) }) line.ColumnDefinitions.Add(new ColumnDefinition { Width = w });
            var column = 0;
            foreach (var e in new FrameworkElement[] { avatar, Two(title, part), Two(_doing, where), _time, new Grid { Children = { _act, _answer } } })
            {
                Grid.SetColumn(e, column++);
                line.Children.Add(e);
            }
            _fill = new Border { CornerRadius = new CornerRadius(6), Background = Theme.B(p.Card2), Opacity = 0 };
            var card = Pressable(new Border { Background = Theme.B(p.Card2, 0), CornerRadius = new CornerRadius(6), Padding = new Thickness(14, 9, 12, 9), Child = line }, () => pick(agent.Key));
            AutomationProperties.SetName(card, "Agent: " + agent.Name);
            Root = new Grid { Children = { _fill, card } };

            _detail = new AgentDetail(run, relay, (by, changes, file) => openFile(agent, by, changes, file)) { Root = { Margin = new Thickness(0, 6, 0, 0) } };
            _question = new AgentQuestion(relay);
            _sideTitle = Line(14, p.Text1);
            _sideTitle.FontWeight = FontWeights.SemiBold;
            _sideNote = Line(12.5, p.Text2);
            _sideNote.MaxLines = 2;
            _sideNote.TextWrapping = TextWrapping.Wrap;
            _beforeTitle.Foreground = Theme.B(p.Text2);
            Side = new ScrollViewer
            {
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                Content = new StackPanel { Spacing = 6, Padding = new Thickness(22, 16, 20, 16), Children = { _sideTitle, _sideNote, _question.Root, _beforeTitle, _before, _detail.Root } },
            };
            _question.Root.Margin = new Thickness(0, 8, 0, 0);
        }

        public void Pick(bool on)
        {
            if (_picked == on) return;
            _picked = on;
            _fill.Opacity = on ? 1 : 0;
            Show();
        }

        public void Show()
        {
            var p = Theme.Current;
            var asks = Agent.Asks;
            _dot.Background = Theme.B(asks ? p.Warning : p.Success);
            _dot.BorderBrush = Theme.B(_picked ? p.Card2 : p.Card);
            _doing.Text = Agent.Doing;
            _doing.Foreground = Theme.B(asks ? p.WarningText : p.Text1);
            _whereText.Text = Agent.Where;
            _answer.Visibility = asks ? Visibility.Visible : Visibility.Collapsed;
            _act.Visibility = !asks && Agent.Stop is not null ? Visibility.Visible : Visibility.Collapsed;
            Tick();
            if (!_picked) { if (_detail.On) _detail.On = false; return; }

            _sideTitle.Text = asks ? $"{Agent.Name} needs you" : Agent.Name;
            _sideNote.Text = asks ? "It can't go on until you answer" : Agent.Run.Name is null ? Agent.Where : Agent.Run.Title;
            _question.Show(Agent.Run.Task, Agent.Run.Asks);
            if (!ReferenceEquals(_asked, Agent.Run.Asks))
            {
                _asked = Agent.Run.Asks;
                _before.Children.Clear();
                foreach (var step in Agent.Run.Steps.TakeLast(3)) _before.Children.Add(Did(new WorkStep(step, default).Title));
            }
            _beforeTitle.Visibility = _before.Visibility = asks && _before.Children.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            if (_detail.On == asks) _detail.On = !asks; else _detail.Show();
        }

        /// <summary>Something it did before it asked.</summary>
        private static StackPanel Did(string step) => new()
        {
            Orientation = Orientation.Horizontal,
            Spacing = 10,
            Children =
            {
                new FontIcon { Glyph = "\uE73E", FontSize = 12, Foreground = Theme.B(Theme.Current.SuccessText) },
                new TextBlock { Text = step, FontSize = 13, Foreground = Theme.B(Theme.Current.Text1) },
            },
        };

        public void Tick()
        {
            var t = DateTimeOffset.Now - Agent.Run.Started;
            _time.Text = t.TotalSeconds < 60 ? $"{Math.Max(0, (int)t.TotalSeconds)} s" : t.TotalHours < 1 ? $"{(int)t.TotalMinutes} min" : $"{(int)t.TotalHours} h {t.Minutes} min";
            if (_picked) _detail.Tick();
        }
    }
}
