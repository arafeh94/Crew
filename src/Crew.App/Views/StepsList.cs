using Crew.App.Services;
using Crew.Core.Ai;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using static Crew.App.Views.WindowHelpers;

namespace Crew.App.Views;

/// <summary>
/// What a model did, a plain line a step with its time (design "A · Plain list"): the last few, the ones before them
/// folded into "N steps". A click on a command's line shows what it ran. Rows are built once and kept.
/// </summary>
internal sealed class StepsList
{
    private readonly StackPanel _list = new() { Spacing = 2 };
    private readonly TextBlock _foldText = new() { FontSize = 13 };
    private readonly FontIcon _foldIcon = new() { Glyph = "\uE76C", FontSize = 9, VerticalAlignment = VerticalAlignment.Center };
    private readonly Border _fold;
    private readonly List<StepRow> _rows = [];
    private IReadOnlyList<WorkStep>? _steps;
    private readonly Func<WorkStep, Task<bool>>? _stop;
    private int _keep;
    private bool _open;

    public StackPanel Root { get; }

    /// <param name="stop">Stops a command that still runs, from its row; false when it couldn't.</param>
    public StepsList(Func<WorkStep, Task<bool>>? stop = null)
    {
        _stop = stop;
        var p = Theme.Current;
        _foldText.Foreground = Theme.B(p.Text2);
        _foldIcon.Foreground = Theme.B(p.Text3);
        _fold = Pressable(new Border
        {
            Background = Theme.B(p.Card2, 0),
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(StepRow.Side, 3, 8, 4),
            HorizontalAlignment = HorizontalAlignment.Left,
            Child = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 8,
                Children = { new Grid { Width = 16, Children = { new FontIcon { Glyph = "\uE73E", FontSize = 12, Foreground = Theme.B(p.SuccessText) } } }, _foldText, _foldIcon },
            },
        }, () => { _open = !_open; Arrange(); });
        Root = new StackPanel { Spacing = 2, Margin = new Thickness(-StepRow.Side, 0, 0, 0), Children = { _fold, _list }, Visibility = Visibility.Collapsed };
    }

    /// <summary>The first <paramref name="count"/> of the steps, the last <paramref name="keep"/> of them in sight.</summary>
    public void Show(IReadOnlyList<WorkStep> steps, int count, int keep)
    {
        // Another run's steps: its rows start over.
        if (!ReferenceEquals(steps, _steps) || count < _rows.Count)
        {
            _list.Children.Clear();
            _rows.Clear();
            _open = false;
        }
        (_steps, _keep) = (steps, keep);
        for (var i = _rows.Count; i < count; i++)
        {
            var row = new StepRow(stop: _stop);
            row.Show(steps[i]);
            _rows.Add(row);
            _list.Children.Add(row.Root);
        }
        Refresh(DateTimeOffset.Now);
        Arrange();
    }

    /// <summary>The rows whose command still runs: their clocks, and whether they are quiet.</summary>
    public void Refresh(DateTimeOffset now)
    {
        foreach (var row in _rows) row.Refresh(now);
    }

    private void Arrange()
    {
        var over = Math.Max(0, _rows.Count - _keep);
        if (over == 1 && _keep > 0) over = 0; // one row to say "1 step before" is the step itself
        var hidden = _open ? 0 : over;
        for (var i = 0; i < _rows.Count; i++) _rows[i].Root.Visibility = i >= hidden || _rows[i].Runs ? Visibility.Visible : Visibility.Collapsed;
        var folds = over > 0;
        _fold.Visibility = folds ? Visibility.Visible : Visibility.Collapsed;
        var n = _keep == 0 || _open ? _rows.Count : hidden;
        _foldText.Text = (n == 1 ? "1 step" : $"{n} steps") + (_keep > 0 && !_open ? " before" : "");
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(_fold, _foldText.Text);
        _foldIcon.Glyph = _open ? "\uE70D" : "\uE76C";
        _list.Visibility = _rows.Count > hidden || _rows.Any(r => r.Runs) ? Visibility.Visible : Visibility.Collapsed;
        Root.Visibility = _rows.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }
}

/// <summary>
/// A step's line: an icon for what kind it is, its words, its time. The one it's on now turns, in bold, with the command
/// under it. A click opens the whole command, with Copy. A command that can be stopped on its own has a stop button after
/// its time while it runs, and a warning under it once it has written nothing for a while.
/// </summary>
internal sealed class StepRow
{
    /// <summary>Room left of the icon, so the lit row is wider than its words.</summary>
    public const double Side = 6;

