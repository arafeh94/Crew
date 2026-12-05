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
/// Enter picks the first match. Tags: the fixed tags, <see cref="GroupTag"/> + name, or a member's account id.
/// </summary>
public sealed class PeoplePicker : IPicker
{
    public const string GroupTag = "group:";

    /// <summary>The Auto row's tag (never a choice: it asks <see cref="Auto"/> who to pick).</summary>
    public const string AutoTag = "auto:";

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

        _flyout.Content = new StackPanel { Spacing = 6, Children = { _search, _list } };
        _flyout.FlyoutPresenterStyle = new Style(typeof(FlyoutPresenter))
        {
            BasedOn = WindowHelpers.FlyoutBase(),
            Setters = { new Setter(FrameworkElement.MinWidthProperty, 260), new Setter(Control.PaddingProperty, new Thickness(6)) },
        };
        _flyout.Opening += (_, _) =>
        {
            _search.Text = "";
            Unmark();
            Fill("");
            ((StackPanel)_flyout.Content).MinWidth = Math.Max(_button.ActualWidth, 248);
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
            if (e.Key == VirtualKey.Enter && (_list.SelectedItem as ListViewItem)?.Tag is string tag) { Choose(tag); e.Handled = true; }
        };
    }

    public UIElement Root => _button;

    /// <summary>Shown while nothing is chosen. With it, <see cref="Set"/> leaves the picker empty instead of taking the first choice.</summary>
    public string? Placeholder { get; init; }

    /// <summary>
    /// Assignee pickers only: the first row becomes "Auto" (lightning). A click asks this who fits best; their row is
    /// then marked with how sure the answer is and selected, for the lead to confirm with a click or Enter. It
    /// returns the account id and a short note ("92%"), a problem to show instead, or neither when it sent the lead
    /// elsewhere (Settings, with no decision model chosen), which closes the list.
    /// </summary>
    public Func<CancellationToken, Task<(string? AccountId, string? Note, string? Problem)>>? Auto { get; set; }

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

    /// <summary>A row's click or Enter: Auto asks; anything else is picked.</summary>
    private void Choose(string tag)
    {
        if (tag == AutoTag) _ = RunAutoAsync();
        else Pick(tag);
    }

    private TextBlock? _autoText;
    private ListViewItem? _marked;
    private UIElement? _markedWas;
    private bool _asking;

    /// <summary>Asks <see cref="Auto"/>, then marks and selects the person it names (or shows why there's none).</summary>
    private async Task RunAutoAsync()
    {
        if (Auto is not { } ask || _asking) return;
        _asking = true;
        if (_autoText is { } t) t.Text = "Picking…";
        try
        {
            var (id, note, problem) = await ask(CancellationToken.None);
            if (id is null)
            {
                if (problem is null) { _flyout.Hide(); return; } // Auto went elsewhere (Settings, to choose a decision model)
                Toast(_button, problem, error: !problem.StartsWith("Jeff isn't sure"));
                return;
            }
            var name = _team.FirstOrDefault(m => m.AccountId == id)?.DisplayName ?? _fixed.FirstOrDefault(f => f.Tag == id).Label ?? id;
            if (!_flyout.IsOpen)
            {
                // Closed while Jeff was thinking: offer the pick instead.
                Toast(_button, $"Jeff picks {name} ({note}).", action: ("Pick", () => Pick(id)));
                return;
            }
            Mark(id, note);
        }
        finally
        {
            _asking = false;
            if (_autoText is { } t2) t2.Text = "Auto";
        }
    }

    /// <summary>Shows the pick on its row (lightning and note), selects it and scrolls to it: Enter or a click confirms.</summary>
    private void Mark(string id, string? note)
    {
        Unmark();
        var item = _rows.Values.Where(i => i.Tag as string == id && i.Visibility == Visibility.Visible)
            .OrderBy(i => i.Content is TextBlock ? 0 : 1).FirstOrDefault();
        if (item is null) { _search.Text = ""; Fill(""); item = _rows.Values.FirstOrDefault(i => i.Tag as string == id); }
        if (item is null) return;
        var p = Crew.App.Services.Theme.Current;
        _marked = item;
        _markedWas = item.Content as UIElement;
        var name = item.Content as TextBlock;
        // The name, then at the row's end Jeff's confidence and the lightning (as the Auto row has it).
        var end = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            Children =
            {
                new TextBlock { Text = note ?? "", FontSize = 12, Foreground = Crew.App.Services.Theme.B(p.AccentText), VerticalAlignment = VerticalAlignment.Center },
                new FontIcon { Glyph = "\uE945", FontSize = 13, Foreground = Crew.App.Services.Theme.B(p.AccentText), VerticalAlignment = VerticalAlignment.Center },
            },
        };
        item.HorizontalContentAlignment = HorizontalAlignment.Stretch;
        item.Content = AtEnds(new TextBlock { Text = name?.Text ?? "", VerticalAlignment = VerticalAlignment.Center }, end);
        _list.SelectedItem = item;
        _list.ScrollIntoView(item);
        item.Focus(FocusState.Keyboard);
    }

    private void Unmark()
    {
        if (_marked is { } m && _markedWas is { } was)
        {
            m.Content = was;
            m.ClearValue(Control.HorizontalContentAlignmentProperty);
        }
        _marked = null;
        _markedWas = null;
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
        _label.Foreground = Brush(text is null && Placeholder is not null ? "TextFillColorSecondaryBrush" : "TextFillColorPrimaryBrush");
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
        var groups = TeamGroups.Names(_team);
        if (groups.Count == 0)
        {
            result.AddRange(_team.Where(m => Hit(m.DisplayName)).Select(m => new Entry(m.AccountId, m.DisplayName, 2)));
            return result;
        }
        foreach (var g in groups)
        {
            var members = TeamGroups.Members(_team, g);
            var shown = Hit(g) ? members : members.Where(m => Hit(m.DisplayName)).ToList();
            if (shown.Count == 0 && !Hit(g)) continue;
            result.Add(new Entry(_pickGroups ? GroupTag + g : null, g, 1, members.Count));
            result.AddRange(shown.Select(m => new Entry(m.AccountId, m.DisplayName, 2)));
        }
        var rest = _team.Where(m => string.IsNullOrWhiteSpace(m.Group) && Hit(m.DisplayName)).ToList();
        if (rest.Count > 0)
        {
            result.Add(new Entry(null, "No group", 3));
            result.AddRange(rest.Select(m => new Entry(m.AccountId, m.DisplayName, 2)));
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
        var signature = (Auto is null ? "" : "auto\n") + string.Join("\n", _fixed.Select(f => f.Tag + "=" + f.Label)) + "\n#" + string.Join("\n", _team.Select(m => m.AccountId + "=" + m.DisplayName + "=" + m.Group));
        if (_builtFor != signature) Build(signature);
        var shown = Entries(query).Select(KeyOf).ToHashSet();
        foreach (var (key, item) in _rows) item.Visibility = shown.Contains(key) ? Visibility.Visible : Visibility.Collapsed;
        _noMatch!.Visibility = shown.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        _list.SelectedItem = _rows.Values.FirstOrDefault(i => i.Tag is string t && t == Selected && i.Visibility == Visibility.Visible);
    }

    /// <summary>Builds every row (all entries, no search) once; <see cref="Fill"/> shows the ones that match.</summary>
    private void Build(string signature)
    {
        var started = System.Diagnostics.Stopwatch.StartNew();
        _builtFor = signature;
        _rows.Clear();
        _list.Items.Clear();
        var entries = Entries("");
        var indent = TeamGroups.Names(_team).Count > 0;
        foreach (var e in entries)
        {
            var item = new ListViewItem { Tag = e.Tag, Padding = new Thickness(e.Kind == 2 && indent ? 30 : 12, 6, 12, 6), MinHeight = 0 };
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
                        new TextBlock { Text = e.Count.ToString(), Foreground = Brush("TextFillColorTertiaryBrush"), VerticalAlignment = VerticalAlignment.Center },
                    },
                },
                3 => new TextBlock { Text = e.Text, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, Foreground = Brush("TextFillColorTertiaryBrush") },
                4 => AutoRow(),
                _ => new TextBlock { Text = e.Text },
            };
            if (e.Kind == 4) item.HorizontalContentAlignment = HorizontalAlignment.Stretch; // the lightning at the row's end
            if (e.Tag is null) item.IsEnabled = false;
            else item.Tapped += (_, _) => Choose(e.Tag);
            _rows[KeyOf(e)] = item;
            _list.Items.Add(item);
        }
        _noMatch = new ListViewItem { IsEnabled = false, Content = Text("No one matches.", "BodyTextBlockStyle", "TextFillColorTertiaryBrush") };
        _list.Items.Add(_noMatch);
        Crew.App.Services.Log.Write($"timing: people picker built {entries.Count} rows in {started.ElapsedMilliseconds} ms");
    }

    /// <summary>The Auto row: "Auto" ("Picking…" while it asks), and the lightning in the accent at the row's end.</summary>
    private Grid AutoRow()
    {
        var p = Crew.App.Services.Theme.Current;
        _autoText = new TextBlock { Text = _asking ? "Picking…" : "Auto", VerticalAlignment = VerticalAlignment.Center };
        return AtEnds(_autoText, new FontIcon { Glyph = "\uE945", FontSize = 13, Foreground = Crew.App.Services.Theme.B(p.AccentText), VerticalAlignment = VerticalAlignment.Center });
    }

    /// <summary>A row's content with <paramref name="start"/> on the left and <paramref name="end"/> at the right edge.</summary>
    private static Grid AtEnds(UIElement start, UIElement end)
    {
        var grid = new Grid { ColumnSpacing = 8 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.Children.Add(start);
        Grid.SetColumn((FrameworkElement)end, 1);
        grid.Children.Add(end);
        return grid;
    }
}
