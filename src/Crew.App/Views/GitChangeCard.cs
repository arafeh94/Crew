using Crew.App.Services;
using Crew.Core.Ai;
using Crew.Core.Git;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using static Crew.App.Views.WindowHelpers;

namespace Crew.App.Views;

/// <summary>
/// A change Ask Claude offered, in the Git tab's conversation: the plan (the new branch, where it starts, the steps)
/// with Run; then the agent's live steps with Stop; then what it changed, a commit message, Commit and Discard. The
/// page does the work (<see cref="GitPage"/>); the card shows each state in place.
/// </summary>
internal sealed class GitChangeCard
{
    public GitPlan Plan { get; }
    public string Request { get; }

    /// <summary>The buttons; the page runs them.</summary>
    public event Action? Run, Change, Stop, Discard;
    public event Action<string>? Commit;
    public event Action<CommitFile>? ShowFile;

    public Border Root { get; }

    private readonly StackPanel _actions = new() { Orientation = Orientation.Horizontal, Spacing = 8 };
    private readonly StackPanel _live = new() { Spacing = 6, Visibility = Visibility.Collapsed };
    private readonly StackPanel _activity = new() { Spacing = 5 };
    private readonly TextBlock _liveText = new() { FontSize = 13, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly TextBlock _liveMeta = new() { FontSize = 11.5 };
    private readonly StackPanel _done = new() { Spacing = 10, Visibility = Visibility.Collapsed };
    private readonly TextBlock _summary = new() { FontSize = 14, LineHeight = 21, TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true };
    private readonly StackPanel _files = new() { Spacing = 2 };
    private readonly TextBlock _filesTitle;
    private readonly TextBox _message = new() { AcceptsReturn = false, TextWrapping = TextWrapping.Wrap };
    private readonly StackPanel _doneButtons = new() { Orientation = Orientation.Horizontal, Spacing = 8 };
    private readonly StackPanel _status = new() { Orientation = Orientation.Horizontal, Spacing = 8, Visibility = Visibility.Collapsed };
    private readonly FontIcon _statusIcon = new() { FontSize = 13, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _statusText = new() { FontSize = 13, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap };
    private readonly Dictionary<int, (FontIcon Icon, TextBlock Text)> _steps = [];
    private readonly Microsoft.UI.Xaml.DispatcherTimer _clock = new() { Interval = TimeSpan.FromSeconds(1) };
    private DateTimeOffset _started;
    private string? _by;
    private IReadOnlyList<CommitFile> _changed = [];

    /// <param name="current">The branch checked out in the repo's own folder: it stays as it is.</param>
    public GitChangeCard(GitPlan plan, string request, string current)
    {
        Plan = plan;
        Request = request;
        var p = Theme.Current;
        _liveText.Foreground = Theme.B(p.Text1);
        _liveMeta.Foreground = Theme.B(p.Text3);
        _summary.Foreground = Theme.B(p.Text1);
        _filesTitle = Caps("Changes on " + plan.Branch, p.Text3);
        _message.Text = plan.Message;
        _message.Header = null;

        var head = new Grid();
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var count = Caps($"{plan.Steps.Count} step{(plan.Steps.Count == 1 ? "" : "s")}", p.Text3);
        Grid.SetColumn(count, 1);
        head.Children.Add(Caps("Plan", p.AccentText));
        head.Children.Add(count);

        // Where it works: a new worktree on its own branch, so the checkout here isn't touched.
        var icon = BranchIcon();
        icon.Width = icon.Height = 14;
        icon.Foreground = Theme.B(p.AccentText);
        icon.VerticalAlignment = VerticalAlignment.Center;
        var whereWords = new StackPanel
        {
            Spacing = 1,
            Children =
            {
                new TextBlock { Text = "New worktree on " + plan.Branch, FontSize = 12.5, FontWeight = FontWeights.SemiBold, Foreground = Theme.B(p.Text1), TextTrimming = TextTrimming.CharacterEllipsis },
                new TextBlock
                {
                    Text = current.Length > 0 && current != plan.From ? $"from {plan.From} · your {current} checkout isn't touched" : $"from {plan.From} · your checkout isn't touched",
                    FontSize = 11.5, Foreground = Theme.B(p.Text3), TextTrimming = TextTrimming.CharacterEllipsis,
                },
            },
        };
        var where = new Border
        {
            Background = Theme.B(p.Page),
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(10, 7, 10, 7),
            Child = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, Children = { icon, whereWords } },
        };

        var steps = new StackPanel { Spacing = 6 };
        for (var i = 0; i < plan.Steps.Count; i++)
        {
            var number = new Border
            {
                Width = 20, Height = 20, CornerRadius = new CornerRadius(10), Background = Theme.B(p.Page), VerticalAlignment = VerticalAlignment.Top,
                Child = new TextBlock { Text = (i + 1).ToString(), FontSize = 11, FontWeight = FontWeights.SemiBold, Foreground = Theme.B(p.Text2), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center },
            };
            var text = new TextBlock { Text = plan.Steps[i], FontSize = 13, Foreground = Theme.B(p.Text1), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 1, 0, 0) };
            var row = new Grid { ColumnSpacing = 10 };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            Grid.SetColumn(text, 1);
            row.Children.Add(number);
            row.Children.Add(text);
            steps.Children.Add(row);
        }

        var run = CrewButton("\uE768", "Run", primary: true);
        run.Click += (_, _) => Run?.Invoke();
        var change = CrewButton("\uE70F", "Change");
        change.Click += (_, _) => Change?.Invoke();
        _actions.Children.Add(run);
        _actions.Children.Add(change);

        // Running: the agent's latest steps, what it's on, how long, Stop.
        var stop = CrewButton("\uE71A", "Stop");
        stop.Click += (_, _) => Stop?.Invoke();
        var liveRow = new Grid { ColumnSpacing = 10 };
        liveRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        liveRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        liveRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var ring = new ProgressRing { Width = 14, Height = 14, IsActive = true, VerticalAlignment = VerticalAlignment.Center };
        var liveWords = new StackPanel { Spacing = 1, VerticalAlignment = VerticalAlignment.Center, Children = { _liveText, _liveMeta } };
        Grid.SetColumn(liveWords, 1);
        Grid.SetColumn(stop, 2);
        liveRow.Children.Add(ring);
        liveRow.Children.Add(liveWords);
        liveRow.Children.Add(stop);
        _live.Children.Add(Line());
        _live.Children.Add(_activity);
        _live.Children.Add(new Border
        {
            Background = Theme.B(p.Page), CornerRadius = new CornerRadius(8), Padding = new Thickness(12, 8, 8, 8), Child = liveRow,
        });
        _clock.Tick += (_, _) => ShowClock();

        // Done: what it said, the files (a click shows the diff), the message, Commit / Diff / Discard.
        var commit = CrewButton("\uE73E", "Commit", primary: true);
        commit.Click += (_, _) =>
        {
            var message = _message.Text.Trim();
            if (message.Length == 0) { _message.Focus(FocusState.Programmatic); return; }
            Commit?.Invoke(message);
        };
        var diff = CrewButton("\uE8A5", "Diff");
        diff.Click += (_, _) => { if (_changed.Count > 0) ShowFile?.Invoke(_changed[0]); };
        var discard = CrewButton("\uE74D", "Discard", text: true);
        discard.Click += (_, _) => Discard?.Invoke();
        _doneButtons.Children.Add(commit);
        _doneButtons.Children.Add(diff);
        _doneButtons.Children.Add(discard);
        _done.Children.Add(Line());
        _done.Children.Add(_summary);
        _done.Children.Add(_filesTitle);
        _done.Children.Add(_files);
        _done.Children.Add(_message);
        _done.Children.Add(_doneButtons);
        _status.Children.Add(_statusIcon);
        _status.Children.Add(_statusText);

        Root = new Border
        {
            Background = Theme.B(p.Card2),
            BorderBrush = Theme.B(p.Border),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(14, 12, 14, 14),
            Child = new StackPanel { Spacing = 10, Children = { head, where, steps, _actions, _live, _done, _status } },
        };
    }

