using Crew.App.Services;
using Crew.Core.Settings;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Windows.System;
using static Crew.App.Views.WindowHelpers;

namespace Crew.App.Views;

/// <summary>
/// A dropdown of fixed choices (Everyone, Assigned to me) and the team, with a search box on top.
/// With groups, each group is a pickable header with its members indented under it; people without a group
/// come last under "No group". Typing filters by person or group name (a matching group shows all its members);
/// Enter picks the first match. <see cref="Multiple"/>: rows toggle and the button lists them. Tags: the fixed tags, <see cref="GroupTag"/> + name, or a member's account id.
/// </summary>
public sealed class PeoplePicker : IPicker
{
    public const string GroupTag = "group:";

    /// <summary>The Auto row's tag (never a choice: it asks <see cref="Auto"/> who to pick).</summary>
    public const string AutoTag = AutoUi.Tag;

    private sealed record Entry(string? Tag, string Text, int Kind, int Count = 0); // Kind: 0 fixed, 1 group, 2 member, 3 label, 4 Auto

    private readonly Button _button;
    private readonly TextBlock _label = new() { TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
    /// <summary>Before the label: the chosen person's avatar, or a people icon for a group or "Everyone".</summary>
    private readonly Border _lead = new();
    private readonly Flyout _flyout = new() { Placement = FlyoutPlacementMode.BottomEdgeAlignedLeft };
    private readonly TextBox _search = new() { PlaceholderText = "Search people or groups" };
    private readonly ListView _list = new() { SelectionMode = ListViewSelectionMode.Single, MaxHeight = 420 };
    private IReadOnlyList<(string Tag, string Label)> _fixed = [];
    private IReadOnlyList<TeamMember> _team = [];

    private readonly bool _pickGroups;

    /// <param name="pickGroups">False for choosing one person (assigning): groups show as headings only.</param>
    public PeoplePicker(bool pickGroups = true)
    {
        _pickGroups = pickGroups;
        _button = PickerButton(_lead, _label);
        _button.Flyout = _flyout;
        _button.Click += (_, _) => _openInstead?.Invoke();

        _flyout.Content = new StackPanel { Spacing = 6, Children = { WindowHelpers.SearchField(_search), _countsTitle, _list } };
        _flyout.FlyoutPresenterStyle = new Style(typeof(FlyoutPresenter))
        {
            BasedOn = WindowHelpers.FlyoutBase(),
            Setters = { new Setter(FrameworkElement.MinWidthProperty, 260), new Setter(Control.PaddingProperty, new Thickness(6)) },
        };
        _flyout.Opening += (_, _) =>
        {
            Crew.App.Services.PeopleNames.RefreshSoon(); // Teams' names, for the next opening if not read yet
            _search.Text = "";
            Unmark();
            Fill("");
            ((StackPanel)_flyout.Content).MinWidth = Math.Max(_button.ActualWidth, 248);
            _ = ShowCountsAsync();
        };
        _flyout.Opened += (_, _) => _search.Focus(FocusState.Programmatic);
        _search.TextChanged += (_, _) => Fill(_search.Text);
        _search.KeyDown += (_, e) =>
        {
            // Only after typing: Enter on an empty search would pick the first entry (on an issue, "Unassigned").
            if (e.Key == VirtualKey.Enter && _search.Text.Trim().Length > 0 && _list.Items.OfType<ListViewItem>().FirstOrDefault(i => i.Tag is string && i.Visibility == Visibility.Visible) is { } first)
            {
                Choose((string)first.Tag);
                e.Handled = true;
            }
            else if (e.Key == VirtualKey.Down && _list.Items.Count > 0)
            {
                _list.Focus(FocusState.Keyboard);
                e.Handled = true;
            }
        };
        _list.KeyDown += (_, e) =>
        {
            // Several: nothing is selected (the checks say what's chosen), so the keys act on the row in focus.
            var row = (Multiple ? e.OriginalSource : _list.SelectedItem) as ListViewItem;
            if ((e.Key == VirtualKey.Enter || (Multiple && e.Key == VirtualKey.Space)) && row?.Tag is string tag) { Choose(tag); e.Handled = true; }
        };
    }

    public UIElement Root => _root ??= Chips ? ChipRow() : _button;
    private UIElement? _root;

    /// <summary>
    /// <see cref="Multiple"/> mode: the picked people as chips in a row (each with × to take them away), the button
    /// after them saying only <see cref="Placeholder"/> (New chat's To). Set at creation.
    /// </summary>
    public bool Chips { get; init; }

    private PullRequestsPage.WrapRow? _chipRow;
    private readonly Dictionary<string, Border> _chips = [];

    private PullRequestsPage.WrapRow ChipRow()
    {
        _chipRow = new PullRequestsPage.WrapRow { Spacing = 6, LineSpacing = 6, VerticalAlignment = VerticalAlignment.Center };
        _chipRow.Children.Add(_button);
        ShowMany();
        return _chipRow;
    }

    /// <summary>Shown while nothing is chosen. With it, <see cref="Set"/> leaves the picker empty instead of taking the first choice.</summary>
    public string? Placeholder { get; init; }

    /// <summary>
    /// Assignee pickers only: the first row becomes "Auto" (lightning). A click asks this who fits best; their row is
    /// then marked (lightning and the note) and selected, for the lead to confirm with a click or Enter, and a toast
    /// names the pick with a More button.
    /// </summary>
    public Func<CancellationToken, Task<AutoAnswer>>? Auto { get; set; }

    /// <summary>
    /// Set: the button keeps its look and label but a click runs this instead of opening the list (New issue's assignee
    /// pill opens a row per people field, <see cref="AssignmentsPicker"/>). Null: the list, as usual.
    /// </summary>
    public Action? OpenInstead
    {
        get => _openInstead;
        set { _openInstead = value; _button.Flyout = value is null ? _flyout : null; }
    }
    private Action? _openInstead;

    /// <summary>
    /// A role's picker (the roles dropdown): each person's open tasks in that role, by account id, shown at the right
    /// of their row under <see cref="CountsTitle"/>. Asked each time the list opens; it answers from issues Crew keeps,
    /// so the list never waits for it (the numbers fill in when they come). Set before the list is first shown.
    /// </summary>
    public Func<Task<IReadOnlyDictionary<string, int>>>? Counts { get; init; }

    /// <summary>What the numbers are ("Open tasks as Lead").</summary>
    public string? CountsTitle { get => _countsTitle.Text; init => _countsTitle.Text = value ?? ""; }

    private readonly TextBlock _countsTitle = new()
    {
        FontSize = 12,
        FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
        HorizontalAlignment = HorizontalAlignment.Right,
        Margin = new Thickness(0, 2, 12, 0),
        Visibility = Visibility.Collapsed,
    };

    /// <summary>Each person row's count pill, by account id (built with the rows).</summary>
    private readonly Dictionary<string, List<(Border Pill, TextBlock Text)>> _pills = [];

    /// <summary>Fills the count pills in place: 0 muted, a few on a chip, 4 or more in the accent.</summary>
    private async Task ShowCountsAsync()
    {
        if (Counts is not { } ask) return;
        _countsTitle.Foreground = Theme.B(Theme.Current.Text3);
        _countsTitle.Visibility = Visibility.Visible;
        IReadOnlyDictionary<string, int> counts;
        try { counts = await ask(); }
        catch (Exception ex) { Crew.App.Services.Log.Write("role counts: " + ex.Message); return; }
        foreach (var (id, pills) in _pills)
        {
            var n = counts.GetValueOrDefault(id);
            foreach (var (pill, text) in pills)
            {
                text.Text = n.ToString();
                text.Foreground = Theme.B(n == 0 ? Theme.Current.Text3 : n >= BusyAt ? Theme.Current.AccentText : Theme.Current.Text1);
                text.FontWeight = n == 0 ? Microsoft.UI.Text.FontWeights.Normal : Microsoft.UI.Text.FontWeights.SemiBold;
                pill.Background = n == 0 ? null : n >= BusyAt ? Theme.Soft(Theme.Current.Accent) : Theme.B(Theme.Current.Card2);
                pill.Visibility = Visibility.Visible;
            }
        }
    }

    /// <summary>From this many open tasks in the role a person's number stands out.</summary>
    private const int BusyAt = 4;

    public void Open() => _flyout.ShowAt(_button);

    /// <summary>Opens the list from another element (the issue header's assignee chip).</summary>
    public void OpenAt(FrameworkElement anchor) => _flyout.ShowAt(anchor);

    /// <summary>The chosen tag.</summary>
    public string Selected { get; private set; } = "";

    /// <summary>Raised when the user picks an entry (not when <see cref="Set"/> is called).</summary>
    public event Action<string>? Changed;

    /// <summary>Fills the choices and selects <paramref name="selected"/> (the first choice if it isn't there).</summary>
    public void Set(IReadOnlyList<(string Tag, string Label)> fixedChoices, IReadOnlyList<TeamMember> team, string selected)
    {
        _fixed = fixedChoices;
        _team = team;
        var all = Entries("");
        Selected = all.Any(e => e.Tag == selected) ? selected : Placeholder is null && fixedChoices.Count > 0 ? fixedChoices[0].Tag : "";
        ShowLabel();
    }

    /// <summary>
    /// Several people and groups: a row toggles (a check at its right edge) and the list stays open. A fixed choice
    /// (Everyone, Assigned to me) stands alone: it clears the others, and they clear it. Fill with <see cref="SetMany"/>.
    /// </summary>
    public bool Multiple { get; init; }

    /// <summary>The chosen tags in <see cref="Multiple"/> mode; empty for the first fixed choice (Everyone).</summary>
    public IReadOnlyList<string> Picked => _picked;
    private readonly List<string> _picked = [];
    private readonly List<(string Tag, FontIcon Check)> _checks = [];

    /// <summary>A row was toggled in <see cref="Multiple"/> mode: the chosen tags now.</summary>
    public event Action<IReadOnlyList<string>>? PickedChanged;

    /// <summary><see cref="Multiple"/> mode: fills the choices and chooses <paramref name="picked"/>; someone who left the team isn't shown.</summary>
    public void SetMany(IReadOnlyList<(string Tag, string Label)> fixedChoices, IReadOnlyList<TeamMember> team, IEnumerable<string> picked)
    {
        _fixed = fixedChoices;
        _team = team;
        var there = Entries("").Select(e => e.Tag).OfType<string>().ToHashSet();
        var on = picked.Where(t => t.Length > 0 && there.Contains(t)).ToList();
        _picked.Clear();
        _picked.AddRange(on);
        ShowMany();
    }

    private void Toggle(string tag)
    {
        var alone = _fixed.Select(f => f.Tag).ToHashSet();
        if (alone.Contains(tag))
        {
            _picked.Clear();
            if (tag.Length > 0) _picked.Add(tag);
        }
        else
        {
            _picked.RemoveAll(alone.Contains);
            if (!_picked.Remove(tag)) _picked.Add(tag);
        }
        ShowMany();
        PickedChanged?.Invoke(_picked);
    }

    private void ShowMany()
    {
        foreach (var (tag, check) in _checks) check.Opacity = IsPicked(tag) ? 1 : 0;
        var chosen = Entries("").Where(e => e.Tag is { } t && IsPicked(t)).DistinctBy(e => e.Tag).ToList();
        // Nobody picked: the placeholder, as in single mode (New chat's "Add people").
        var none = (chosen.Count == 0 || Chips) && Placeholder is not null;
        _label.Text = none ? Placeholder! : string.Join(", ", chosen.Select(e => e.Text));
        _label.Foreground = Theme.B(none ? Theme.Current.Text2 : Theme.Current.Text1);
        _lead.Child = chosen is [{ Kind: 2 } one] && !Chips ? Avatar(one.Text) : new FontIcon { Glyph = Chips ? "\uE710" : "\uE716", FontSize = 13 };
        if (_chipRow is null) return;
        // Each picked person's chip, kept by tag; the button stays last.
        var seq = new List<UIElement>(chosen.Count + 1);
        foreach (var e in chosen)
        {
            var tag = e.Tag!;
            if (!_chips.TryGetValue(tag, out var chip)) _chips[tag] = chip = ActionControls.Chip(e.Text, () => Toggle(tag));
            seq.Add(chip);
        }
        seq.Add(_button);
        if (!_chipRow.Children.SequenceEqual(seq))
        {
            _chipRow.Children.Clear();
            foreach (var c in seq) _chipRow.Children.Add(c);
        }
    }

    private bool IsPicked(string tag) => tag.Length == 0 ? _picked.Count == 0 : _picked.Contains(tag);

    /// <summary>A row's content with its check at the right edge (<see cref="Multiple"/>).</summary>
    private Grid Checked(UIElement content, string tag)
    {
        var check = new FontIcon { Glyph = "\uE73E", FontSize = 12, Foreground = Theme.B(Theme.Current.AccentText), VerticalAlignment = VerticalAlignment.Center, Opacity = IsPicked(tag) ? 1 : 0 };
        _checks.Add((tag, check));
        Grid.SetColumn(check, 1);
        var row = new Grid { ColumnSpacing = 12, Children = { content, check } };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        return row;
    }

    /// <summary>A row's click or Enter: Auto asks; anything else is picked.</summary>
    private void Choose(string tag)
    {
        if (Multiple) Toggle(tag);
        else if (tag == AutoTag) _ = RunAutoAsync();
        else Pick(tag);
    }

    private TextBlock? _autoText;
    private readonly Dictionary<ListViewItem, UIElement> _markedWas = []; // rows showing Jeff's answer → their own content
    private bool _asking;

    /// <summary>Asks <see cref="Auto"/>, then marks and selects the person it names (or shows why there's none).</summary>
    private async Task RunAutoAsync()
    {
        if (Auto is not { } ask || _asking) return;
        _asking = true;
        if (_autoText is { } t) t.Text = "Picking…";
        try
        {
            var (id, note, problem, buttons, scores) = await ask(CancellationToken.None);
            // A toast's buttons close the list first: what they open (a tab, Settings) isn't hidden behind it.
            CrewToast.Button[] moreButton = [.. buttons.Select(b => new CrewToast.Button(b.Label, () => { _flyout.Hide(); b.Run(); }))];
            if (id is null)
            {
                // A problem, with what to do about it (Settings to set Jeff up, More to see what it was given).
                if (buttons.Any(b => b.Label == "Settings")) _flyout.Hide();
                CrewToast.Show(_button, problem ?? "No pick.", buttons.Count == 0, moreButton);
                return;
            }
            var name = _team.FirstOrDefault(m => m.AccountId == id) is { } who ? Crew.App.Services.PeopleNames.Of(who.AccountId, who.DisplayName) : _fixed.FirstOrDefault(f => f.Tag == id).Label ?? id;
            if (!_flyout.IsOpen)
            {
                // Closed while Jeff was thinking: offer the pick instead.
                CrewToast.Show(_button, $"Jeff picks {name} · {note}", false, [new("Pick", () => Pick(id)), .. moreButton]);
                return;
            }
            Mark(id, note, scores);
            // The toast (bottom-left, clear of the list) names the pick with More; More also sits on the Auto row.
            CrewToast.Show(_button, $"Jeff picks {name} · {note}", false, moreButton);
            if (_rows.Values.FirstOrDefault(i => i.Tag as string == AutoTag) is { } autoItem && buttons.FirstOrDefault(b => b.Label == "More") is { } more)
            {
                Remember(autoItem);
                autoItem.Content = AutoUi.Row(_autoText = new TextBlock { Text = "Auto" }, () => { _flyout.Hide(); more.Run(); });
            }
        }
        finally
        {
            _asking = false;
            if (_autoText is { } t2) t2.Text = "Auto";
        }
    }

    /// <summary>
    /// Shows Jeff's answer on the rows: every scored person's score at the right edge of their row, muted, in one
    /// column; the pick's in the accent with the lightning and how well they fit ("⚡ Strong fit · 90%"). The pick is
    /// selected and scrolled to: Enter or a click confirms.
    /// </summary>
    private void Mark(string id, string? note, IReadOnlyDictionary<string, double>? scores)
    {
        Unmark();
        ListViewItem? Row(string tag) => _rows.Values.Where(i => i.Tag as string == tag && i.Visibility == Visibility.Visible)
            .OrderBy(i => NameOf(i) is not null ? 0 : 1).FirstOrDefault();
        var item = Row(id);
        if (item is null) { _search.Text = ""; Fill(""); item = Row(id); }
        if (item is null) return;
        foreach (var (who, score) in scores ?? new Dictionary<string, double>())
        {
            if (who == id || Row(who) is not { } row || NameOf(row) is not { } name) continue;
            Remember(row);
            row.Content = AutoUi.Line(name, AutoUi.Score(score), bold: false);
        }
        var picked = NameOf(item);
        Remember(item);
        item.Content = AutoUi.Line(picked ?? "", AutoUi.Picked(note, scores?.TryGetValue(id, out var own) == true ? own : null), bold: true);
        _list.SelectedItem = item;
        _list.ScrollIntoView(item);
        item.Focus(FocusState.Programmatic); // Enter confirms; no keyboard focus ring drawn over the selection
    }

    /// <summary>A plain row's name (a person's row holds it with their count); null for a row showing Jeff's answer.</summary>
    private static string? NameOf(ListViewItem row) => row.Content switch
    {
        TextBlock t => t.Text,
        Grid { Tag: string name } => name,
        _ => null,
    };

    /// <summary>Keeps a row's own content, to put back when the list opens again.</summary>
    private void Remember(ListViewItem row)
    {
        if (!_markedWas.ContainsKey(row) && row.Content is UIElement was) _markedWas[row] = was;
    }

    private void Unmark()
    {
        foreach (var (row, was) in _markedWas) row.Content = row.Tag as string == AutoTag ? AutoRow() : was; // Auto anew: its text says "Picking…" next time
        _markedWas.Clear();
    }

    private void Pick(string tag)
    {
        _flyout.Hide();
        if (tag == Selected) return;
        Selected = tag;
        ShowLabel();
        Changed?.Invoke(tag);
    }

    private void ShowLabel()
    {
        var entry = Entries("").FirstOrDefault(e => e.Tag == Selected && e.Tag is not null);
        var text = entry?.Text;
        _label.Text = text ?? Placeholder ?? "";
        _label.Foreground = Theme.B(text is null && Placeholder is not null ? Theme.Current.Text2 : Theme.Current.Text1);
        // A person (or, when assigning, "Unassigned") gets an avatar; a group or "Everyone"-style choice an icon.
        var person = entry is { Kind: 2 } || (entry is { Kind: 0 } && !_pickGroups);
        _lead.Child = entry is null ? null
            : person ? Avatar(entry.Tag is { Length: > 0 } ? entry.Text : null)
            : new FontIcon { Glyph = "", FontSize = 13 };
        _lead.Visibility = entry is null ? Visibility.Collapsed : Visibility.Visible;
    }

    private List<Entry> Entries(string query)
    {
        var q = query.Trim();
        bool Hit(string s) => q.Length == 0 || s.Contains(q, StringComparison.CurrentCultureIgnoreCase);
        var result = _fixed.Where(f => Hit(f.Label)).Select(f => new Entry(f.Tag, f.Label, 0)).ToList();
        if (Auto is not null && Hit("Auto")) result.Insert(0, new Entry(AutoTag, "Auto", 4));
        // People by their Microsoft Teams name ("Layla Ham."), in that order; typing finds the Teams or the Jira name.
        string Name(TeamMember m) => Crew.App.Services.PeopleNames.Of(m.AccountId, m.DisplayName);
        bool HitPerson(TeamMember m) => Hit(Name(m)) || Hit(m.DisplayName);
        IEnumerable<Entry> People(IEnumerable<TeamMember> list) => list
            .Select(m => new Entry(m.AccountId, Name(m), 2))
            .OrderBy(e => e.Text, StringComparer.CurrentCultureIgnoreCase);
        var groups = TeamGroups.Names(_team);
        if (groups.Count == 0)
        {
            result.AddRange(People(_team.Where(HitPerson)));
            return result;
        }
        foreach (var g in groups)
        {
            var members = TeamGroups.Members(_team, g);
            var shown = Hit(g) ? members : members.Where(HitPerson).ToList();
            if (shown.Count == 0 && !Hit(g)) continue;
            result.Add(new Entry(_pickGroups ? GroupTag + g : null, g, 1, members.Count));
            result.AddRange(People(shown));
        }
        var rest = _team.Where(m => string.IsNullOrWhiteSpace(m.Group) && HitPerson(m)).ToList();
        if (rest.Count > 0)
        {
            result.Add(new Entry(null, "No group", 3));
            result.AddRange(People(rest));
        }
        return result;
    }

    /// <summary>The rows, built once per set of choices and kept: opening and searching only show or hide them.</summary>
    private readonly Dictionary<string, ListViewItem> _rows = [];
    private string? _builtFor;
    private ListViewItem? _noMatch;

    private static string KeyOf(Entry e) => $"{e.Kind}|{e.Tag}|{e.Text}";

    private void Fill(string query)
    {
        var signature = $"names {Crew.App.Services.PeopleNames.Version}\n" + (Auto is null ? "" : "auto\n") + string.Join("\n", _fixed.Select(f => f.Tag + "=" + f.Label)) + "\n#" + string.Join("\n", _team.Select(m => m.AccountId + "=" + m.DisplayName + "=" + m.Group));
        if (_builtFor != signature) Build(signature);
        var shown = Entries(query).Select(KeyOf).ToHashSet();
        foreach (var (key, item) in _rows) item.Visibility = shown.Contains(key) ? Visibility.Visible : Visibility.Collapsed;
        _noMatch!.Visibility = shown.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        if (!Multiple) _list.SelectedItem = _rows.Values.FirstOrDefault(i => i.Tag is string t && t == Selected && i.Visibility == Visibility.Visible);
    }

    /// <summary>Builds every row (all entries, no search) once; <see cref="Fill"/> shows the ones that match.</summary>
    private void Build(string signature)
    {
        var started = System.Diagnostics.Stopwatch.StartNew();
        _builtFor = signature;
        _rows.Clear();
        _pills.Clear();
        _checks.Clear();
        if (Multiple) _list.SelectionMode = ListViewSelectionMode.None;
        _list.Items.Clear();
        var entries = Entries("");
        var indent = TeamGroups.Names(_team).Count > 0;
        foreach (var e in entries)
        {
            var item = new ListViewItem
            {
                Tag = e.Tag,
                Padding = new Thickness(e.Kind == 2 && indent ? 30 : 12, 6, 12, 6),
                MinHeight = 0,
                HorizontalContentAlignment = HorizontalAlignment.Stretch, // Jeff's scores sit at the row's right edge
            };
            item.Content = e.Kind switch
            {
                1 => new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    Spacing = 8,
                    Children =
                    {
                        new FontIcon { Glyph = "", FontSize = 13, VerticalAlignment = VerticalAlignment.Center },
                        new TextBlock { Text = e.Text, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center },
                        new TextBlock { Text = e.Count.ToString(), Foreground = Theme.B(Theme.Current.Text3), VerticalAlignment = VerticalAlignment.Center },
                    },
                },
                3 => new TextBlock { Text = e.Text, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, Foreground = Theme.B(Theme.Current.Text3) },
                4 => AutoRow(),
                2 when Counts is not null && e.Tag is { } id => PersonRow(e.Text, id),
                _ => new TextBlock { Text = e.Text },
            };
            if (Multiple && e.Tag is { } many && item.Content is UIElement plain)
            {
                item.Content = null; // an element has one parent
                item.Content = Checked(plain, many);
            }
            if (e.Tag is null) item.IsEnabled = false;
            else item.Tapped += (_, _) => Choose(e.Tag);
            _rows[KeyOf(e)] = item;
            _list.Items.Add(item);
        }
        var noMatch = Text("No one matches.", "BodyTextBlockStyle");
        noMatch.Foreground = Theme.B(Theme.Current.Text3);
        _noMatch = new ListViewItem { IsEnabled = false, Content = noMatch };
        _list.Items.Add(_noMatch);
        Crew.App.Services.Log.Write($"timing: people picker built {entries.Count} rows in {started.ElapsedMilliseconds} ms");
    }

    /// <summary>A person's row in a role's picker: the name, and their count at the right edge (hidden until it comes).</summary>
    private Grid PersonRow(string name, string accountId)
    {
        var text = new TextBlock { FontSize = 12, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        var pill = new Border
        {
            Child = text,
            MinWidth = 24,
            Padding = new Thickness(7, 1, 7, 1),
            CornerRadius = new CornerRadius(10),
            VerticalAlignment = VerticalAlignment.Center,
            Visibility = Visibility.Collapsed,
        };
        Grid.SetColumn(pill, 1);
        if (!_pills.TryGetValue(accountId, out var list)) _pills[accountId] = list = [];
        list.Add((pill, text));
        var row = new Grid
        {
            Tag = name,
            ColumnSpacing = 8,
            Children = { new TextBlock { Text = name, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center }, pill },
        };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        return row;
    }

    /// <summary>The Auto row: a lightning in the accent, then "Auto" ("Picking…" while it asks).</summary>
    private FrameworkElement AutoRow() => AutoUi.Row(_autoText = new TextBlock { Text = _asking ? "Picking…" : "Auto" });
}
