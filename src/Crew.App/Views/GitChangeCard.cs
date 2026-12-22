using Crew.App.Services;
using Crew.Core.Ai;
using Crew.Core.Git;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Documents;
using Microsoft.UI.Xaml.Media;
using static Crew.App.Views.WindowHelpers;

namespace Crew.App.Views;

/// <summary>
/// A change Ask Claude makes, in the Git tab's conversation: the agent's steps as it works (what it's on now, and
/// Stop, are the panel's status line and box: <see cref="Activity"/>); then the commit it became, with Review and Undo;
/// or why there's none, with Try again. The page does the work (<see cref="GitPage"/>); the card shows each state in place.
/// </summary>
internal sealed class GitChangeCard
{
    public string Id { get; }
    public string Repo { get; }
    public GitPlan Plan { get; }
    public string Request { get; }

    /// <summary>The commit it became, once it's on the branch.</summary>
    public LogCommit? Commit { get; private set; }

    /// <summary>What became of it, for the conversation Claude is sent (null while it works).</summary>
    public string? Note { get; private set; }

    /// <summary>The buttons; the page runs them. Pick and Diff: a compare's change, made but not landed.</summary>
    public event Action? Review, Undo, Retry, Discard, Pick, Diff;

    /// <summary>Back to here (spec 8): the changes landed after this one, taken back.</summary>
    public event Action? BackTo;

    /// <summary>A compare's change made and committed in its worktree, not on the branch yet: that commit (Pick lands it).</summary>
    public string? ReadyHash { get; private set; }

    /// <summary>What it's on now (a label and its detail: "Running", "pytest tests/…"), for the panel's status line.</summary>
    public event Action<string, string>? Activity;

    /// <summary>It ended, one way or another (<see cref="Note"/> says how).</summary>
    public event Action? Ended;

    /// <summary>How it ended: committed, blocked, failed, stopped, nochange, undone or discarded (null while it works).</summary>
    public string? Outcome { get; private set; }

    /// <summary>Between Working and its end.</summary>
    public bool IsWorking { get; private set; }

    /// <summary>The model that works on it, as Relay names it.</summary>
    public string? By => _by;

    public Border Root { get; }

