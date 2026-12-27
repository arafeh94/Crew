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
    private readonly Question _own;

    /// <param name="relay">Stops and answers its agents, and has their logs and changes. None: only what the answer kept.</param>
    /// <param name="openFile">Shows the diff of a file an agent (by its name) changed.</param>
    public AgentsBlock(IRelay? relay = null, Action<string, AgentChanges, AgentFile>? openFile = null)
    {
        (_relay, _openFile) = (relay, openFile);
        _own = new Question(relay) { Root = { Margin = new Thickness(12, 10, 12, 12) } };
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

    /// <summary>A permission somebody waits for: what they want to do, and Allow, Always (this agent, the same tool) or Deny.</summary>
    private sealed class Question
    {
        private readonly IRelay? _relay;
        private readonly TextBlock _what = new() { FontSize = 12, Foreground = Theme.B(Theme.Current.WarningText) };
        private readonly TextBlock _on = new() { FontSize = 12.5, FontFamily = new FontFamily("Consolas"), Foreground = Theme.B(Theme.Current.Text1), TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true };
        private readonly Border _box;
        private readonly Button[] _answers;
        private RelayQuestion? _asks;
        private string? _task;

        public StackPanel Root { get; } = new() { Spacing = 8, Visibility = Visibility.Collapsed };

        public Question(IRelay? relay)
        {
            _relay = relay;
            var p = Theme.Current;
            _box = new Border
            {
                Background = Theme.B(p.Page), BorderBrush = Theme.B(p.Border), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(7), Padding = new Thickness(11, 8, 11, 9),
                Child = new ScrollViewer { MaxHeight = 160, Content = _on },
            };
            _answers = [Button("Allow", "allow", true), Button("Always", "allow_session", false), Button("Deny", "deny", false)];
            var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            foreach (var b in _answers) row.Children.Add(b);
            Root.Children.Add(_what);
            Root.Children.Add(_box);
            Root.Children.Add(row);
        }

        private Button Button(string label, string answer, bool primary)
        {
            var b = WindowHelpers.CrewButton("", label, primary);
            b.Click += async (_, _) =>
            {
                if (_task is not { } task || _asks is not { } asked || _relay is null) return;
                foreach (var a in _answers) a.IsEnabled = false; // until it goes on, or the answer didn't get there
                if (!await _relay.RespondAsync(task, answer, CancellationToken.None) && ReferenceEquals(_asks, asked))
                    foreach (var a in _answers) a.IsEnabled = true;
            };
            return b;
        }

        /// <param name="who">Said before what they want, when no name stands over it.</param>
        public void Show(string? task, RelayQuestion? asks, string? who = null)
        {
            _task = task;
            if (ReferenceEquals(_asks, asks)) return;
            _asks = asks;
            Root.Visibility = asks is null ? Visibility.Collapsed : Visibility.Visible;
            if (asks is null) return;
            _what.Text = who is null ? asks.What : $"{who} {char.ToLowerInvariant(asks.What[0])}{asks.What[1..]}";
            _on.Text = asks.On;
            _box.Visibility = asks.On.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
            foreach (var a in _answers) a.IsEnabled = true;
        }
    }

    /// <summary>One agent: how it is, its name, its time, and what it's on, or why it failed. A click opens all it did and said.</summary>
    private sealed class Row
    {
        private readonly AgentRun _agent;
        private readonly Grid _mark = new() { Width = 14, Height = 18, VerticalAlignment = VerticalAlignment.Top };
        private readonly TextBlock _title, _time, _step;
        private readonly TextBlock? _role, _model;
        private readonly StackPanel _detail = new() { Spacing = 4, Margin = new Thickness(22, 6, 0, 4), Visibility = Visibility.Collapsed };
        private readonly StackPanel _steps = new() { Spacing = 4 };
        private readonly StackPanel _report = new() { Spacing = 6, Visibility = Visibility.Collapsed };
        private readonly Border _said = new();
        private string? _state, _reported;
        private readonly Button? _stop;
        private bool _open;
        private readonly IRelay? _relay;
        private readonly Action<string, AgentChanges, AgentFile>? _openFile;
        private readonly Question _question;
        /// <summary>Log and Changes, once Relay has it as a task; the files, and where its log is read from.</summary>
        private readonly Border _tabs = new() { HorizontalAlignment = HorizontalAlignment.Left, Visibility = Visibility.Collapsed };
        private readonly StackPanel _files = new() { Spacing = 1, Visibility = Visibility.Collapsed };
        private readonly TextBlock _filesNote = new() { FontSize = 12, Foreground = Theme.B(Theme.Current.Text3), TextWrapping = TextWrapping.Wrap };
        private readonly Dictionary<string, FileRow> _fileRows = [];
        private AgentLog? _log;
        private AgentChanges? _changes;
        private DateTimeOffset _read;
        private bool _reading, _onChanges, _readAll;
        /// <summary>Reads after its end that didn't get all: Relay may be away for a moment.</summary>
        private int _tries;
        private int _count = -1;

        public Border Root { get; }

        public Row(AgentRun agent, IRelay? relay, Action<string, AgentChanges, AgentFile>? openFile)
        {
            (_relay, _openFile) = (relay, openFile);
            _question = new Question(relay) { Root = { Margin = new Thickness(22, 4, 0, 6) } };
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
            _report.Children.Add(new Border { Height = 1, Background = Theme.B(p.Border), Margin = new Thickness(0, 4, 0, 2) });
            _report.Children.Add(new TextBlock { Text = "Reported back", FontSize = 11, FontWeight = FontWeights.SemiBold, Foreground = Theme.B(p.Text3) });
            _report.Children.Add(_said);
            _files.Children.Add(_filesNote);
            _detail.Children.Add(_tabs);
            _detail.Children.Add(_steps);
            _detail.Children.Add(_report);
            _detail.Children.Add(_files);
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
            Root = new Border { CornerRadius = new CornerRadius(8), Padding = new Thickness(6, 3, 7, 3), Child = new StackPanel { Children = { top, _question.Root, _detail } } };
        }

        private bool HasDetail => _agent.Steps.Count > 0 || _agent.Report is not null || HasTask;
        private bool HasTask => _relay is not null && _agent.Task is not null;

        private void Toggle()
        {
            if (!_open && !HasDetail) return; // nothing to show: its CLI doesn't say what it did
            _open = !_open;
            _read = default;
            _tries = 0;
            Root.Background = _open ? Theme.B(Theme.Current.Card) : null;
            Show();
        }

        public void Show()
        {
            var p = Theme.Current;
            var state = _agent.Asks is null ? _agent.State : "asks";
            if (_state != state)
            {
                if (state is not ("running" or "asks")) (_readAll, _read) = (false, default); // once more: what it did last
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
            _detail.Visibility = _open ? Visibility.Visible : Visibility.Collapsed;
            _question.Show(_agent.Task, _agent.Asks);
            if (_open)
            {
                if (HasTask) ShowTabs();
                else for (var i = _steps.Children.Count; i < _agent.Steps.Count; i++) _steps.Children.Add(Step(_agent.Steps[i]));
                if (_agent.Report is { } report && report != _reported) _said.Child = RichText.Render(_reported = report, [], [], whole: true);
                _report.Visibility = _reported is null || _onChanges ? Visibility.Collapsed : Visibility.Visible;
            }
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
            if (_open && HasTask && !_readAll) _ = ReadAsync();
            var failed = _state == "failed";
            var quiet = _agent.Quiet(DateTimeOffset.Now);
            var on = _agent.IsRunning && _agent.Steps.Count > 0 && !_open ? new WorkStep(_agent.Steps[^1], default).Title : "";
            var under = quiet is { } q ? $"No progress for {(int)q.TotalMinutes} min" + (on.Length > 0 ? " \u00B7 " + on : "")
                : failed && !_open ? FirstLine(_agent.Report) : on;
            if (_agent.Name is not null) under = under.Length > 0 && under != _agent.Title ? $"{_agent.Title} \u00B7 {under}" : _agent.Title;
            if (_step.Text != under) _step.Text = under;
            _step.Foreground = Theme.B(failed ? p.CriticalText : quiet is not null ? p.WarningText : p.Text3);
            _step.Visibility = under.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        /// <summary>What it wrote before it went on.</summary>
        private static TextBlock Said(string text) =>
            new() { Text = text.Trim(), FontSize = 12.5, TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true, Foreground = Theme.B(Theme.Current.Text1) };

        /// <summary>Log and Changes, with how many files it changed once that's known.</summary>
        private void ShowTabs()
        {
            var count = _changes?.Files.Count ?? 0;
            if (_count != count)
            {
                _count = count;
                _tabs.Child = SettingsKit.Segmented([("log", "Log"), ("changes", count > 0 ? $"Changes {count}" : "Changes")], _onChanges ? "changes" : "log", tab =>
                {
                    _onChanges = tab == "changes";
                    ShowTab();
                }).Root;
            }
            _tabs.Visibility = Visibility.Visible;
            ShowTab();
        }

        private void ShowTab()
        {
            _steps.Visibility = _onChanges ? Visibility.Collapsed : Visibility.Visible;
            _report.Visibility = _onChanges || _reported is null ? Visibility.Collapsed : Visibility.Visible;
            _files.Visibility = _onChanges ? Visibility.Visible : Visibility.Collapsed;
        }

        /// <summary>Reads its log on and its changes again: every two seconds while it's open and works, once when it's done.</summary>
        private async Task ReadAsync()
        {
            if (_reading || DateTimeOffset.Now - _read < TimeSpan.FromSeconds(2) || _agent.Task is not { } task || _relay is null) return;
            _reading = true;
            var over = !_agent.IsRunning;
            try
            {
                _log ??= new AgentLog(_agent.Turn, _agent.LastTurn);
                _log.LastTurn = _agent.LastTurn;
                var log = _log;
                var had = await Task.Run(() => _relay.ReadLogAsync(task, log, CancellationToken.None));
                ShowLog(had);
                var changes = await Task.Run(() => _relay.AgentChangesAsync(task, _agent.Turn, _agent.LastTurn, CancellationToken.None));
                _readAll = over && (had && changes is not null || ++_tries >= 3);
                if (changes is not null || _readAll) ShowFiles(changes);
            }
            catch (Exception ex) { Log.Error("agent's log", ex); }
            finally { (_reading, _read) = (false, DateTimeOffset.Now); }
            if (over && !_readAll && _open)
            {
                await Task.Delay(TimeSpan.FromSeconds(2.1));
                _ = ReadAsync();
                return;
            }
            if (over || _agent.IsRunning) return;
            _read = default; // it ended meanwhile
            _ = ReadAsync();
        }

        private void ShowLog(bool had)
        {
            // Relay doesn't keep it any more: the steps the answer kept.
            var lines = had && _log!.Lines.Count > 0 ? _log.Lines : [.. _agent.Steps.Select(s => new AgentLine(false, s))];
            // What it says last is its report, which is shown whole under it.
            var count = _agent.Report is not null && lines is [.., { Said: true }] ? lines.Count - 1 : lines.Count;
            while (_steps.Children.Count > count) _steps.Children.RemoveAt(_steps.Children.Count - 1);
            for (var i = Math.Max(0, _steps.Children.Count - 1); i < count; i++)
            {
                if (i == _steps.Children.Count) _steps.Children.Add(lines[i].Said ? Said(lines[i].Text) : Step(lines[i].Text));
                else if (lines[i].Said && _steps.Children[i] is TextBlock { } growing) growing.Text = lines[i].Text.Trim();
            }
        }

        private void ShowFiles(AgentChanges? changes)
        {
            _changes = changes;
            var files = changes?.Files ?? [];
            _filesNote.Text = changes is null ? "Its changes aren't kept any more." : files.Count == 0 ? "No files changed." : "";
            _filesNote.Visibility = files.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            foreach (var gone in _fileRows.Keys.Where(k => files.All(f => f.Path != k)).ToList())
            {
                _files.Children.Remove(_fileRows[gone].Root);
                _fileRows.Remove(gone);
            }
            foreach (var f in files)
            {
                if (!_fileRows.TryGetValue(f.Path, out var row))
                {
                    row = _fileRows[f.Path] = new FileRow(f, now => { if (_changes is { } c) _openFile?.Invoke(_agent.Name ?? _agent.Title, c, now); });
                    _files.Children.Add(row.Root);
                }
                row.Show(f);
            }
            if (_open) ShowTabs();
        }

        /// <summary>A step in plain words.</summary>
        private static TextBlock Step(string step) =>
            new() { Text = new WorkStep(step, default).Title, FontSize = 12, TextTrimming = TextTrimming.CharacterEllipsis, Foreground = Theme.B(Theme.Current.Text2) };

        /// <summary>A file it changed: how, its name, its folder, the lines added and removed. A click shows its diff.</summary>
        private sealed class FileRow
        {
            private readonly TextBlock _how = new() { FontSize = 12, FontWeight = FontWeights.Bold, Width = 14 };
            private readonly TextBlock _more = new() { FontSize = 12, Foreground = Theme.B(Theme.Current.SuccessText) }, _less = new() { FontSize = 12, Foreground = Theme.B(Theme.Current.CriticalText) };
            private AgentFile _file;

            public Border Root { get; }

            public FileRow(AgentFile file, Action<AgentFile> open)
            {
                var p = Theme.Current;
                _file = file;
                var line = new Grid { ColumnSpacing = 8 };
                foreach (var w in new[] { GridLength.Auto, GridLength.Auto, new GridLength(1, GridUnitType.Star), GridLength.Auto, GridLength.Auto }) line.ColumnDefinitions.Add(new ColumnDefinition { Width = w });
                var at = file.Path.LastIndexOf('/');
                var name = new TextBlock { Text = file.Path[(at + 1)..], FontSize = 13, Foreground = Theme.B(p.Text1), MaxWidth = 220, TextTrimming = TextTrimming.CharacterEllipsis };
                var folder = new TextBlock { Text = at > 0 ? file.Path[..at] : "", FontSize = 12, Foreground = Theme.B(p.Text3), VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
                var column = 0;
                foreach (var e in new[] { _how, name, folder, _more, _less })
                {
                    e.VerticalAlignment = VerticalAlignment.Center;
                    Grid.SetColumn(e, column++);
                    line.Children.Add(e);
                }
                Root = WindowHelpers.Pressable(new Border { Background = Theme.B(p.Card2, 0), CornerRadius = new CornerRadius(6), Padding = new Thickness(8, 5, 8, 6), Child = line }, () => open(_file));
                Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(Root, "Changed file: " + file.Path);
            }

            public void Show(AgentFile file)
            {
                _file = file;
                var p = Theme.Current;
                _how.Text = file.Status;
                _how.Foreground = Theme.B(file.Status switch { "A" => p.SuccessText, "D" => p.CriticalText, _ => p.WarningText });
                _more.Text = file.Added is > 0 and var a ? $"+{a}" : "";
                _less.Text = file.Removed is > 0 and var r ? $"\u2212{r}" : "";
            }
        }

        private static string FirstLine(string? s)
        {
            if (s is null) return "";
            var end = s.IndexOf('\n');
            return end < 0 ? s : s[..end].TrimEnd() + " \u2026";
        }
    }
}
