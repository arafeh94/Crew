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
/// Each answer keeps the conversation until the box closes.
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
        off.Click += (_, _) => { _place = AskPlace.Everything; ShowPlace(); if (_turns.Count == 0 && _asking is null) ShowStart(); _box.Focus(FocusState.Programmatic); };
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
        var foot = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12, HorizontalAlignment = HorizontalAlignment.Right, Padding = new Thickness(20, 9, 20, 9), Children = { _choose, Hints(("Esc", "Close")) } };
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
        _turns.Clear();
        _box.Text = "";
        ShowPlace();
        ShowStart();
        _root.Visibility = Visibility.Visible;
        _box.Focus(FocusState.Programmatic);
    }

    public void Close()
    {
        if (!IsOpen || _running) return; // approved steps finish first
        Stop();
        _root.Visibility = Visibility.Collapsed;
        _body.Children.Clear();
        _rows.Clear();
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

    private async Task AskAsync(string question)
    {
        question = question.Trim();
        if (_running || question.Length == 0) return;
        Stop();
        var cts = _asking = new CancellationTokenSource();
        bool Mine() => ReferenceEquals(_asking, cts) && IsOpen;
        _box.Text = question;
        _rows.Clear();
        _choose.Visibility = Visibility.Collapsed;
        var doing = Small("", Theme.Current.Text2);
        Show(doing, SkeletonLines(3));
        AskHost.Recent.Add(question, DateTimeOffset.Now);
        try
        {
            var (reply, error) = await AskHost.AskAsync(question, _place, [.. _turns], line => _root.DispatcherQueue.TryEnqueue(() => { if (Mine()) doing.Text = line + "…"; }), cts.Token);
            if (!Mine()) return;
            if (reply is null) { ShowError(question, error ?? "No answer came back."); return; }
            var issues = IssuesAsync(reply.Issues, cts.Token);
            var steps = await AskHost.PrepareAsync(reply.Steps, cts.Token);
            var shown = await issues;
            if (!Mine()) return;
            _turns.Add(new AskTurn(question, reply.Answer + (reply.Steps.Count > 0 ? " (proposed: " + string.Join("; ", reply.Steps.Select(x => $"{x.Type} {x.Issue} {x.To} {x.Text}")) + ")" : "")));
            ShowReply(reply, shown, steps);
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

    private void ShowReply(AskReply reply, IReadOnlyList<JiraIssue> issues, AskTodo[] steps)
    {
        Show();
        if (reply.Answer.Length > 0) _body.Children.Add(Words(reply.Answer));
        foreach (var i in steps.Length == 0 ? issues : []) _body.Children.Add(IssueCard(i));
        if (steps.Length > 0) { ShowSteps(steps); return; }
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

    private void ShowSteps(AskTodo[] steps)
    {
        var go = CrewButton("\uE73E", "", primary: true);
        var cancel = new Button { Content = "Cancel" };
        cancel.Click += (_, _) => Close();
        void Update()
        {
            var left = steps.Where(s => s.On && !s.Done).ToList();
            Relabel(go, "\uE73E", left.Count switch { 1 when steps.Length == 1 => Verb(left[0]), 2 when steps.Length == 2 => "Do both", 0 or 1 => "Do it", _ => $"Do all {left.Count}" });
            go.IsEnabled = !_running && left.Count > 0 && left.All(s => s.Ready);
            cancel.IsEnabled = !_running;
        }
        var cards = steps.Select(s => new StepCard(s, Update)).ToList();
        foreach (var c in cards) _body.Children.Add(c.Root);
        go.Click += async (_, _) =>
        {
            if (_running) return;
            _running = true;
            _box.IsEnabled = false;
            var ok = true;
            foreach (var c in cards) c.Lock(true);
            Update();
            // In order, and no further once one fails: a message can speak of a move that didn't happen. A new issue's
            // box comes last, as it takes the user to Home.
            foreach (var c in cards.Where(c => c.Todo is { On: true, Done: false }).OrderBy(c => c.Todo.Type == AskSteps.Create))
            {
                try
                {
                    c.Todo.Error = null;
                    if (c.Todo.Type == AskSteps.Create) { _running = false; _box.IsEnabled = true; Close(); }
                    await AskHost.RunAsync(c.Todo);
                    c.Todo.Done = true;
                }
                catch (Exception ex)
                {
                    c.Todo.Error = ex.Message;
                    ok = false;
                    Log.Write($"ask crew: {c.Todo.Type} failed: {ex.Message}");
                }
                c.Refresh();
                if (!ok) break;
            }
            _running = false;
            _box.IsEnabled = true;
            foreach (var c in cards) c.Lock(false);
            Update();
            if (!IsOpen) return;
            if (ok)
            {
                go.Visibility = Visibility.Collapsed;
                cancel.Content = "Close";
                _turns.Add(new AskTurn("(I approved the steps)", "Done: " + string.Join("; ", steps.Where(s => s.Done).Select(s => $"{s.Type} {s.Issue}".Trim()))));
            }
            _box.Focus(FocusState.Programmatic);
            _box.SelectAll();
        };
        Update();
        _body.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { go, cancel } });
    }

    private static string Verb(AskTodo t) => t.Type switch
    {
        AskSteps.Move => "Move", AskSteps.Comment => "Comment", AskSteps.Assign => "Assign", AskSteps.Message => "Send", _ => "Open New issue",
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
        private readonly TextBlock _error = new() { FontSize = 12.5, Foreground = Theme.B(Theme.Current.CriticalText), TextWrapping = TextWrapping.Wrap };
        private readonly Button _change = new() { Content = "Edit", FontSize = 12.5, Padding = new Thickness(8, 3, 8, 3), MinHeight = 0 };

        public StepCard(AskTodo todo, Action changed)
        {
            Todo = todo;
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(_on, "Do this step");
            _on.IsChecked = todo.On;
            _on.Click += (_, _) => { todo.On = _on.IsChecked == true; changed(); };
            _edit.Text = todo.Text;
            _edit.TextChanged += (_, _) => { todo.Text = _edit.Text; changed(); };
            _change.Click += (_, _) =>
            {
                // Someone still to be picked comes before the words.
                if (todo.Type is AskSteps.Move or AskSteps.Assign || todo is { Type: AskSteps.Message, Chat: null, Person: null }) Pick(changed);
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
            Root = Card(new StackPanel { Spacing = 8, Children = { Between(left, _change), _words, _edit, _error } });
            Refresh();
        }

        private void Pick(Action changed)
        {
            var move = Todo.Type == AskSteps.Move;
            var picker = new SearchPicker("", move ? "Search statuses" : "Search people") { Command = true };
            var team = AppHost.Instance.Settings.Team;
            picker.Set(move ? Todo.Moves.DistinctBy(m => m.ToStatus).Select(m => new SearchPicker.Choice(m.Id, m.ToStatus)).ToList()
                : team.Select(m => new SearchPicker.Choice(m.AccountId, PeopleNames.Of(m))).ToList(), "");
            picker.Changed += id =>
            {
                if (move) Todo.Move = Todo.Moves.FirstOrDefault(m => m.Id == id);
                else Todo.Person = team.FirstOrDefault(m => m.AccountId == id);
                Todo.Error = null;
                Refresh();
                changed();
            };
            picker.OpenAt(_change);
        }

        public void Lock(bool on) => _on.IsEnabled = _change.IsEnabled = _edit.IsEnabled = !on;

        public void Refresh()
        {
            var t = Todo;
            var to = t.Chat is { } c ? c.Kind == ChatKind.OneOnOne ? c.Title : $"{c.Title} · {c.Members.Count + 1} people" : t.Person is { } who ? PeopleNames.Of(who) : t.Wanted;
            _title.Text = t.Type switch
            {
                AskSteps.Move => "Move " + t.Issue, AskSteps.Comment => "Comment on " + t.Issue, AskSteps.Assign => $"Assign {t.Issue} to {to}",
                AskSteps.Message => "Message " + to, _ => "Open New issue with this",
            };
            var editing = _edit.Visibility == Visibility.Visible && !t.Done;
            _words.Text = t.Type == AskSteps.Move ? $"{t.Status}  \u2192  {t.Move?.ToStatus ?? "?"}" : t.Text;
            _words.Visibility = t.Type == AskSteps.Assign || editing ? Visibility.Collapsed : Visibility.Visible;
            if (!editing) _edit.Visibility = Visibility.Collapsed;
            _change.Content = editing ? "Done" : t.Ready || t.Type is AskSteps.Comment or AskSteps.Create ? "Edit" : "Pick";
            _change.Visibility = _on.Visibility = t.Done ? Visibility.Collapsed : Visibility.Visible;
            _done.Visibility = t.Done ? Visibility.Visible : Visibility.Collapsed;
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

    private static Border Key(string text) => new()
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