    /// <summary>The shared section label, cut with "…" when long (a long branch name).</summary>
    private static TextBlock Caps(string text, string color)
    {
        var label = DescriptionView.Caps(text, color);
        label.TextTrimming = TextTrimming.CharacterEllipsis;
        return label;
    }

    private static Border Line() => new() { Height = 1, Background = Theme.B(Theme.Current.Border) };

    /// <summary>Run pressed: the worktree is being made, then the agent works.</summary>
    public void Running(string? by)
    {
        _by = by;
        _actions.Visibility = Visibility.Collapsed;
        _status.Visibility = Visibility.Collapsed; // a Run after a stop starts clean
        _activity.Children.Clear();
        _steps.Clear();
        _live.Visibility = Visibility.Visible;
        _liveText.Text = "Making the worktree";
        _started = DateTimeOffset.Now;
        ShowClock();
        _clock.Start();
    }

    private void ShowClock()
    {
        var t = DateTimeOffset.Now - _started;
        var time = t.TotalHours >= 1 ? t.ToString(@"h\:mm\:ss") : t.ToString(@"m\:ss");
        _liveMeta.Text = string.Join(" · ", new[] { "Claude Code via Relay", _by, time }.Where(x => !string.IsNullOrEmpty(x)));
    }

    /// <summary>A step the agent took: the newest is what it's on; the last few show above it, ticked.</summary>
    public void Step(AgentStep step)
    {
        var p = Theme.Current;
        var line = step.Detail.Length > 0 ? $"{step.Title} · {step.Detail}" : step.Title;
        _liveText.Text = line;
        if (_steps.TryGetValue(step.Id, out var known)) { known.Text.Text = line; return; }
        foreach (var (icon, _) in _steps.Values) { icon.Glyph = "\uE73E"; icon.Foreground = Theme.B(p.Text3); }
        var glyph = new FontIcon { Glyph = "\uE915", FontSize = 11, Foreground = Theme.B(p.AccentText), VerticalAlignment = VerticalAlignment.Center };
        var text = new TextBlock { Text = line, FontSize = 12.5, Foreground = Theme.B(p.Text2), TextTrimming = TextTrimming.CharacterEllipsis };
        var row = new Grid { ColumnSpacing = 8 };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        Grid.SetColumn(text, 1);
        row.Children.Add(glyph);
        row.Children.Add(text);
        _steps[step.Id] = (glyph, text);
        _activity.Children.Add(row);
        while (_activity.Children.Count > 6) _activity.Children.RemoveAt(0); // the latest few
    }

