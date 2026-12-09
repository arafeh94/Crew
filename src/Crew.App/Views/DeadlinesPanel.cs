using Crew.App.Services;
using Crew.Core.Board;
using Crew.Core.Jira;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using static Crew.App.Views.WindowHelpers;

namespace Crew.App.Views;

/// <summary>
/// Home's Your deadlines card, above AI suggested actions: every open task the user holds a role on (assignee, reporter,
/// QA, Lead…), nearest due date first (<see cref="MyDeadlines"/>). All, or Waiting for me: the ones they are the
/// assignee of now. One row per issue, built once and kept: the tabs show and hide rows, a reload re-orders them, and a
/// change to an issue (the issue hub) changes its row in place. Read on start, every 10 minutes, and on Home's refresh.
/// </summary>
public sealed class DeadlinesPanel
{
    private readonly AppHost _host = AppHost.Instance;
    private readonly Segments _tabs = new([("", "All"), ("", "Waiting for me")], new Thickness(0));
    private readonly StackPanel _list = new() { Spacing = 4 };
    private readonly HyperlinkButton _noDueToggle = new() { Padding = new Thickness(0), FontSize = 12.5, Visibility = Visibility.Collapsed };
    private readonly TextBlock _empty = new() { FontSize = 13, TextWrapping = TextWrapping.Wrap, Visibility = Visibility.Collapsed };
    private readonly Dictionary<string, Row> _rows = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, JiraIssue> _issues = new(StringComparer.OrdinalIgnoreCase);
    private IReadOnlyList<MyDeadline> _shown = [];
    private readonly Microsoft.UI.Dispatching.DispatcherQueueTimer _timer;
    private readonly Action _unhook;
    private bool _waitingOnly, _showNoDue, _loading, _loaded;

    public DeadlinesPanel()
    {
        var p = Theme.Current;
        _empty.Foreground = Theme.B(p.Text3);
        _empty.Text = "Nothing open with you on it.";
        _tabs.Root.Width = 300;
        _tabs.Root.HorizontalAlignment = HorizontalAlignment.Left;
        _tabs.Picked += i => { _waitingOnly = i == 1; Arrange(); };
        _noDueToggle.Click += (_, _) => { _showNoDue = !_showNoDue; Arrange(); };

        var order = new TextBlock { Text = "Nearest first", FontSize = 12, Foreground = Theme.B(p.Text3), VerticalAlignment = VerticalAlignment.Center };
        var bar = new Grid { ColumnSpacing = 12 };
        bar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        bar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(order, 1);
        bar.Children.Add(_tabs.Root);
        bar.Children.Add(order);

        _list.Children.Add(SkeletonCards(2));
        Root = Card(new StackPanel
        {
            Spacing = 12,
            Children = { Text("Your deadlines", "SubtitleTextBlockStyle"), bar, _list, _empty, _noDueToggle },
        });

        Action<IssuePatch> patched = p => App.RunOnUi(() => OnPatched(p));
        _host.Issues.Changed += patched;
        _timer = Microsoft.UI.Dispatching.DispatcherQueue.GetForCurrentThread().CreateTimer();
        _timer.Interval = TimeSpan.FromMinutes(10);
        _timer.Tick += (_, _) => _ = ReloadAsync();
        _timer.Start();
        _unhook = () => { _host.Issues.Changed -= patched; _timer.Stop(); };
        _ = ReloadAsync();
    }

    public Border Root { get; }

    /// <summary>Opens an issue (set by the window: Home's side panel, like a board row).</summary>
    public Action<string, IssuePreview>? Open { get; set; }

    /// <summary>Stops listening (the window that owns the card closed).</summary>
    public void Unhook() => _unhook();