    private readonly bool _now;
    private readonly Func<WorkStep, Task<bool>>? _stopIt;
    private readonly Grid _mark = new() { Height = 18, VerticalAlignment = VerticalAlignment.Top };
    private readonly Grid _top = new() { ColumnSpacing = 6 };
    /// <summary>Built when a command first needs them: its turning ring, a stopped one's square, its stop button and the warning.</summary>
    private ProgressRing? _ring;
    private Microsoft.UI.Xaml.Shapes.Rectangle? _square;
    private Button? _stop;
    private (Border Root, TextBlock Text, Button Stop)? _warning;
    private bool _stopping;
    private readonly FontIcon _icon = new() { FontSize = 13 };
    private readonly TextBlock _title = new() { FontSize = 13, TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly TextBlock _time = new() { FontSize = 11.5, Margin = new Thickness(0, 1, 0, 0) };
    private readonly TextBlock _under = new() { FontSize = 12, FontFamily = Mono, TextTrimming = TextTrimming.CharacterEllipsis, MaxLines = 1, Margin = new Thickness(24, 1, 0, 0) };
    private readonly TextBlock _command = new() { FontSize = 12, FontFamily = Mono, TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true };
    private readonly Border _box;
    private WorkStep? _step;
    private bool _open;

    private static FontFamily Mono => new("Cascadia Mono, Consolas");

    public StackPanel Root { get; }

    /// <param name="now">The row for the step it's on.</param>
    /// <param name="stop">Stops its command; null: it can't be from here.</param>
    public StepRow(bool now = false, Func<WorkStep, Task<bool>>? stop = null)
    {
        var p = Theme.Current;
        (_now, _stopIt) = (now, stop);
        _icon.Foreground = _time.Foreground = _under.Foreground = Theme.B(p.Text3);
        _title.Foreground = Theme.B(now ? p.Text1 : p.Text2);
        _command.Foreground = Theme.B(p.Text2);
        if (now) _title.FontWeight = FontWeights.SemiBold;
        var line = new Grid { ColumnSpacing = 8 };
        foreach (var w in new[] { new GridLength(16), new GridLength(1, GridUnitType.Star), GridLength.Auto }) line.ColumnDefinitions.Add(new ColumnDefinition { Width = w });
        _mark.Children.Add(now ? Ring() : _icon);
        line.Children.Add(_mark);
        Grid.SetColumn(_title, 1);
        Grid.SetColumn(_time, 2);
        line.Children.Add(_title);
        line.Children.Add(_time);
        var head = Pressable(new Border { Background = Theme.B(p.Card2, 0), CornerRadius = new CornerRadius(6), Padding = new Thickness(Side, 3, Side, 4), Child = new StackPanel { Children = { line, _under } } }, () =>
        {
            if (_step?.Command is null) return;
            _open = !_open;
            Draw();
        });
        var copy = IconButton(new FontIcon { Glyph = "\uE8C8", FontSize = 13 }, "Copy command");
        copy.Width = copy.Height = 28;
        copy.VerticalAlignment = VerticalAlignment.Top;
        copy.Click += (_, _) => { if (_step?.Command is { } c) CopyText(c); };
        var inside = new Grid { ColumnSpacing = 6 };
        inside.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        inside.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        _command.Margin = new Thickness(0, 5, 0, 6);
        var scroll = new ScrollViewer { MaxHeight = 220, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = _command };
        Grid.SetColumn(copy, 1);
        inside.Children.Add(scroll);
        inside.Children.Add(copy);
        _box = new Border
        {
            Background = Theme.B(p.Page),
            BorderBrush = Theme.B(p.Border),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(10, 4, 4, 4),
            Margin = new Thickness(24 + Side, 3, 0, 5),
            Child = inside,
            Visibility = Visibility.Collapsed,
        };
        _head = head;
        _top.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        _top.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        _top.Children.Add(head);
        Root = new StackPanel { Children = { _top, _box } };
    }

    private readonly Border _head;

    private static ProgressRing Ring() => new() { Width = 14, Height = 14, MinWidth = 0, MinHeight = 0, IsActive = true };

    public bool Runs => _step?.Runs == true;

    public void Show(WorkStep step)
    {
        if (ReferenceEquals(step, _step)) return; // open stays open
        (_step, _open, _stopping) = (step, false, false);
        _title.Text = step.Title;
        _icon.Glyph = step.Kind switch
        {
            WorkStepKind.Read => "\uE7C3",
            WorkStepKind.Search => "\uE721",
            WorkStepKind.Edit => "\uE70F",
            WorkStepKind.Web => "\uE774",
            WorkStepKind.Tool => "\uE90F",
            _ => "\uE756",
        };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(_head, "Step: " + step.Title);
        _time.Text = "";
        Refresh(DateTimeOffset.Now);
        Draw();
    }

    /// <summary>The step as it is now: its time, and while its command runs the way to stop it. Changed in place.</summary>
    public void Refresh(DateTimeOffset now)
    {
        var p = Theme.Current;
        var runs = Runs;
        if (_step is { } step)
        {
            // Under a second (or several started together) says nothing worth a number.
            _time.Text = _now || runs ? AgentStatus.Time(now - step.Started)
                : step.Took is { TotalSeconds: >= 0.95 } took ? took.TotalSeconds < 60 ? $"{Math.Round(took.TotalSeconds)} s" : $"{(int)took.TotalMinutes} min {took.Seconds} s" : "";
            if (_title.Text != step.Title)
            {
                _title.Text = step.Title; // stopped: it says so
                Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(_head, "Step: " + step.Title);
            }
            if (!_now)
            {
                if (runs && _ring is null) _mark.Children.Add(_ring = Ring());
                if (step.Stopped && _square is null)
                    _mark.Children.Add(_square = new() { Width = 9, Height = 9, RadiusX = 1.5, RadiusY = 1.5, Fill = Theme.B(p.CriticalText), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center });
                if (_ring is not null) Show(_ring, runs);
                if (_square is not null) Show(_square, step.Stopped);
                Show(_icon, !runs && !step.Stopped);
                _time.Foreground = Theme.B(step.Stopped ? p.CriticalText : p.Text3);
            }
        }
        var quiet = runs && _stopIt is not null ? _step!.Quiet(now) : null;
        if (runs && _stopIt is not null && _stop is null)
        {
            _stop = StopButton("Stop: " + _step!.Title);
            _stop.Click += (_, _) => _ = StopAsync();
            Grid.SetColumn(_stop, 1);
            _top.Children.Add(_stop);
        }
        if (quiet is not null && _warning is null)
        {
            _warning = Warning();
            Root.Children.Insert(1, _warning.Value.Root);
        }
        if (_stop is not null)
        {
            Show(_stop, runs && quiet is null); // the warning has its own
            _stop.IsEnabled = !_stopping;
            if (runs) Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(_stop, "Stop: " + _step!.Title);
        }
        if (_warning is not { } w) return;
        Show(w.Root, quiet is not null);
        w.Stop.IsEnabled = !_stopping;
        if (quiet is { } q) w.Text.Text = $"No output for {(q.TotalHours >= 1 ? $"{(int)q.TotalHours} h {q.Minutes} min" : $"{(int)q.TotalMinutes} min")}. It may be waiting for input.";

        static void Show(UIElement e, bool on) => e.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
    }

    private (Border, TextBlock, Button) Warning()
    {
        var p = Theme.Current;
        var text = new TextBlock { FontSize = 12.5, Foreground = Theme.B(p.WarningText), TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
        var stop = CrewButton("", "Stop");
        stop.Click += (_, _) => _ = StopAsync();
        var line = new Grid { ColumnSpacing = 9 };
        foreach (var w in new[] { GridLength.Auto, new GridLength(1, GridUnitType.Star), GridLength.Auto }) line.ColumnDefinitions.Add(new ColumnDefinition { Width = w });
        Grid.SetColumn(text, 1);
        Grid.SetColumn(stop, 2);
        line.Children.Add(new FontIcon { Glyph = "\uE7BA", FontSize = 13, Foreground = Theme.B(p.WarningText), VerticalAlignment = VerticalAlignment.Center });
        line.Children.Add(text);
        line.Children.Add(stop);
        return (new Border { Background = Theme.Soft(p.WarningText), CornerRadius = new CornerRadius(8), Padding = new Thickness(Side + 2, 6, 8, 6), Margin = new Thickness(0, 2, 0, 4), Child = line }, text, stop);
    }

    /// <summary>Off until its end comes (the row then says it was stopped), or it couldn't.</summary>
    private async Task StopAsync()
    {
        if (_stopping || _stopIt is null || _step is not { Runs: true } step) return;
        _stopping = true;
        Refresh(DateTimeOffset.Now);
        var stopped = await _stopIt(step);
        if (stopped || !ReferenceEquals(step, _step)) return;
        _stopping = false;
        Refresh(DateTimeOffset.Now);
    }

    /// <summary>What it's on that isn't a step ("Thinking", "Waiting for 2 agents").</summary>
    public void Show(string words)
    {
        (_step, _open) = (null, false);
        _title.Text = words;
        _time.Text = "";
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(_head, words);
        Refresh(DateTimeOffset.Now);
        Draw();
    }

    private void Draw()
    {
        var command = _step?.Command;
        // A command without words of its own is its title already.
        var says = command is not null && !_title.Text.StartsWith("Run " + First(command), StringComparison.Ordinal);
        _under.Text = _now && !_open && says ? First(command!) : "";
        _under.Visibility = _under.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        if (_open) _command.Text = command ?? "";
        _box.Visibility = _open ? Visibility.Visible : Visibility.Collapsed;
    }

    private static string First(string text) => text.Split('\n')[0].TrimEnd();
}
