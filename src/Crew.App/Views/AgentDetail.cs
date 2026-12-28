using Crew.App.Services;
using Crew.Core.Ai;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace Crew.App.Views;

/// <summary>A permission somebody waits for: what they want to do, and Allow, Always (this agent, the same tool) or Deny.</summary>
internal sealed class AgentQuestion
{
    private readonly IRelay? _relay;
    private readonly TextBlock _what = new() { FontSize = 12, Foreground = Theme.B(Theme.Current.WarningText) };
    private readonly TextBlock _on = new() { FontSize = 12.5, FontFamily = new FontFamily("Consolas"), Foreground = Theme.B(Theme.Current.Text1), TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true };
    private readonly Border _box;
    private readonly Button[] _answers;
    private RelayQuestion? _asks;
    private string? _task;

    public StackPanel Root { get; } = new() { Spacing = 8, Visibility = Visibility.Collapsed };

    public AgentQuestion(IRelay? relay)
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

/// <summary>
/// What an agent did and said: its log and the files it changed (once Relay has it as a task), or the steps its answer
/// kept, and what it reported back. Read on every two seconds while it's shown and works. Under an open row of an answer
/// (<see cref="AgentsBlock"/>) and beside the list of the Agents panel (<see cref="AgentsPanel"/>).
/// </summary>
internal sealed class AgentDetail
{
    private readonly AgentRun _agent;
    private readonly IRelay? _relay;
    private readonly Action<string, AgentChanges, AgentFile>? _openFile;
    private readonly StackPanel _steps = new() { Spacing = 4 };
    private readonly StackPanel _report = new() { Spacing = 6, Visibility = Visibility.Collapsed };
    private readonly Border _said = new();
    private string? _reported;
    /// <summary>Log and Changes, once Relay has it as a task; the files, and where its log is read from.</summary>
    private readonly Border _tabs = new() { HorizontalAlignment = HorizontalAlignment.Left, Visibility = Visibility.Collapsed };
    private readonly StackPanel _files = new() { Spacing = 1, Visibility = Visibility.Collapsed };
    private readonly TextBlock _filesNote = new() { FontSize = 12, Foreground = Theme.B(Theme.Current.Text3), TextWrapping = TextWrapping.Wrap };
    private readonly Dictionary<string, FileRow> _fileRows = [];
    private AgentLog? _log;
    private AgentChanges? _changes;
    private DateTimeOffset _read;
    private bool _reading, _onChanges, _readAll, _on;
    /// <summary>Reads after its end that didn't get all: Relay may be away for a moment.</summary>
    private int _tries;
    private int _count = -1;

    public StackPanel Root { get; } = new() { Spacing = 4, Visibility = Visibility.Collapsed };

    public AgentDetail(AgentRun agent, IRelay? relay, Action<string, AgentChanges, AgentFile>? openFile)
    {
        (_agent, _relay, _openFile) = (agent, relay, openFile);
        var p = Theme.Current;
        _report.Children.Add(new Border { Height = 1, Background = Theme.B(p.Border), Margin = new Thickness(0, 4, 0, 2) });
        _report.Children.Add(new TextBlock { Text = "Reported back", FontSize = 11, FontWeight = FontWeights.SemiBold, Foreground = Theme.B(p.Text3) });
        _report.Children.Add(_said);
        _files.Children.Add(_filesNote);
        Root.Children.Add(_tabs);
        Root.Children.Add(_steps);
        Root.Children.Add(_report);
        Root.Children.Add(_files);
    }

    /// <summary>Whether there is anything to show: some CLIs don't say what an agent did.</summary>
    public bool Any => _agent.Steps.Count > 0 || _agent.Report is not null || HasTask;
    private bool HasTask => _relay is not null && _agent.Task is not null;

    /// <summary>Shown: it's read from now on (again, when it was before).</summary>
    public bool On
    {
        get => _on;
        set
        {
            _on = value;
            _read = default;
            _tries = 0;
            Show();
        }
    }

    /// <summary>The agent ended: once more, for what it did last.</summary>
    public void Ended() => (_readAll, _read) = (false, default);

    public void Show()
    {
        Root.Visibility = _on ? Visibility.Visible : Visibility.Collapsed;
        if (!_on) return;
        if (HasTask) ShowTabs();
        else for (var i = _steps.Children.Count; i < _agent.Steps.Count; i++) _steps.Children.Add(Step(_agent.Steps[i]));
        if (_agent.Report is { } report && report != _reported) _said.Child = RichText.Render(_reported = report, [], [], whole: true);
        _report.Visibility = _reported is null || _onChanges ? Visibility.Collapsed : Visibility.Visible;
    }

    /// <summary>Every second while it's on screen.</summary>
    public void Tick()
    {
        if (_on && HasTask && !_readAll) _ = ReadAsync();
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
        if (over && !_readAll && _on)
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
        if (_on) ShowTabs();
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
}