    /// <summary>Reads the list from Jira again (Home's refresh, every 10 minutes).</summary>
    public async Task ReloadAsync()
    {
        if (_loading || !_host.IsConfigured) return;
        _loading = true;
        try
        {
            var mine = await _host.MyDeadlinesAsync(CancellationToken.None);
            _issues.Clear();
            foreach (var d in mine) _issues[d.Issue.Key] = d.Issue;
            Show(mine);
        }
        catch (Exception ex)
        {
            Log.Write("deadlines: couldn't read them: " + ex.Message);
            if (!_loaded) { _list.Children.Clear(); _empty.Text = "Couldn't read your deadlines."; _empty.Visibility = Visibility.Visible; }
        }
        finally { _loading = false; }
    }

    /// <summary>A change to a listed issue: its row follows; done, it leaves the list.</summary>
    private void OnPatched(IssuePatch patch)
    {
        if (!_issues.TryGetValue(patch.Key, out var old)) return;
        _issues[patch.Key] = patch.ApplyTo(old);
        if (_host.Settings.MyAccountId is not { } me) return;
        Show(MyDeadlines.Of(_issues.Values, me, _host.RoleNames));
    }

    private void Show(IReadOnlyList<MyDeadline> mine)
    {
        var started = System.Diagnostics.Stopwatch.StartNew();
        if (!_loaded) { _list.Children.Clear(); _loaded = true; }
        var today = Deadline.Today(DateTimeOffset.Now);
        foreach (var d in mine)
        {
            if (!_rows.TryGetValue(d.Issue.Key, out var row)) _rows[d.Issue.Key] = row = Build(d.Issue.Key);
            row.Fill(d, today);
        }
        foreach (var gone in _rows.Keys.Except(mine.Select(d => d.Issue.Key), StringComparer.OrdinalIgnoreCase).ToList())
        {
            _list.Children.Remove(_rows[gone].Root);
            _rows.Remove(gone);
        }
        _shown = mine;
        Arrange();
        if (started.ElapsedMilliseconds > 30) Log.Write($"timing: deadlines {mine.Count} rows in {started.ElapsedMilliseconds} ms");
    }