    private readonly StackPanel _activity = new() { Spacing = 5 };
    private readonly TextBlock _stepsHead = new() { FontSize = 11.5, FontWeight = FontWeights.SemiBold, Visibility = Visibility.Collapsed };
    private readonly Grid _result;
    private readonly Border _badge = new() { Width = 18, Height = 18, CornerRadius = new CornerRadius(9), VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 1, 0, 0) };
    private readonly FontIcon _badgeIcon = new() { FontSize = 10 };
    private readonly TextBlock _title = new() { FontSize = 13.5, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock _meta = new() { FontSize = 12, TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true };
    private readonly StackPanel _buttons = new() { Orientation = Orientation.Horizontal, Spacing = 8 };
    private readonly Button _review = CrewButton("\uE8A5", "Review", primary: true);
    private readonly Button _undo = CrewButton("\uE7A7", "Undo");
    private readonly Button _backTo = CrewButton("\uE81C", "Go back", text: true);
    private readonly Button _retry = CrewButton("\uE72C", "Try again", primary: true);
    private readonly Button _discard = CrewButton("\uE74D", "Discard", text: true);
    private readonly Button _pick = CrewButton("\uE73E", "Pick", primary: true);
    private readonly Button _diff = CrewButton("\uE8A5", "Diff");
    // A compare's card: its model and how long it has run, on top.
    private readonly Grid _head = new() { ColumnSpacing = 8, Visibility = Visibility.Collapsed };
    private readonly TextBlock _modelName = new() { FontSize = 12.5, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly TextBlock _time = new() { FontSize = 12, VerticalAlignment = VerticalAlignment.Center };
    private DateTimeOffset _started;
    private TimeSpan? _took;
    private DispatcherTimer? _clock;
    private readonly Dictionary<int, (FontIcon Icon, TextBlock Text)> _steps = [];
    private int _count;
    private string? _by;

    /// <param name="id">The card's id in its conversation, for one built again after Crew restarted (null: a new one).</param>
    public GitChangeCard(string repo, GitPlan plan, string request, string? id = null)
    {
        (Repo, Plan, Request) = (repo, plan, request);
        Id = id ?? Guid.NewGuid().ToString("N");
        var p = Theme.Current;
        _title.Foreground = Theme.B(p.Text1);
        _meta.Foreground = Theme.B(p.Text2);
        _stepsHead.Foreground = Theme.B(p.Text2);

        // Ended: what became of it.
        _badge.Child = _badgeIcon;
        _result = new Grid { ColumnSpacing = 10, Visibility = Visibility.Collapsed };
        _result.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        _result.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var ended = new StackPanel { Spacing = 3, Children = { _title, _meta } };
        Grid.SetColumn(ended, 1);
        _result.Children.Add(_badge);
        _result.Children.Add(ended);

        _review.Click += (_, _) => Review?.Invoke();
        _undo.Click += (_, _) => Undo?.Invoke();
        _backTo.Click += (_, _) => BackTo?.Invoke();
        Hint(_backTo, "Undo later changes");
        _retry.Click += (_, _) => Retry?.Invoke();
        _pick.Click += (_, _) => Pick?.Invoke();
        _diff.Click += (_, _) => Diff?.Invoke();
        _modelName.Foreground = Theme.B(p.Text1);
        _time.Foreground = Theme.B(p.Text3);
        _head.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        _head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(_time, 1);
        _head.Children.Add(_modelName);
        _head.Children.Add(_time);
        // Asked in the buttons' row itself (InlineConfirm), not a dialog: what Claude did is deleted.
        var buttonsRow = new Border { Child = _buttons };
        _discard.Click += async (_, _) => { if (await InlineConfirm.InPlaceAsync(buttonsRow, "Discard this change?", "Discard")) Discard?.Invoke(); };
        foreach (var b in new[] { _pick, _review, _undo, _backTo, _retry, _diff, _discard }) _buttons.Children.Add(b);

        Root = new Border
        {
            Background = Theme.B(p.Card2),
            BorderBrush = Theme.B(p.Border),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(12),
            Child = new StackPanel { Spacing = 10, Children = { _head, _stepsHead, _activity, _result, buttonsRow } },
        };
        Buttons();
    }

    /// <summary>One of a compare's cards: its model on top, with how long it has run.</summary>
    public void ForModel(string label)
    {
        _modelName.Text = label;
        _head.Visibility = Visibility.Visible;
    }

    private bool InCompare => _head.Visibility == Visibility.Visible;

    private static string Clock(TimeSpan t) => t.TotalHours >= 1 ? t.ToString(@"h\:mm\:ss") : t.ToString(@"m\:ss");

    /// <summary>The copy of the branch is being made, then the agent works.</summary>
    public void Working(string? by)
    {
        (_by, Note, Outcome, ReadyHash, _took) = (by, null, null, null, null);
        IsWorking = true;
        _started = DateTimeOffset.Now;
        if (InCompare)
        {
            _clock ??= new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
            _clock.Tick -= Tick;
            _clock.Tick += Tick;
            _clock.Start();
            Tick(null, null);
        }
        _activity.Children.Clear();
        _steps.Clear();
        _count = 0;
        _result.Visibility = Visibility.Collapsed;
        Buttons();
        Step(new AgentStep(-1, "Making a copy", "of " + Plan.From));
    }

    private void Tick(object? sender, object? e) => _time.Text = Clock(DateTimeOffset.Now - _started) + " so far";

    /// <summary>
    /// A compare's change is made and committed in its own worktree: how big it is and how long it took, with Pick (it
    /// lands, the others go) and Diff (what it changed).
    /// </summary>
    public void Ready(string hash, IReadOnlyList<CommitFile> files)
    {
        ReadyHash = hash;
        Outcome = "ready";
        Note = $"({_modelName.Text} made that change; it waits to be picked.)";
        if (IsWorking) _took = DateTimeOffset.Now - _started;
        End("\uE73E", Theme.Current.Info, Plan.Message, "", _pick, _diff);
        var p = Theme.Current;
        _meta.Inlines.Clear();
        _meta.Inlines.Add(new Run { Text = $"{files.Count} file{(files.Count == 1 ? "" : "s")} · " });
        _meta.Inlines.Add(new Run { Text = $"+{files.Sum(f => f.Added)}", FontWeight = FontWeights.SemiBold, Foreground = Theme.B(p.SuccessText) });
        _meta.Inlines.Add(new Run { Text = $" −{files.Sum(f => f.Removed)}", FontWeight = FontWeights.SemiBold, Foreground = Theme.B(p.CriticalText) });
    }

    /// <summary>Another model's change was picked: this one went with its worktree, folded to a line.</summary>
    public void NotPicked()
    {
        Outcome = "notpicked";
        Note = "(Another model's change was picked; this one was thrown away.)";
        End("\uE711", Theme.Current.Text3, "Not picked", "");
        Root.Opacity = 0.7;
    }

    /// <summary>A step the agent took: the newest is what it's on; the last few show above it, ticked.</summary>
    public void Step(AgentStep step)
    {
        if (!IsWorking) return; // a late one: it's over
        var p = Theme.Current;
        var line = step.Detail.Length > 0 ? $"{step.Title} · {step.Detail}" : step.Title;
        Activity?.Invoke(step.Title, step.Detail);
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
        _activity.Visibility = _stepsHead.Visibility = Visibility.Visible;
        _count++;
        _stepsHead.Text = _count == 1 ? "1 step" : $"{_count} steps";
        while (_activity.Children.Count > 6) _activity.Children.RemoveAt(0); // the latest few
    }

    /// <summary>The agent is done: its change is being committed, which isn't stopped half-way.</summary>
    public void Committing()
    {
        _result.Visibility = Visibility.Collapsed;
        Activity?.Invoke("Committing", "on " + Plan.From);
        Buttons();
    }

    /// <summary>It's a commit on the branch: which, how big, and how its tests went.</summary>
    public void Committed(LogCommit commit, IReadOnlyList<CommitFile> files, string? tests)
    {
        Commit = commit;
        Outcome = "committed";
        Note = $"(That change is commit {commit.Short} on {Plan.From}: {commit.Subject})";
        End("\uE73E", Theme.Current.Accent, commit.Subject, "", _review, _undo);
        (_files, _tests, _hunks) = (files, tests, 0);
        if (InCompare) Root.BorderBrush = Theme.B(Theme.Current.Accent); // the picked one keeps the accent
        ShowMeta();
    }

    /// <summary>A checkpoint (spec 8): Back to here shows on a landed change while later ones landed after it.</summary>
    public void ShowBackTo(bool on)
    {
        if (Outcome != "committed") on = false;
        _backTo.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>Back again after Back to here was undone: landed, as it was.</summary>
    public void Redone()
    {
        if (Commit is { } c) Committed(c, _files, _tests);
    }

    /// <summary>How many hunks it has, once they're counted: Review keeps or drops each.</summary>
    public void Hunks(int count)
    {
        if (Outcome != "committed" || Commit is null) return;
        _hunks = count;
        ShowMeta();
    }

    private IReadOnlyList<CommitFile> _files = [];
    private string? _tests;
    private int _hunks;

    private void ShowMeta()
    {
        if (Commit is not { } commit) return;
        var (p, files, tests) = (Theme.Current, _files, _tests);
        _meta.Inlines.Clear();
        _meta.Inlines.Add(new Run { Text = commit.Short, FontFamily = new FontFamily("Cascadia Mono, Consolas"), FontWeight = FontWeights.SemiBold, Foreground = Theme.B(p.AccentText) });
        var hunks = _hunks > 0 ? $"{_hunks} hunk{(_hunks == 1 ? "" : "s")} · " : "";
        _meta.Inlines.Add(new Run { Text = $"   {hunks}{files.Count} file{(files.Count == 1 ? "" : "s")} · " });
        _meta.Inlines.Add(new Run { Text = $"+{files.Sum(f => f.Added)}", FontWeight = FontWeights.SemiBold, Foreground = Theme.B(p.SuccessText) });
        _meta.Inlines.Add(new Run { Text = $" −{files.Sum(f => f.Removed)}", FontWeight = FontWeights.SemiBold, Foreground = Theme.B(p.CriticalText) });
        if (tests is null) return;
        _meta.Inlines.Add(new Run { Text = " · " });
        _meta.Inlines.Add(new Run { Text = "tests " + tests, Foreground = Theme.B(tests == "failed" ? p.CriticalText : p.Text2) });
    }

    /// <summary>The change is made but couldn't get onto the branch: it's kept, to try again.</summary>
    public void Blocked(string why)
    {
        Outcome = "blocked";
        Note = $"(That change is not on {Plan.From} yet: {why})";
        End("\uE7BA", Theme.Current.Warning, "Not committed on " + Plan.From, why, _retry, _discard);
    }

    /// <summary>It ended without a change to keep: stopped, or why.</summary>
    public void Failed(string why, bool stopped)
    {
        Outcome = stopped ? "stopped" : "failed";
        Note = stopped ? "(The developer stopped that change; nothing was kept.)" : "(That change failed; nothing was kept.)";
        End(stopped ? "\uE71A" : "\uE783", stopped ? Theme.Current.Text3 : Theme.Current.Critical, stopped ? "Stopped" : "Didn't finish", stopped ? "Nothing was changed." : why, _retry);
    }

    public void NoChange()
    {
        Outcome = "nochange";
        Note = "(No file needed changing.)";
        End("\uE73E", Theme.Current.Text3, "No changes", "No file needed changing.");
    }

    public void Undone()
    {
        Outcome = "undone";
        Note = $"(The developer undid commit {Commit?.Short}.)";
        End("\uE7A7", Theme.Current.Text3, Commit?.Subject ?? "", $"Undone: a new commit took {Commit?.Short} back.");
    }

    /// <summary>A commit from before Crew restarted that the repo no longer has (rebased, reset): what it was, no buttons.</summary>
    public void Gone(string why)
    {
        Outcome = "gone";
        Note = "(" + why + ")";
        End("\uE7BA", Theme.Current.Text3, Plan.Message, why);
    }

    public void Discarded()
    {
        Outcome = "discarded";
        Note = "(The developer threw that change away.)";
        End("\uE74D", Theme.Current.Text3, "Discarded", "Nothing was changed.");
    }

    /// <summary>A button press is being done: the buttons wait.</summary>
    public void Busy(bool busy)
    {
        foreach (var b in _buttons.Children.OfType<Control>()) b.IsEnabled = !busy;
    }

    private void End(string glyph, string color, string title, string meta, params Button[] buttons)
    {
        if (IsWorking && _took is null) _took = DateTimeOffset.Now - _started;
        IsWorking = false;
        _clock?.Stop();
        _time.Text = _took is { } took ? Clock(took) : "";
        _activity.Visibility = _stepsHead.Visibility = Visibility.Collapsed;
        _result.Visibility = Visibility.Visible;
        _badge.Background = Theme.B(color);
        _badgeIcon.Glyph = glyph;
        _badgeIcon.Foreground = Theme.B(Theme.Current.Page);
        _title.Text = title;
        _meta.Text = meta;
        Buttons(buttons);
        Ended?.Invoke();
    }

    private void Buttons(params Button[] shown)
    {
        foreach (var b in _buttons.Children) b.Visibility = shown.Contains(b) ? Visibility.Visible : Visibility.Collapsed;
        _buttons.Visibility = shown.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        if (_buttons.Parent is Border row) row.Visibility = _buttons.Visibility;
    }
}
