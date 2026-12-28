using Crew.App.Services;
using Crew.Core.Ask;
using Crew.Core.Jira;
using Crew.Core.Teams;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Windows.System;
using static Crew.App.Views.WindowHelpers;

namespace Crew.App.Views;

/// <summary>
/// Ask Crew (Ctrl+Shift+Space, inside Crew's window only): a box over the dimmed page. It starts from the tab it was
/// opened on, shown as a tag (its ✕ asks about everything), answers a question with the issues behind it, and shows
/// what it was asked to do as steps to check: nothing runs until the button is clicked (<see cref="AskHost.RunAsync"/>).
/// Closing only hides it: the conversation, and an answer on its way, are there when it opens again, on any tab, until New.
/// </summary>
internal sealed class AskBox
{
    private const double BoxWidth = 640;
    private const int RecentShown = 3;

    private readonly Grid _root;
    private readonly TextBox _box;
    private readonly Border _tag;
    private readonly TextBlock _tagText;
    private readonly StackPanel _body = new() { Spacing = 12 };
    private readonly StackPanel _choose;
    private readonly List<(Border Row, Border Lit, string Text)> _rows = [];
    private int _lit;
    private AskPlace _place = AskPlace.Everything;
    private readonly List<AskTurn> _turns = [];
    private CancellationTokenSource? _asking;
    private bool _running;
    /// <summary>A question was asked: its answer (or error) shows, not the suggestions.</summary>
    private bool _asked;
    private readonly Button _new = new() { Content = "New", Padding = new Thickness(10, 3, 10, 4), FontSize = 12.5, HorizontalAlignment = HorizontalAlignment.Left, Visibility = Visibility.Collapsed };
    private DependencyObject? _focusBefore;

    public AskBox()
    {
        var p = Theme.Current;
        _box = ComposerKit.Prompt("Ask, or say what to do", 18, 24, 1, 4);
        _box.VerticalAlignment = VerticalAlignment.Center;
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(_box, "Ask Crew");
        _box.TextChanged += (_, _) => Light(_lit);

        _tagText = new TextBlock { FontSize = 12.5, FontWeight = FontWeights.SemiBold, Foreground = Theme.B(p.AccentText), VerticalAlignment = VerticalAlignment.Center, MaxWidth = 200, TextTrimming = TextTrimming.CharacterEllipsis };
        var off = ToolButton("\uE711", "Ask about everything", 9, 20);
        off.Click += (_, _) => { _place = AskPlace.Everything; ShowPlace(); if (!_asked) ShowStart(); _box.Focus(FocusState.Programmatic); };
        _tag = new Border
        {
            Background = Theme.B(p.Card2), CornerRadius = new CornerRadius(6), Padding = new Thickness(9, 3, 4, 3), VerticalAlignment = VerticalAlignment.Center,
            Child = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, Children = { _tagText, off } },
        };

        var spark = new FontIcon { Glyph = "\uE945", FontSize = 16, Foreground = Theme.B(p.AccentText), VerticalAlignment = VerticalAlignment.Center };
        var enter = Key("Enter");
        var ask = new Grid { ColumnSpacing = 12, Padding = new Thickness(20, 14, 20, 14) };
        foreach (var w in new[] { GridLength.Auto, GridLength.Auto, new GridLength(1, GridUnitType.Star), GridLength.Auto }) ask.ColumnDefinitions.Add(new ColumnDefinition { Width = w });
        Grid.SetColumn(_tag, 1);
        Grid.SetColumn(_box, 2);
        Grid.SetColumn(enter, 3);
        ask.Children.Add(spark);
        ask.Children.Add(_tag);
        ask.Children.Add(_box);
        ask.Children.Add(enter);