    /// <summary>The kept rows in order, the tab's filter and the no-due-date toggle applied: nothing is built here.</summary>
    private void Arrange()
    {
        var withDue = _shown.Where(d => d.Issue.Due is not null).ToList();
        var noDue = _shown.Where(d => d.Issue.Due is null).ToList();
        _tabs.SetLabel(0, $"All  {_shown.Count}");
        _tabs.SetLabel(1, $"Waiting for me  {_shown.Count(d => d.WaitingForMe)}");
        var order = withDue.Concat(noDue).Select(d => _rows[d.Issue.Key].Root).ToList();
        if (!_list.Children.SequenceEqual(order))
        {
            _list.Children.Clear();
            foreach (var e in order) _list.Children.Add(e);
        }
        var visible = 0;
        foreach (var d in _shown)
        {
            var show = (!_waitingOnly || d.WaitingForMe) && (d.Issue.Due is not null || _showNoDue);
            _rows[d.Issue.Key].Root.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
            if (show) visible++;
        }
        var hidden = noDue.Count(d => !_waitingOnly || d.WaitingForMe);
        _noDueToggle.Content = _showNoDue ? "Hide the ones with no due date" : $"+ {hidden} with no due date";
        _noDueToggle.Visibility = hidden > 0 ? Visibility.Visible : Visibility.Collapsed;
        _empty.Text = _waitingOnly ? "Nothing waiting for you." : "Nothing open with you on it.";
        _empty.Visibility = _loaded && visible == 0 && hidden == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private Row Build(string key)
    {
        var p = Theme.Current;
        var row = new Row
        {
            DateTop = new TextBlock { FontSize = 13, FontWeight = FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Center },
            DateBottom = new TextBlock { FontSize = 11, HorizontalAlignment = HorizontalAlignment.Center },
            Key = new TextBlock { Text = key, FontWeight = FontWeights.SemiBold, Foreground = Theme.B(p.AccentText) },
            Title = new TextBlock { TextTrimming = TextTrimming.CharacterEllipsis, Foreground = Theme.B(p.Text1) },
            Meta = new TextBlock { FontSize = 12, Foreground = Theme.B(p.Text2), TextTrimming = TextTrimming.CharacterEllipsis },
            Waiting = Pill("Waiting for you", p.AccentText),
        };
        row.Block = new Border
        {
            Width = 76,
            MinHeight = 44,
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(4, 4, 4, 5),
            VerticalAlignment = VerticalAlignment.Center,
            Child = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Spacing = 1, Children = { row.DateTop, row.DateBottom } },
        };
        var line1 = new Grid { ColumnSpacing = 8 };
        line1.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        line1.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        Grid.SetColumn(row.Title, 1);
        line1.Children.Add(row.Key);
        line1.Children.Add(row.Title);
        var text = new StackPanel { Spacing = 3, VerticalAlignment = VerticalAlignment.Center, Children = { line1, row.Meta } };
        row.Waiting.VerticalAlignment = VerticalAlignment.Center;
        var grid = new Grid { ColumnSpacing = 12 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(text, 1);
        Grid.SetColumn(row.Waiting, 2);
        grid.Children.Add(row.Block);
        grid.Children.Add(text);
        grid.Children.Add(row.Waiting);
        var card = new Border
        {
            Background = Theme.B(p.Card, 0),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(6),
            Child = grid,
        };
        row.Root = Pressable(card, () =>
        {
            if (row.Shown is not { } d) return;
            var i = d.Issue;
            Open?.Invoke(i.Key, new IssuePreview(i.Summary, i.Type, i.Status, DateTimeOffset.UtcNow - (i.StatusCategoryChanged ?? i.Updated), i.Priority, Due: i.Due));
        });
        return row;
    }

    private static Border Pill(string text, string hex) => new()
    {
        Background = Theme.Soft(hex),
        CornerRadius = new CornerRadius(10),
        Padding = new Thickness(9, 2, 9, 3),
        Child = new TextBlock { Text = text, FontSize = 11.5, FontWeight = FontWeights.SemiBold, Foreground = Theme.B(hex) },
    };

    /// <summary>One issue's row: its parts, changed in place by <see cref="Fill"/>.</summary>
    private sealed class Row
    {
        public Border Root { get; set; } = null!;
        public Border Block { get; set; } = null!;
        public required TextBlock DateTop { get; init; }
        public required TextBlock DateBottom { get; init; }
        public required TextBlock Key { get; init; }
        public required TextBlock Title { get; init; }
        public required TextBlock Meta { get; init; }
        public required Border Waiting { get; init; }
        public MyDeadline? Shown { get; private set; }

        public void Fill(MyDeadline d, DateOnly today)
        {
            if (Shown is { } was && was == d) return;
            Shown = d;
            var p = Theme.Current;
            var i = d.Issue;
            if (i.Due is { } due)
            {
                var tone = Deadline.Tone(due, today);
                var hex = Theme.Due(tone);
                Set(DateTop, due == today ? "Today" : Deadline.Short(due));
                Set(DateBottom, due == today ? Deadline.Short(due) : Deadline.Far(due, today));
                DateTop.Foreground = Theme.B(tone == DueTone.Later ? p.Text1 : hex);
                DateBottom.Foreground = Theme.B(hex);
                Block.Background = tone == DueTone.Later ? Theme.B(p.Card2) : Theme.Soft(hex);
            }
            else
            {
                Set(DateTop, "No date");
                Set(DateBottom, "");
                DateTop.Foreground = Theme.B(p.Text3);
                Block.Background = Theme.B(p.Card2);
            }
            DateBottom.Visibility = DateBottom.Text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
            Set(Title, i.Summary);
            Set(Meta, $"{i.Status} · you: {string.Join(", ", d.Roles)}");
            Waiting.Visibility = d.WaitingForMe ? Visibility.Visible : Visibility.Collapsed;
        }

        private static void Set(TextBlock t, string text) { if (t.Text != text) t.Text = text; }
    }
}