    /// <summary>The agent finished: what it said and what it changed (nothing to commit when nothing changed).</summary>
    public void Finished(string? answer, IReadOnlyList<CommitFile> files)
    {
        _clock.Stop();
        _live.Visibility = Visibility.Collapsed;
        _done.Visibility = Visibility.Visible;
        _changed = files;
        _summary.Text = answer is { Length: > 0 } a ? a : files.Count > 0 ? "Done." : "Done, without changing any file.";
        _files.Children.Clear();
        foreach (var f in files) _files.Children.Add(FileRow(f));
        _filesTitle.Visibility = _files.Visibility = _message.Visibility = files.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        foreach (var b in _doneButtons.Children.Take(2)) b.Visibility = files.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private Border FileRow(CommitFile f)
    {
        var p = Theme.Current;
        var grid = new Grid { ColumnSpacing = 10, Padding = new Thickness(6, 4, 6, 4) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(14) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var status = new TextBlock
        {
            Text = f.Status, FontSize = 12, FontWeight = FontWeights.Bold,
            Foreground = Theme.B(f.Status switch { "A" => p.SuccessText, "D" => p.CriticalText, "R" => p.InfoText, _ => p.WarningText }),
        };
        var path = new TextBlock { Text = f.Path, FontSize = 12.5, Foreground = Theme.B(p.Text1), TextTrimming = TextTrimming.CharacterEllipsis };
        var counts = new TextBlock { Text = $"+{f.Added} −{f.Removed}", FontSize = 11.5, Foreground = Theme.B(p.SuccessText) };
        Grid.SetColumn(path, 1);
        Grid.SetColumn(counts, 2);
        grid.Children.Add(status);
        grid.Children.Add(path);
        grid.Children.Add(counts);
        return Pressable(new Border { CornerRadius = new CornerRadius(6), Background = Theme.B(p.Card2, 0), Child = grid }, () => ShowFile?.Invoke(f));
    }

    /// <summary>It ended without a result: why (Stopped, or the error), and the worktree is cleaned up by the page.</summary>
    public void Failed(string why, bool stopped)
    {
        _clock.Stop();
        _live.Visibility = Visibility.Collapsed;
        _actions.Visibility = Visibility.Visible; // Run again
        End(stopped ? "\uE71A" : "\uE783", stopped ? "Stopped" : "Didn't finish: " + why, stopped ? Theme.Current.Text2 : Theme.Current.CriticalText);
    }

    /// <summary>Committed (the branch keeps it) or thrown away: the card says so, its buttons go.</summary>
    public void Ended(bool committed)
    {
        _doneButtons.Visibility = _message.Visibility = Visibility.Collapsed;
        End(committed ? "\uE73E" : "\uE74D", committed ? "Committed on " + Plan.Branch : "Discarded", committed ? Theme.Current.AccentText : Theme.Current.Text2);
    }

    /// <summary>A button press is being done (committing, discarding): the buttons wait.</summary>
    public void Busy(bool busy)
    {
        foreach (var b in _doneButtons.Children.OfType<Control>().Concat(_actions.Children.OfType<Control>())) b.IsEnabled = !busy;
    }

    private void End(string glyph, string text, string color)
    {
        _status.Visibility = Visibility.Visible;
        _statusIcon.Glyph = glyph;
        _statusIcon.Foreground = _statusText.Foreground = Theme.B(color);
        _statusText.Text = text;
    }
}
