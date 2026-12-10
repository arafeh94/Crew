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
/// A change Ask Claude makes, in the Git tab's conversation: the agent's steps as it works, with Stop; then the commit
/// it became, with Review and Undo; or why there's none, with Try again. The page does the work (<see cref="GitPage"/>);
/// the card shows each state in place.
/// </summary>
internal sealed class GitChangeCard
{
    public string Id { get; } = Guid.NewGuid().ToString("N");
    public string Repo { get; }
    public GitPlan Plan { get; }
    public string Request { get; }

    /// <summary>The commit it became, once it's on the branch.</summary>
    public LogCommit? Commit { get; private set; }

    /// <summary>What became of it, for the conversation Claude is sent (null while it works).</summary>
    public string? Note { get; private set; }

    /// <summary>The buttons; the page runs them.</summary>
    public event Action? Stop, Review, Undo, Retry, Discard;

    public Border Root { get; }

    private readonly StackPanel _activity = new() { Spacing = 5 };
    private readonly Border _live;
    private readonly TextBlock _liveText = new() { FontSize = 13, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly TextBlock _liveMeta = new() { FontSize = 11.5, TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly Grid _result;
    private readonly Border _badge = new() { Width = 18, Height = 18, CornerRadius = new CornerRadius(9), VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 1, 0, 0) };
    private readonly FontIcon _badgeIcon = new() { FontSize = 10 };
    private readonly TextBlock _title = new() { FontSize = 13.5, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock _meta = new() { FontSize = 12, TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true };
    private readonly StackPanel _buttons = new() { Orientation = Orientation.Horizontal, Spacing = 8 };
    private readonly Button _stop = CrewButton("\uE71A", "Stop");
    private readonly Button _review = CrewButton("\uE8A5", "Review", primary: true);
    private readonly Button _undo = CrewButton("\uE7A7", "Undo");
    private readonly Button _retry = CrewButton("\uE72C", "Try again", primary: true);
    private readonly Button _discard = CrewButton("\uE74D", "Discard", text: true);
    private readonly Dictionary<int, (FontIcon Icon, TextBlock Text)> _steps = [];
    private readonly DispatcherTimer _clock = new() { Interval = TimeSpan.FromSeconds(1) };
    private DateTimeOffset _started;
    private string? _by;

    public GitChangeCard(string repo, GitPlan plan, string request)
    {
        (Repo, Plan, Request) = (repo, plan, request);
        var p = Theme.Current;
        _liveText.Foreground = _title.Foreground = Theme.B(p.Text1);
        _liveMeta.Foreground = Theme.B(p.Text3);
        _meta.Foreground = Theme.B(p.Text2);

        // Working: what it's on, how long, Stop.
        var liveRow = new Grid { ColumnSpacing = 10 };
        liveRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        liveRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        liveRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var words = new StackPanel { Spacing = 1, VerticalAlignment = VerticalAlignment.Center, Children = { _liveText, _liveMeta } };
        Grid.SetColumn(words, 1);
        Grid.SetColumn(_stop, 2);
        liveRow.Children.Add(new ProgressRing { Width = 14, Height = 14, IsActive = true, VerticalAlignment = VerticalAlignment.Center });
        liveRow.Children.Add(words);
        liveRow.Children.Add(_stop);
        _live = new Border { Background = Theme.B(p.Page), CornerRadius = new CornerRadius(8), Padding = new Thickness(12, 8, 8, 8), Child = liveRow };
        _clock.Tick += (_, _) => ShowClock();

        // Ended: what became of it.
        _badge.Child = _badgeIcon;
        _result = new Grid { ColumnSpacing = 10, Visibility = Visibility.Collapsed };
        _result.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        _result.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var ended = new StackPanel { Spacing = 3, Children = { _title, _meta } };
        Grid.SetColumn(ended, 1);
        _result.Children.Add(_badge);
        _result.Children.Add(ended);

        _stop.Click += (_, _) => Stop?.Invoke();
        _review.Click += (_, _) => Review?.Invoke();
        _undo.Click += (_, _) => Undo?.Invoke();
        _retry.Click += (_, _) => Retry?.Invoke();
        _discard.Click += (_, _) => Discard?.Invoke();
        foreach (var b in new[] { _review, _undo, _retry, _discard }) _buttons.Children.Add(b);

        Root = new Border
        {
            Background = Theme.B(p.Card2),
            BorderBrush = Theme.B(p.Border),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(12),
            Child = new StackPanel { Spacing = 10, Children = { _activity, _live, _result, _buttons } },
        };
        Buttons();
    }

    /// <summary>The copy of the branch is being made, then the agent works.</summary>
    public void Working(string? by)
    {
        (_by, Note) = (by, null);
        _activity.Children.Clear();
        _steps.Clear();
        _activity.Visibility = Visibility.Collapsed;
        _result.Visibility = Visibility.Collapsed;
        _live.Visibility = Visibility.Visible;
        _stop.Visibility = Visibility.Visible;
        _liveText.Text = "Making a copy of " + Plan.From;
        _started = DateTimeOffset.Now;
        ShowClock();
        _clock.Start();
        Buttons();
    }

    private void ShowClock()
    {
        var t = DateTimeOffset.Now - _started;
        var time = t.TotalHours >= 1 ? t.ToString(@"h\:mm\:ss") : t.ToString(@"m\:ss");
        _liveMeta.Text = string.Join(" · ", new[] { _by, time }.Where(x => !string.IsNullOrEmpty(x)));
    }

    /// <summary>A step the agent took: the newest is what it's on; the last few show above it, ticked.</summary>
    public void Step(AgentStep step)
    {
        if (_stop.Visibility != Visibility.Visible) return; // a late one: it's committing, or over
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
        _activity.Visibility = Visibility.Visible;
        while (_activity.Children.Count > 6) _activity.Children.RemoveAt(0); // the latest few
    }

    /// <summary>The agent is done: its change is being committed, which isn't stopped half-way.</summary>
    public void Committing()
    {
        _result.Visibility = Visibility.Collapsed;
        _live.Visibility = Visibility.Visible;
        _stop.Visibility = Visibility.Collapsed;
        _liveText.Text = "Committing on " + Plan.From;
        Buttons();
    }

    /// <summary>It's a commit on the branch: which, how big, and how its tests went.</summary>
    public void Committed(LogCommit commit, IReadOnlyList<CommitFile> files, string? tests)
    {
        Commit = commit;
        Note = $"(That change is commit {commit.Short} on {Plan.From}: {commit.Subject})";
        var p = Theme.Current;
        End("\uE73E", p.Accent, commit.Subject, "", _review, _undo);
        _meta.Inlines.Clear();
        _meta.Inlines.Add(new Run { Text = commit.Short, FontFamily = new FontFamily("Cascadia Mono, Consolas"), FontWeight = FontWeights.SemiBold, Foreground = Theme.B(p.AccentText) });
        _meta.Inlines.Add(new Run { Text = $"   {files.Count} file{(files.Count == 1 ? "" : "s")} · +{files.Sum(f => f.Added)} −{files.Sum(f => f.Removed)}" });
        if (tests is null) return;
        _meta.Inlines.Add(new Run { Text = " · " });
        _meta.Inlines.Add(new Run { Text = "tests " + tests, Foreground = Theme.B(tests == "failed" ? p.CriticalText : p.Text2) });
    }

    /// <summary>The change is made but couldn't get onto the branch: it's kept, to try again.</summary>
    public void Blocked(string why)
    {
        Note = $"(That change is not on {Plan.From} yet: {why})";
        End("\uE7BA", Theme.Current.Warning, "Not committed on " + Plan.From, why, _retry, _discard);
    }

    /// <summary>It ended without a change to keep: stopped, or why.</summary>
    public void Failed(string why, bool stopped)
    {
        Note = stopped ? "(The developer stopped that change; nothing was kept.)" : "(That change failed; nothing was kept.)";
        End(stopped ? "\uE71A" : "\uE783", stopped ? Theme.Current.Text3 : Theme.Current.Critical, stopped ? "Stopped" : "Didn't finish", stopped ? "Nothing was changed." : why, _retry);
    }

    public void NoChange()
    {
        Note = "(No file needed changing.)";
        End("\uE73E", Theme.Current.Text3, "No changes", "No file needed changing.");
    }

    public void Undone()
    {
        Note = $"(The developer undid commit {Commit?.Short}.)";
        End("\uE7A7", Theme.Current.Text3, Commit?.Subject ?? "", $"Undone: a new commit took {Commit?.Short} back.");
    }

    public void Discarded()
    {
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
        _clock.Stop();
        _activity.Visibility = _live.Visibility = _stop.Visibility = Visibility.Collapsed;
        _result.Visibility = Visibility.Visible;
        _badge.Background = Theme.B(color);
        _badgeIcon.Glyph = glyph;
        _badgeIcon.Foreground = Theme.B(Theme.Current.Page);
        _title.Text = title;
        _meta.Text = meta;
        Buttons(buttons);
    }

    private void Buttons(params Button[] shown)
    {
        foreach (var b in _buttons.Children) b.Visibility = shown.Contains(b) ? Visibility.Visible : Visibility.Collapsed;
        _buttons.Visibility = shown.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
    }
}