        _choose = Hints(("\u2191\u2193", "Choose"));
        _new.Click += (_, _) =>
        {
            if (_running) return;
            Stop();
            _turns.Clear();
            _box.Text = "";
            ShowStart();
            _box.Focus(FocusState.Programmatic);
        };
        var hints = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center, Children = { _choose, Hints(("Esc", "Close")) } };
        var foot = new Grid { Padding = new Thickness(20, 9, 20, 9), Children = { _new, hints } };
        var scroll = new ScrollViewer { Content = _body, Padding = new Thickness(20, 16, 20, 18), VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
        var panel = new Border
        {
            Width = BoxWidth, Background = Theme.B(p.Card), BorderBrush = Theme.B(p.Border), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(12),
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(24, 96, 24, 24),
            Child = new StackPanel { Children = { ask, Rule(), scroll, Rule(), foot } },
        };
        panel.Tapped += (_, e) => e.Handled = true;
        _root = new Grid { Background = Theme.B(p.Page, 0xB0), Visibility = Visibility.Collapsed, Children = { panel } };
        _root.Tapped += (_, _) => Close();
        _root.SizeChanged += (_, e) =>
        {
            scroll.MaxHeight = Math.Max(120, e.NewSize.Height - 96 - 24 - 170);
            panel.Width = Math.Min(BoxWidth, Math.Max(280, e.NewSize.Width - 48));
        };
        _root.PreviewKeyDown += OnKey;
    }

    public UIElement Root => _root;

    public bool IsOpen => _root.Visibility == Visibility.Visible;

    public void Open(AskPlace place)
    {
        if (IsOpen) { _box.Focus(FocusState.Programmatic); return; }
        _focusBefore = _root.XamlRoot is { } root ? FocusManager.GetFocusedElement(root) as DependencyObject : null;
        _place = place;
        ShowPlace(); // the next question is about the tab on screen now; the answer shown stays
        if (!_asked) ShowStart();
        _root.Visibility = Visibility.Visible;
        _box.Focus(FocusState.Programmatic);
        _box.SelectAll();
    }

    public void Close()
    {
        if (!IsOpen || _running) return; // approved steps finish first
        _root.Visibility = Visibility.Collapsed;
        if (_focusBefore is FrameworkElement { IsLoaded: true } was) was.Focus(FocusState.Programmatic);
        _focusBefore = null;
    }

    private void Stop()
    {
        _asking?.Cancel();
        _asking = null;
    }

    private void OnKey(object sender, KeyRoutedEventArgs e)
    {
        var inBox = ReferenceEquals(e.OriginalSource, _box);
        switch (e.Key)
        {
            case VirtualKey.Escape:
                e.Handled = true;
                if (_asking is null) Close();
                else { Stop(); ShowStart(); }
                break;
            case VirtualKey.Enter when inBox:
                if (Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Shift).HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down)) return;
                e.Handled = true;
                if (_box.Text.Trim().Length > 0) _ = AskAsync(_box.Text);
                else if (_rows.Count > 0) _ = AskAsync(_rows[_lit].Text);
                break;
            case VirtualKey.Down or VirtualKey.Up when inBox && _rows.Count > 0 && _box.Text.Length == 0:
                e.Handled = true;
                Light((_lit + (e.Key == VirtualKey.Down ? 1 : _rows.Count - 1)) % _rows.Count);
                break;
        }
    }

    private void ShowPlace()
    {
        _tag.Visibility = _place.Kind == AskPlaceKind.Everything ? Visibility.Collapsed : Visibility.Visible;
        _tagText.Text = _place.Label;
    }

    // ---- Before a question ----

    private void ShowStart()
    {
        _asked = false;
        _new.Visibility = Visibility.Collapsed;
        _rows.Clear();
        var (head, tries) = AskCrew.Suggest(_place);
        Show(List(head, tries));
        if (AskHost.Recent.All.Take(RecentShown).ToList() is { Count: > 0 } recent)
            _body.Children.Add(List("RECENT", recent.Select(r => (r.Text.ReplaceLineEndings(" "), ChatView.ListTime(r.At, DateTimeOffset.Now)))));
        _choose.Visibility = Visibility.Visible;
        Light(0);
    }

    private StackPanel List(string head, IEnumerable<(string Text, string Note)> rows)
    {
        var list = new StackPanel { Spacing = 2, Children = { Caption(head) } };
        foreach (var (text, note) in rows)
        {
            var lit = new Border { Background = Theme.B(Theme.Current.Card2), CornerRadius = new CornerRadius(6), Opacity = 0 };
            var words = new TextBlock { Text = text, FontSize = 14, Foreground = Theme.B(Theme.Current.Text1), TextTrimming = TextTrimming.CharacterEllipsis };
            var line = Between(words, Small(note, Theme.Current.Text3));
            line.Padding = new Thickness(12, 8, 12, 8);
            var row = Pressable(new Border { CornerRadius = new CornerRadius(6), Background = Theme.B(Theme.Current.Card, 0), Child = new Grid { Children = { lit, line } } }, () => _ = AskAsync(text));
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(row, text);
            _rows.Add((row, lit, text));
            list.Children.Add(row);
        }
        return list;
    }

    /// <summary>The row Enter picks; none while something is typed.</summary>
    private void Light(int at)
    {
        _lit = at;
        for (var i = 0; i < _rows.Count; i++) _rows[i].Lit.Opacity = i == at && _box.Text.Length == 0 ? 1 : 0;
    }

    // ---- Asking ----

    /// <param name="about">The tab it was first asked from, when carrying on.</param>
    /// <param name="goOn">Carries on with the same request, now that its approved Crew tools have given their results.</param>
    private async Task AskAsync(string question, bool goOn = false, AskPlace? about = null)
    {
        question = question.Trim();
        if (_running || question.Length == 0) return;
        var before = _asked && _asking is null ? _body.Children.ToArray() : null; // the answer on screen
        Stop();
        var cts = _asking = new CancellationTokenSource();
        bool Mine() => ReferenceEquals(_asking, cts);
        var place = about ?? _place;
        _asked = true;
        _new.Visibility = Visibility.Visible;
        _box.Text = question;
        _rows.Clear();
        _choose.Visibility = Visibility.Collapsed;
        var doing = Small("", Theme.Current.Text2);
        Show(doing, SkeletonLines(3));
        if (!goOn) AskHost.Recent.Add(question, DateTimeOffset.Now);
        try
        {
            var (reply, error) = await AskHost.AskAsync(goOn ? question + "\n(The steps approved so far ran; their results are above. Answer from them, or give only the steps still missing.)" : question, place, [.. _turns], line => _root.DispatcherQueue.TryEnqueue(() => { if (Mine()) doing.Text = line + "…"; }), cts.Token);
            if (!Mine()) return;
            if (reply is null) { ShowError(question, error ?? "No answer came back."); return; }
            var issues = IssuesAsync(reply.Issues, cts.Token);
            var steps = await AskHost.PrepareAsync(reply.Steps, cts.Token);
            var shown = await issues;
            if (!Mine()) return;
            // Only opening something changes nothing: no approval to ask for.
            // Closed meanwhile, it waits as a step: a tab opening by itself would take the user from their work.
            if (IsOpen && steps is [{ Ready: true } only] && AskSteps.Shows(only.Step))
            {
                _asking = null;
                if (before is not null) Show(before); // "open the first one": the answer it came from is still there after
                else { _box.Text = ""; ShowStart(); }
                Close();
                try { await AskHost.RunAsync(steps[0], (_, _) => { }, CancellationToken.None); }
                catch (Exception ex) { Toast(_root, ex.Message, error: true); }
                return;
            }
            _turns.Add(new AskTurn(question, reply.Answer + (reply.Steps.Count > 0 ? " (proposed: " + string.Join("; ", reply.Steps.Select(x => $"{x.Type} {x.Issue}{x.Jql} {x.To} {x.Text}")) + ")" : "")));
            ShowReply(question, place, reply, shown, steps);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            Log.Write("ask crew: " + ex.Message);
            if (Mine()) ShowError(question, ex.Message);
        }
        finally
        {
            if (ReferenceEquals(_asking, cts))
            {
                _asking = null;
                if (IsOpen)
                {
                    _box.Focus(FocusState.Programmatic);
                    _box.SelectAll(); // typing now asks the next thing
                }
            }
            cts.Dispose();
        }
    }

    private static async Task<IReadOnlyList<JiraIssue>> IssuesAsync(IReadOnlyList<string> keys, CancellationToken ct)
    {
        if (keys.Count == 0) return [];
        var known = (AppHost.Instance.OpenIssues.Kept ?? []).Where(i => keys.Contains(i.Key)).ToDictionary(i => i.Key);
        var missing = keys.Where(k => !known.ContainsKey(k)).ToList();
        if (missing.Count > 0)
            try { foreach (var i in await AppHost.Instance.IssuesAsync(missing, ct)) known[i.Key] = i; }
            catch (Exception ex) when (ex is not OperationCanceledException) { Log.Write("ask crew: issues: " + ex.Message); }
        return keys.Where(known.ContainsKey).Select(k => known[k]).ToList(); // a key Jira doesn't know isn't shown
    }

    private void ShowError(string question, string why)
    {
        var again = CrewButton("\uE72C", "Try again");
        again.HorizontalAlignment = HorizontalAlignment.Left;
        again.Click += (_, _) => _ = AskAsync(question);
        Show(Words("Couldn't answer: " + why), again);
    }

    private void ShowReply(string question, AskPlace place, AskReply reply, IReadOnlyList<JiraIssue> issues, AskTodo[] steps)
    {
        Show();
        if (reply.Answer.Length > 0) _body.Children.Add(Words(reply.Answer));
        foreach (var i in steps.Length == 0 ? issues : []) _body.Children.Add(IssueCard(i));
        if (steps.Length > 0) { ShowSteps(question, place, steps); return; }
        if (reply.Next.Count == 0) return;
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        foreach (var n in reply.Next)
        {
            var b = CrewButton("\uE945", n.Label, primary: row.Children.Count == 0);
            b.Click += (_, _) => _ = AskAsync(n.Say);
            row.Children.Add(b);
        }
        _body.Children.Add(row);
    }

    private Border IssueCard(JiraIssue i)
    {
        var p = Theme.Current;
        var key = new TextBlock { Text = i.Key, FontSize = 14, FontWeight = FontWeights.SemiBold, Foreground = Theme.B(p.AccentText) };
        var left = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { key, Small(i.Assignee?.DisplayName ?? "Unassigned", p.Text2) } };
        var card = Card(new StackPanel { Spacing = 4, Children = { Between(left, StatusPill(i.Status)), new TextBlock { Text = i.Summary, FontSize = 14, Foreground = Theme.B(p.Text1), TextWrapping = TextWrapping.Wrap } } });
        return Pressable(card, () => { Close(); App.OpenIssue(i.Key); });
    }

    // ---- Steps to approve ----

    private void ShowSteps(string question, AskPlace place, AskTodo[] steps)
    {
        var go = CrewButton("\uE73E", "", primary: true);
        var cancel = new Button { Content = "Cancel" };
        CancellationTokenSource? stop = null;
        cancel.Click += (_, _) => { if (_running) stop?.Cancel(); else Close(); };
        void Update()
        {
            var left = steps.Where(s => s.On && !s.Done).ToList();
            Relabel(go, "\uE73E", left.Count switch { 1 when steps.Length == 1 => Verb(left[0]), 2 when steps.Length == 2 => "Do both", 0 or 1 => "Do it", _ => $"Do all {left.Count}" });
            go.IsEnabled = !_running && left.Count > 0 && left.All(s => s.Ready);
            cancel.Content = _running ? "Stop" : "Cancel";
        }
        var cards = steps.Select(s => new StepCard(s, Update)).ToList();
        foreach (var c in cards) _body.Children.Add(c.Root);
        go.Click += async (_, _) =>
        {
            if (_running) return;
            _running = true;
            _box.IsEnabled = false;
            var ok = true;
            var cts = stop = new CancellationTokenSource();
            foreach (var c in cards) c.Lock(true);
            Update();
            // In order, and no further once one fails: a message can speak of a move that didn't happen. What takes the
            // user elsewhere (a new issue's box, a tab) comes last.
            foreach (var c in cards.Where(c => c.Todo is { On: true, Done: false }).OrderBy(c => Leaves(c.Todo)))
            {
                try
                {
                    c.Todo.Error = null;
                    if (Leaves(c.Todo)) { _running = false; _box.IsEnabled = true; Close(); }
                    await AskHost.RunAsync(c.Todo, c.Progress, cts.Token);
                    c.Todo.Done = true;
                }
                catch (OperationCanceledException)
                {
                    c.Todo.Error = c.Todo.ForIssues ? $"Stopped: {c.Todo.Finished.Count} of {c.Todo.Issues.Count} done." : "Stopped. Part of it may be done.";
                    ok = false;
                }
                catch (Exception ex)
                {
                    c.Todo.Error = ex.Message;
                    ok = false;
                    Log.Write($"ask crew: {c.Todo.Type} failed: {ex.Message.ReplaceLineEndings(" ")}");
                }
                c.Refresh();
                if (!ok) break;
            }
            _running = false;
            stop = null;
            _box.IsEnabled = true;
            foreach (var c in cards) c.Lock(false);
            Update();
            if (ok)
            {
                go.Visibility = Visibility.Collapsed;
                cancel.Content = "Close";
            }
            _turns.Add(new AskTurn("(I approved the steps)", string.Join("; ", steps.Select(s => $"{s.Type} {(s.Issues.Count is > 0 and <= 10 ? string.Join(",", s.Issues.Select(i => i.Key)) : "")}: {(s.Done ? "done" : s.Error ?? "not done")}")),
                string.Join("\n", steps.Where(s => s.Result.Length > 0).Select(s => $"{s.Step.To}: {s.Result}"))));
            // A tool's result is what the request was after, or what its next step needs.
            if (ok && steps.Any(s => s.Result.Length > 0 && !AskSteps.Shows(s.Step))) { _ = AskAsync(question, goOn: true, place); return; }
            if (!IsOpen) return;
            _box.Focus(FocusState.Programmatic);
            _box.SelectAll();
        };
        Update();
        _body.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { go, cancel } });
    }

    private static bool Leaves(AskTodo t) => t.Type == AskSteps.Create || AskSteps.Shows(t.Step);

    private static string Verb(AskTodo t) => t.Type switch
    {
        AskSteps.Move => t.Issues.Count > 1 ? $"Move {t.Issues.Count}" : "Move", AskSteps.Comment => "Comment", AskSteps.Assign => t.Unassign ? "Unassign" : "Assign",
        AskSteps.Message => "Send", AskSteps.Create => "Open New issue", AskSteps.Merge => "Merge", _ => "Do it",
    };

    /// <summary>One step: on or off, what it does, and Edit (its status, its person or its words).</summary>
    private sealed class StepCard
    {
        public AskTodo Todo { get; }
        public Border Root { get; }
        private readonly CheckBox _on = new() { MinWidth = 0, Padding = new Thickness(0), VerticalAlignment = VerticalAlignment.Center };
        private readonly FontIcon _done = new() { Glyph = "\uE73E", FontSize = 14, Foreground = Theme.B(Theme.Current.Success), Visibility = Visibility.Collapsed };
        private readonly TextBlock _title = new() { FontSize = 14, FontWeight = FontWeights.SemiBold, Foreground = Theme.B(Theme.Current.Text1), TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
        private readonly TextBlock _words = new() { FontSize = 14, Foreground = Theme.B(Theme.Current.Text2), TextWrapping = TextWrapping.Wrap };
        private readonly TextBox _edit = new() { AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MaxHeight = 180, Visibility = Visibility.Collapsed };
        /// <summary>A group's issues, all of them, scrolling; in Edit a line each, a removed line is left out.</summary>
        private readonly TextBlock _list = new() { FontSize = 12.5, Foreground = Theme.B(Theme.Current.Text2), TextWrapping = TextWrapping.Wrap };
        private readonly ScrollViewer _listHost;
        private readonly TextBlock _note = new() { FontSize = 12.5, Foreground = Theme.B(Theme.Current.WarningText), TextWrapping = TextWrapping.Wrap };
        private readonly TextBlock _error = new() { FontSize = 12.5, Foreground = Theme.B(Theme.Current.CriticalText), TextWrapping = TextWrapping.Wrap };
        private readonly Button _change = new() { Content = "Edit", FontSize = 12.5, Padding = new Thickness(8, 3, 8, 3), MinHeight = 0 };

        public StepCard(AskTodo todo, Action changed)
        {
            Todo = todo;
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(_on, "Do this step");
            _on.IsChecked = todo.On;
            _on.Click += (_, _) => { todo.On = _on.IsChecked == true; changed(); };
            _listHost = new ScrollViewer { Content = _list, MaxHeight = 170, Padding = new Thickness(0, 0, 12, 0) };
            _found = todo.Issues;
            _edit.Text = EditsList ? Lines(todo.Issues) : todo.Text;
            _edit.TextChanged += (_, _) =>
            {
                if (_edit.Visibility != Visibility.Visible) return;
                if (EditsList)
                {
                    var kept = _edit.Text.Split(['\r', '\n']).Select(l => l.Trim().Split(' ')[0].ToUpperInvariant()).ToHashSet();
                    todo.Issues = _found.Where(i => kept.Contains(i.Key)).ToList();
                }
                else todo.Text = _edit.Text;
                changed();
            };
            _change.Click += (_, _) =>
            {
                // Someone still to be picked comes before the words.
                if (Picks) Pick(changed);
                else
                {
                    var editing = _edit.Visibility == Visibility.Visible;
                    _edit.Visibility = editing ? Visibility.Collapsed : Visibility.Visible;
                    Refresh();
                    if (!editing) _edit.Focus(FocusState.Programmatic);
                }
            };
            var left = new Grid { ColumnSpacing = 10 };
            left.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            left.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            var mark = new Grid { Children = { _on, _done } };
            Grid.SetColumn(_title, 1);
            left.Children.Add(mark);
            left.Children.Add(_title);
            Root = Card(new StackPanel { Spacing = 8, Children = { Between(left, _change), _words, _listHost, _edit, _note, _error } });
            Refresh();
        }

        private IReadOnlyList<JiraIssue> _found;

        /// <summary>Edit changes which issues of a group it's for (a group's comment keeps Edit for its words).</summary>
        private bool EditsList => Todo.Issues.Count + _found.Count > 1 && Todo.Type != AskSteps.Comment;

        /// <summary>Edit is a choice: a single issue's status or person, or one that is still missing.</summary>
        private bool Picks => Todo switch
        {
            { Type: AskSteps.Move } => Todo.Moves.Count > 0 && (_found.Count == 1 || !Todo.Ready),
            { Type: AskSteps.Assign } => _found.Count == 1 || !Todo.Ready,
            { Type: AskSteps.Message } => !Todo.Ready && Todo is { Chat: null, Person: null },
            _ => false,
        };

        private bool Editable => Picks || EditsList || Todo.Type is AskSteps.Comment or AskSteps.Message or AskSteps.Create;

        private static string Lines(IEnumerable<JiraIssue> all) => string.Join("\n", all.Select(i => $"{i.Key}  {i.Summary.ReplaceLineEndings(" ")}"));

        private void Pick(Action changed)
        {
            var move = Todo.Type == AskSteps.Move;
            var picker = new SearchPicker("", move ? "Search statuses" : "Search people") { Command = true };
            var team = AppHost.Instance.Settings.Team;
            picker.Set(move ? Todo.Moves.Values.SelectMany(m => m).Select(m => m.ToStatus).Distinct().Select(m => new SearchPicker.Choice(m, m)).ToList()
                : team.Select(m => new SearchPicker.Choice(m.AccountId, PeopleNames.Of(m))).ToList(), "");
            picker.Changed += id =>
            {
                Todo.Error = null;
                if (move) { Todo.Issues = _found; Todo.Note = null; AskHost.SetStatus(Todo, id); }
                else Todo.Person = team.FirstOrDefault(m => m.AccountId == id);
                Refresh();
                changed();
            };
            picker.OpenAt(_change);
        }

        public void Lock(bool on)
        {
            _on.IsEnabled = _change.IsEnabled = _edit.IsEnabled = !on;
            if (!on || _edit.Visibility != Visibility.Visible) return;
            _edit.Visibility = Visibility.Collapsed; // what runs is what shows
            Refresh();
        }

        public void Progress(int done, int all)
        {
            if (all > 1) _words.Text = $"{done} of {all}";
            _words.Visibility = all > 1 ? Visibility.Visible : _words.Visibility;
        }

        public void Refresh()
        {
            var t = Todo;
            var many = t.Issues.Count > 1;
            var on = t.Issues.Count == 1 ? t.Issues[0].Key : $"{t.Issues.Count} tasks";
            var to = t.Chat is { } c ? c.Kind == ChatKind.OneOnOne ? c.Title : $"{c.Title} · {c.Members.Count + 1} people" : t.Person is { } who ? PeopleNames.Of(who) : t.Step.To;
            _title.Text = t.Type switch
            {
                AskSteps.Move => $"Move {on} to {(t.Status.Length > 0 ? t.Status : t.Step.To)}", AskSteps.Comment => "Comment on " + on,
                AskSteps.Assign => t.Unassign ? "Unassign " + on : $"Assign {on} to {to}", AskSteps.Priority => $"Set {on} to {t.Step.To} priority",
                AskSteps.Due => t.Step.To.Length > 0 ? $"Make {on} due {t.Step.To}" : "Clear the due date of " + on,
                AskSteps.Message => "Message " + to, AskSteps.Merge => "Merge " + t.Step.To, AskSteps.Open => "Open " + t.Step.To,
                AskSteps.Jira => (t.Step.Title.Length > 0 ? t.Step.Title : "Change Jira") + (t.ForIssues ? " · " + on : ""), 
                AskSteps.Tool => t.Step.Title.Length > 0 ? t.Step.Title : t.Step.To, _ => "Open New issue with this",
            };
            var editing = _edit.Visibility == Visibility.Visible && !t.Done;
            _words.Text = t.Type switch
            {
                AskSteps.Move => string.Join(", ", t.Issues.GroupBy(i => i.Status).Select(g => many ? $"{g.Count()} from {g.Key}" : $"{g.Key}  \u2192  {t.Status}")),
                AskSteps.Merge => t.Text.Length > 0 ? t.Text : "merge",
                AskSteps.Jira or AskSteps.Tool => t.Step.To + (t.Text.Length > 0 ? "\n" + t.Text : ""), // exactly what is sent
                AskSteps.Comment or AskSteps.Message or AskSteps.Create => t.Text,
                _ => many ? "" : t.Issues.FirstOrDefault()?.Summary ?? "",
            };
            _words.Visibility = _words.Text.Length == 0 || editing && !EditsList ? Visibility.Collapsed : Visibility.Visible;
            _list.Text = many ? Lines(t.Issues) : "";
            _listHost.Visibility = many && !(editing && EditsList) ? Visibility.Visible : Visibility.Collapsed;
            if (!editing) _edit.Visibility = Visibility.Collapsed;
            _change.Content = editing ? "Done" : t.Ready || !Picks ? "Edit" : "Pick";
            _change.Visibility = t.Done || !Editable ? Visibility.Collapsed : Visibility.Visible;
            _on.Visibility = t.Done ? Visibility.Collapsed : Visibility.Visible;
            _done.Visibility = t.Done ? Visibility.Visible : Visibility.Collapsed;
            _note.Text = t.Note ?? "";
            _note.Visibility = t.Note is null || t.Done && t.Type is AskSteps.Jira or AskSteps.Tool ? Visibility.Collapsed : Visibility.Visible;
            _error.Text = t.Error ?? "";
            _error.Visibility = t.Error is null ? Visibility.Collapsed : Visibility.Visible;
        }
    }

    // ---- Small parts ----

    private void Show(params UIElement[] parts)
    {
        _body.Children.Clear();
        foreach (var x in parts) _body.Children.Add(x);
    }

    private static TextBlock Words(string text) => new()
    {
        Text = text, FontSize = 15, Foreground = Theme.B(Theme.Current.Text1), TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true,
    };

    private static TextBlock Small(string text, string color) => new() { Text = text, FontSize = 12.5, Foreground = Theme.B(color), VerticalAlignment = VerticalAlignment.Center };

    private static TextBlock Caption(string text) => new() { Text = text, FontSize = 11, FontWeight = FontWeights.SemiBold, Foreground = Theme.B(Theme.Current.Text3), Margin = new Thickness(0, 0, 0, 4) };

    private static Border Rule() => new() { Height = 1, Background = Theme.B(Theme.Current.Border) };

    private static Border Card(UIElement child) => new() { Background = Theme.B(Theme.Current.Card2), CornerRadius = new CornerRadius(8), Padding = new Thickness(14, 12, 14, 13), Child = child };

    /// <summary>A key to press, as a small key cap.</summary>
    internal static Border Key(string text) => new()
    {
        Background = Theme.B(Theme.Current.Card2), CornerRadius = new CornerRadius(4), Padding = new Thickness(7, 2, 7, 2), VerticalAlignment = VerticalAlignment.Center,
        Child = new TextBlock { Text = text, FontSize = 11, Foreground = Theme.B(Theme.Current.Text2) },
    };

    private static StackPanel Hints((string Key, string Does) h) => new() { Orientation = Orientation.Horizontal, Spacing = 7, Children = { Key(h.Key), Small(h.Does, Theme.Current.Text3) } };

    private static Grid Between(FrameworkElement left, FrameworkElement right)
    {
        var g = new Grid { ColumnSpacing = 8 };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(right, 1);
        g.Children.Add(left);
        g.Children.Add(right);
        return g;
    }
}
