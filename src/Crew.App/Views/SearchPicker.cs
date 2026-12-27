using Crew.App.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Windows.System;
using static Crew.App.Views.WindowHelpers;

namespace Crew.App.Views;

/// <summary>
/// A dropdown of many choices with a search box on top, like the assignee picker: choices sit under their group's
/// heading (e.g. a model's provider) with an optional note on the right (free, local, paid). Typing filters on every
/// word (label, group or note); Enter picks the first match, Down moves into the list. Long lists show the first
/// <see cref="MaxShown"/> matches, so it opens at once even with hundreds of choices.
/// </summary>
public sealed class SearchPicker : IPicker
{
    /// <param name="Sub">A second line under the label, smaller and dimmer (the Git tab's branches: their last commit).</param>
    /// <param name="Icon">An icon before the label (in the accent while it's the chosen one).</param>
    /// <param name="Tab">Which of <see cref="Tabs"/> it shows under (the branch list's Local or Origin).</param>
    /// <param name="Action">A button shown at the right while the pointer is on the row (Check out); it picks the row, as a click on it does.</param>
    /// <param name="Tint">The icon tile's colour (a project's): its soft tint behind, its text colour on it.</param>
    /// <param name="Initials">Shown in the icon tile in place of an icon (a repository's two letters).</param>
    /// <param name="Off">Shown but not pickable (a model locked by a limit: its note says why).</param>
    public sealed record Choice(string Tag, string Label, string? Group = null, string? Note = null, string? Sub = null, Func<IconElement>? Icon = null,
        int Tab = 0, string? Action = null, string? Tint = null, string? Initials = null, bool Off = false);

    private const int MaxShown = 150;

    private readonly Button _button;
    private readonly FontIcon _icon = new() { FontSize = 13, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _label = new() { TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
    private readonly Flyout _flyout = new() { Placement = FlyoutPlacementMode.BottomEdgeAlignedLeft };
    private readonly StackPanel _panel;
    private Action<string>? _embedded;
    private readonly TextBox _search = new();
    private readonly ListView _list = new() { SelectionMode = ListViewSelectionMode.Single, MaxHeight = 420 };
    private IReadOnlyList<Choice> _choices = [];
    private readonly Button _more;
    private readonly Border _moreRow = new() { Visibility = Visibility.Collapsed };
    private readonly FontIcon _moreIcon = new() { Glyph = "\uE70D", FontSize = 13, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _moreText = new() { FontSize = 13, VerticalAlignment = VerticalAlignment.Center };
    private (string Label, Action Run)? _moreAction;

    /// <summary>
    /// The popup's widest (or its button's width, when that's wider, up to <see cref="Ceiling"/>): long labels are cut
    /// with "…" beyond it. It's as wide as what it lists inside that, and never narrower than its button.
    /// </summary>
    private const double MaxPopupWidth = 400;

    /// <summary>No popup is wider than this, whatever its button.</summary>
    private const double Ceiling = 560;

    /// <summary>The popup always this wide (the Git tab's repository and branch lists), whatever it lists; 0: it fits.</summary>
    public double FixedWidth { get; init; }

    /// <summary>The popup on this colour (the Git tab's repository list: its side panel's); null: Windows' own.</summary>
    public string? Surface
    {
        init
        {
            _flyout.FlyoutPresenterStyle.Setters.Add(new Setter(Control.BackgroundProperty, Theme.B(value ?? Theme.Current.Page)));
            _flyout.FlyoutPresenterStyle.Setters.Add(new Setter(Control.BorderBrushProperty, Theme.B(Theme.Current.Border)));
        }
    }

    public SearchPicker(string glyph, string searchHint)
    {
        _icon.Glyph = glyph;
        if (glyph.Length == 0) _icon.Visibility = Visibility.Collapsed; // the label alone (Ask Claude's mode)
        _search.PlaceholderText = searchHint;
        _button = PickerButton(_icon, _label);
        _button.Flyout = _flyout;
        _more = FooterButton();
        _more.Visibility = Visibility.Collapsed;
        // Rows are there when the list opens: WinUI's entrance animation slid them in one after another (a stutter).
        _list.ItemContainerTransitions = new Microsoft.UI.Xaml.Media.Animation.TransitionCollection();
        _more.Click += (_, _) =>
        {
            if (_moreAction is not { } more) return;
            if (MoreCloses) _flyout.Hide(); // an action elsewhere (Add project opens Settings)
            more.Run(); // Show more: sets the fuller choices (and usually clears More): the open list shows them
        };

        // A hard width: long labels are cut with "…" instead of widening the popup past the window (the presenter's
        // own scroll area would otherwise let the list grow sideways).
        _flyout.Content = _panel = new StackPanel { Spacing = 6, MaxWidth = MaxPopupWidth, Children = { SearchField(_search), _list, _moreRow } };
        _groupChips.Root.Margin = new Thickness(2, 2, 2, 4);
        _groupChips.Picked += tag =>
        {
            _groupFilter = tag;
            Fill(_search.Text);
            _search.Focus(FocusState.Programmatic); // typing carries on in the search box
        };
        _flyout.FlyoutPresenterStyle = new Style(typeof(FlyoutPresenter))
        {
            BasedOn = WindowHelpers.FlyoutBase(),
            Setters =
            {
                new Setter(FrameworkElement.MaxWidthProperty, Ceiling + 12),
                new Setter(Control.PaddingProperty, new Thickness(6)),
                new Setter(ScrollViewer.HorizontalScrollModeProperty, ScrollMode.Disabled),
                new Setter(ScrollViewer.HorizontalScrollBarVisibilityProperty, ScrollBarVisibility.Disabled),
            },
        };
        _flyout.Opening += (_, _) =>
        {
            Begin();
            var panel = _panel;
            panel.Children[0].Visibility = NoSearch ? Visibility.Collapsed : Visibility.Visible; // the field with its icon
            panel.MaxWidth = FixedWidth > 0 ? FixedWidth : Math.Min(Math.Max(MaxPopupWidth, _button.ActualWidth), Ceiling);
            panel.MinWidth = FixedWidth > 0 ? FixedWidth : Math.Min(_button.ActualWidth, panel.MaxWidth);
        };
        _flyout.Opened += (_, _) =>
        {
            if (NoSearch) _list.Focus(FocusState.Programmatic);
            else _search.Focus(FocusState.Programmatic);
        };
        _flyout.Closed += (_, _) => { _open = false; Closed?.Invoke(); };
        _search.TextChanged += (_, _) => Fill(_search.Text);
        // Back in the search box (a click, after Auto put the focus on Jeff's pick): typing stays there.
        _search.GotFocus += (_, _) => _focusPick = false;
        _search.KeyDown += (_, e) =>
        {
            // Enter: the first match (Auto only when nothing is typed).
            var typed = _search.Text.Trim().Length > 0;
            var rows = _list.Items.OfType<ListViewItem>().Where(i => i.Tag is string).ToList();
            var target = typed ? rows.FirstOrDefault(i => (string)i.Tag != AutoUi.Tag)
                : rows.FirstOrDefault(i => (string)i.Tag == AutoUi.Tag) ?? rows.FirstOrDefault(); // Auto sits under the none choice
            if (e.Key == VirtualKey.Enter && target is { } first)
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
        // A row is picked as the list reports it: a click, or Enter / Space on the focused row (focused is enough, it
        // needn't be selected first; a row's own button doesn't pick it).
        _list.IsItemClickEnabled = true;
        // A row that is its own ListViewItem reports its Content as the clicked item, not itself: find the row.
        _list.ItemClick += (_, e) =>
        {
            var row = e.ClickedItem as ListViewItem
                ?? _list.Items.OfType<ListViewItem>().FirstOrDefault(i => ReferenceEquals(i.Content, e.ClickedItem));
            if (row is { Tag: string tag }) Choose(tag);
        };
    }

    public UIElement Root => _button;

    /// <summary>
    /// The search box and list as a page of another popup (an agent's model), in place of its own; <paramref name="picked"/>
    /// gets each pick, the chosen one again too. <see cref="Begin"/> each time it's shown.
    /// </summary>
    public FrameworkElement Embed(Action<string> picked)
    {
        _embedded = picked;
        _flyout.Content = null;
        _panel.MaxWidth = FixedWidth > 0 ? FixedWidth : MaxPopupWidth;
        _search.Loaded += (_, _) => _search.Focus(FocusState.Programmatic);
        return _panel;
    }

    /// <summary>As it opens: all its choices, nothing typed.</summary>
    public void Begin()
    {
        _mark = null; // Jeff's last answer shows until the list opens again
        Opening?.Invoke(); // the owner may set other choices first (the epic picker goes back to epics only)
        _groupFilter = ""; // All, each time it opens
        _groupChips.Select("");
        _tabRow?.Select(0); // the first tab, each time it opens
        _search.Text = "";
        Fill("");
        _open = true;
    }

    /// <summary>A drawn icon on the button, in place of a glyph (Ask Claude's agents).</summary>
    public UIElement? Drawn { init { if (value is not null) ((StackPanel)_button.Content).Children.Insert(0, value); } }

    /// <summary>The button without a fill until the pointer is on it, as the text buttons beside it (Ask Claude's agents).</summary>
    public bool Quiet
    {
        init
        {
            if (!value) return;
            var (p, clear) = (Theme.Current, Theme.B(Theme.Current.Card2, 0));
            Paint(_button, clear, Theme.Soft(p.Text3), Theme.Soft(p.Text3), Theme.B(p.Text2), Theme.B(p.Text1), clear, clear);
            _button.Padding = new Thickness(7, 0, 7, 0);
            ((StackPanel)_button.Content).Spacing = 5;
        }
    }

    /// <summary>The button's name for a screen reader, when its label alone says too little ("3").</summary>
    public string? Named { init => Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(_button, value ?? ""); }

    /// <summary>
    /// A short list of amounts: each note right after its label, and a tick at the end of the chosen row.
    /// </summary>
    public bool Ticks { get; init; }

    /// <summary>Shown while nothing is chosen.</summary>
    public string? Placeholder { get; init; }

    /// <summary>The button shows the chosen choice's group before it ("Bug / …"); off where the label says enough.</summary>
    public bool GroupInLabel { get; init; } = true;

    /// <summary>
    /// The groups as filter chips under the search box (All, then each group with how many it holds: the model list's
    /// providers). A chip shows only its group; the search narrows within it. Shown when there are two groups or more.
    /// </summary>
    public bool GroupFilters { get; init; }

    /// <summary>
    /// A row of tabs under the search box (the branch list's Local and Origin): each choice shows under its
    /// <see cref="Choice.Tab"/>, and each tab's label carries how many it holds. Null: no tabs.
    /// </summary>
    public IReadOnlyList<string>? Tabs { get; init; }

    private Segments? _tabRow;

    /// <summary>The tab row, made the first time choices are set (Tabs is set after the constructor).</summary>
    private void ShowTabs()
    {
        if (Tabs is not { Count: > 1 } tabs) return;
        if (_tabRow is null)
        {
            _tabRow = new Segments(tabs.Select(t => ("", t)).ToList(), new Thickness(0));
            _tabRow.Picked += _ =>
            {
                Fill(_search.Text);
                _search.Focus(FocusState.Programmatic); // typing carries on in the search box
            };
            (_panel).Children.Insert(1, _tabRow.Root);
        }
        for (var i = 0; i < tabs.Count; i++) _tabRow.SetLabel(i, $"{tabs[i]}  {_choices.Count(c => c.Tab == i)}");
    }

    private readonly FilterChips _groupChips = new();
    private string _groupFilter = "";

    /// <summary>The chips for the groups in <see cref="_choices"/>, in the order each first appears; under the search box.</summary>
    private void ShowGroupChips()
    {
        if (!GroupFilters) return;
        var groups = _choices.Where(c => c.Group is not null).GroupBy(c => c.Group!).Select(g => (Tag: g.Key, Label: g.Key, Count: g.Count())).ToList();
        var content = _panel;
        var shown = content.Children.Contains(_groupChips.Root);
        if (groups.Count < 2)
        {
            if (shown) content.Children.Remove(_groupChips.Root);
            _groupFilter = "";
            return;
        }
        if (groups.All(g => g.Tag != _groupFilter)) _groupFilter = "";
        _groupChips.Set([("", "All", groups.Sum(g => g.Count)), .. groups], _groupFilter);
        if (!shown) content.Children.Insert(1, _groupChips.Root);
    }

    /// <summary>
    /// An "add" menu, not a setting: the button always shows <see cref="Placeholder"/> and every pick raises
    /// <see cref="Changed"/> (e.g. adding a model to a list).
    /// </summary>
    public bool Command { get; init; }

    /// <summary>A short list (a handful of choices, such as the Git tab's repositories): no search box, the list takes the keys.</summary>
    public bool NoSearch { get; init; }

    public void Open() => _flyout.ShowAt(_button);

    /// <summary>
    /// The button's icon from now on, for a picker whose icon follows its pick (Ask Claude's mode: Auto's lightning in
    /// the accent, Read only's eye); empty hides it, a null colour gives the button's own.
    /// </summary>
    public void ShowGlyph(string glyph, Microsoft.UI.Xaml.Media.Brush? color = null)
    {
        _icon.Glyph = glyph;
        _icon.Visibility = glyph.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        if (color is not null) _icon.Foreground = color;
        else _icon.ClearValue(IconElement.ForegroundProperty);
    }

    /// <summary>The button without its words, for a row short of room: the icon says which one is picked.</summary>
    public void IconOnly(bool on) => _label.Visibility = on ? Visibility.Collapsed : Visibility.Visible;

    public void OpenAt(FrameworkElement anchor) => _flyout.ShowAt(anchor);

    /// <summary>The chosen tag ("" for none).</summary>
    public string Selected { get; private set; } = "";

    /// <summary>
    /// Several picks (Ask Claude's Compare: two or three models): a click ticks or unticks a row and the list stays open;
    /// the none choice (no tag) clears them. At most <see cref="MaxPicks"/>.
    /// </summary>
    public bool Multiple { get; init; }

    public int MaxPicks { get; init; } = int.MaxValue;

    private readonly List<string> _manyPicked = [];

    /// <summary>The ticked tags, in the order they were ticked (<see cref="Multiple"/>).</summary>
    public IReadOnlyList<string> Picked => _manyPicked;

    /// <summary>A row was ticked or unticked (<see cref="Multiple"/>; not raised by <see cref="SetPicked"/>).</summary>
    public event Action<IReadOnlyList<string>>? PickedChanged;

    /// <summary>The ticked tags, kept only if they're among the choices; an open list shows them in place.</summary>
    public void SetPicked(IEnumerable<string> tags)
    {
        _manyPicked.Clear();
        _manyPicked.AddRange(tags.Where(t => _choices.Any(c => c.Tag == t && !c.Off)).Distinct().Take(MaxPicks));
        ShowLabel();
        if (_open) Fill(_search.Text);
    }

    /// <summary>Raised when the user picks a choice (not when <see cref="Set"/> is called).</summary>
    public event Action<string>? Changed;

    /// <summary>Raised as the list opens, before it is filled.</summary>
    public event Action? Opening;

    /// <summary>Raised when the list closes (picked or dismissed).</summary>
    public event Action? Closed;

    /// <summary>The More button's icon: a chevron for Show more, a plus for an Add (the Git tab's Add project).</summary>
    public string MoreGlyph { init => _moreIcon.Glyph = value; }

    /// <summary>The More button closes the list before its action: it goes somewhere else instead of showing more here.</summary>
    public bool MoreCloses { get; init; }

    /// <summary>
    /// A button under the list: "Show more" (the epic picker's other issue types: its action sets the fuller choices,
    /// then the list shows them without closing), or an action elsewhere with <see cref="MoreCloses"/> (the Git tab's
    /// Add project). Null hides it.
    /// </summary>
    public (string Label, Action Run)? More
    {
        get => _moreAction;
        set
        {
            _moreAction = value;
            _more.Visibility = _moreRow.Visibility = value is null ? Visibility.Collapsed : Visibility.Visible;
            if (value is { } m) _moreText.Text = m.Label;
        }
    }

    /// <summary>The list is on screen: choices set now show in it.</summary>
    private bool _open;

    /// <summary>
    /// Fills the choices and shows <paramref name="selected"/> (none if it isn't there). An open list takes changed
    /// choices in place (issues made or deleted meanwhile), with the search as typed.
    /// </summary>
    public void Set(IReadOnlyList<Choice> choices, string selected)
    {
        var refill = _open && !choices.Select(Shown).SequenceEqual(_choices.Select(Shown));
        _choices = choices;
        Selected = !Command && choices.Any(c => c.Tag == selected) ? selected : "";
        ShowLabel();
        ShowGroupChips();
        ShowTabs();
        if (!refill) return;
        var onRow = _list.XamlRoot is { } root && Microsoft.UI.Xaml.Input.FocusManager.GetFocusedElement(root) is ListViewItem;
        Fill(_search.Text);
        if (onRow && !NoSearch) _search.Focus(FocusState.Programmatic); // its row was replaced
    }

    private bool _loading;
    private string? _loadingGroup;

    /// <summary>
    /// More choices are on their way (a look through the project): a skeleton row at the end of the list, under
    /// <paramref name="group"/>'s label when there is one, until this is called with false. An open list shows it, and
    /// loses it, in place.
    /// </summary>
    public void Loading(bool on, string? group = null)
    {
        if (_loading == on && _loadingGroup == group) return;
        (_loading, _loadingGroup) = (on, group);
        if (_open) Fill(_search.Text);
    }

    private static (string, string, string?, string?, string?, int, string?) Shown(Choice c) => (c.Tag, c.Label, c.Group, c.Note, c.Sub, c.Tab, c.Action);

    private void ShowLabel()
    {
        if (Multiple)
        {
            _label.Text = _manyPicked.Count switch
            {
                0 => Placeholder ?? "",
                1 => _choices.FirstOrDefault(x => x.Tag == _manyPicked[0])?.Label ?? _manyPicked[0],
                var n => $"{n} picked",
            };
            _label.Foreground = Theme.B(_manyPicked.Count == 0 ? Theme.Current.Text2 : Theme.Current.Text1);
            return;
        }
        var c = _choices.FirstOrDefault(x => x.Tag == Selected && Selected.Length > 0);
        _label.Text = c is null ? Placeholder ?? "" : c.Group is null || !GroupInLabel ? c.Label : $"{c.Group} / {c.Label}";
        _label.Foreground = Theme.B(c is null ? Theme.Current.Text2 : Theme.Current.Text1);
    }

    /// <summary>
    /// The first row becomes "Auto" (lightning), as in the assignee picker. A click asks this which choice fits; it is
    /// then marked (lightning, note, score) and selected for a click or Enter to confirm, every scored choice shows its
    /// score, and a toast names the pick with its buttons (More).
    /// </summary>
    public Func<CancellationToken, Task<AutoAnswer>>? Auto { get; set; }

    private TextBlock? _autoText;
    private bool _asking;
    private (string Tag, string? Note, IReadOnlyDictionary<string, double>? Scores, Action? More)? _mark;

    /// <summary>
    /// Jeff just answered: the list's next fill puts the focus on the pick (Enter confirms). Only then: a fill while
    /// typing in the search box leaves the focus there (it used to move to the pick after every character).
    /// </summary>
    private bool _focusPick;

    /// <summary>A row's click or Enter: Auto asks; anything else is picked.</summary>
    private void Choose(string tag)
    {
        if (tag == AutoUi.Tag) _ = RunAutoAsync();
        else Pick(tag);
    }

    /// <summary>Asks <see cref="Auto"/>, then marks and selects the choice it names (or shows why there's none).</summary>
    private async Task RunAutoAsync()
    {
        if (Auto is not { } ask || _asking) return;
        _asking = true;
        if (_autoText is { } t) t.Text = "Picking…";
        try
        {
            var (tag, note, problem, buttons, scores) = await ask(CancellationToken.None);
            // A toast's buttons close the list first: what they open (a tab, Settings) isn't hidden behind it.
            CrewToast.Button[] more = [.. buttons.Select(b => new CrewToast.Button(b.Label, () => { _flyout.Hide(); b.Run(); }))];
            if (tag is null)
            {
                if (buttons.Any(b => b.Label == "Settings")) _flyout.Hide();
                CrewToast.Show(_button, problem ?? "No pick.", buttons.Count == 0, more);
                return;
            }
            var name = _choices.FirstOrDefault(c => c.Tag == tag)?.Label ?? tag;
            if (!_flyout.IsOpen)
            {
                // Closed while Jeff was thinking: offer the pick instead.
                CrewToast.Show(_button, $"Jeff picks {name} · {note}", false, [new("Pick", () => Pick(tag)), .. more]);
                return;
            }
            // The toast (bottom-left, clear of the list) names the pick with More; More also sits on the Auto row.
            var moreRun = buttons.FirstOrDefault(b => b.Label == "More")?.Run;
            _mark = (tag, note, scores, moreRun is null ? null : () => { _flyout.Hide(); moreRun(); });
            _focusPick = true;
            _search.Text = "";
            Fill("");
            CrewToast.Show(_button, $"Jeff picks {name} · {note}", false, more);
        }
        finally
        {
            _asking = false;
            if (_autoText is { } t2) t2.Text = "Auto";
        }
    }

    private void Pick(string tag)
    {
        if (Multiple)
        {
            if (tag.Length == 0) _manyPicked.Clear();
            else if (!_manyPicked.Remove(tag))
            {
                if (_choices.FirstOrDefault(c => c.Tag == tag) is not { Off: false }) return;
                if (_manyPicked.Count >= MaxPicks)
                {
                    CrewToast.Show(_button, $"At most {MaxPicks}: untick one first.", false, []);
                    return;
                }
                _manyPicked.Add(tag);
            }
            ShowLabel();
            Fill(_search.Text); // the ticks, in place; the list stays open
            PickedChanged?.Invoke(_manyPicked);
            return;
        }
        if (_embedded is { } picked)
        {
            Selected = tag;
            picked(tag);
            return;
        }
        _flyout.Hide();
        if (tag == Selected && !Command) return;
        if (!Command) Selected = tag;
        ShowLabel();
        Changed?.Invoke(tag);
    }

    private void Fill(string query)
    {
        _list.Items.Clear();
        var words = query.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var matches = _choices.Where(c =>
        {
            var text = $"{c.Group} {c.Label} {c.Note}";
            return words.All(w => text.Contains(w, StringComparison.CurrentCultureIgnoreCase));
        }).Where(c => _groupFilter.Length == 0 || c.Group == _groupFilter) // a provider chip: its group only
            .Where(c => _tabRow is null || c.Tab == _tabRow.Selected).ToList();
        // The order: the "none" choice (no tag, no group: "No epic"), then Auto, then the rest (the Suggested one first).
        var showAuto = Auto is not null && _groupFilter.Length == 0 && (words.Length == 0 || (words.Length == 1 && "auto".StartsWith(words[0], StringComparison.CurrentCultureIgnoreCase)));
        static bool IsNone(Choice c) => c.Tag.Length == 0 && c.Group is null;
        void AddAuto()
        {
            if (!showAuto) return;
            showAuto = false;
            var auto = new ListViewItem
            {
                Tag = AutoUi.Tag,
                Content = AutoUi.Row(_autoText = new TextBlock { Text = _asking ? "Picking…" : "Auto" }, _mark?.More),
                MinHeight = 0,
                Padding = new Thickness(12, 6, 12, 6),
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
            };
            _list.Items.Add(auto);
        }
        ListViewItem? marked = null;
        string? group = null;
        foreach (var c in matches.Where(IsNone).Concat(matches.Where(c => !IsNone(c))).Take(MaxShown))
        {
            if (!IsNone(c)) AddAuto();
            if (c.Group is not null && c.Group != group)
            {
                group = c.Group;
                _list.Items.Add(new ListViewItem
                {
                    IsEnabled = false,
                    MinHeight = 0,
                    Padding = new Thickness(12, 10, 12, 2),
                    Content = DescriptionView.Caps(group, Theme.Current.Text3), // a section label, as everywhere in Crew
                });
            }
            // The right edge: Jeff's pick or score after an Auto, else the choice's note.
            var isPick = _mark?.Tag == c.Tag;
            FrameworkElement? right = isPick ? AutoUi.Picked(_mark!.Value.Note, _mark.Value.Scores?.TryGetValue(c.Tag, out var own) == true ? own : null)
                : _mark?.Scores?.TryGetValue(c.Tag, out var score) == true ? AutoUi.Score(score)
                : c.Note is { Length: > 0 } note ? new TextBlock { Text = note, Foreground = Theme.B(Theme.Current.Text3), VerticalAlignment = VerticalAlignment.Center }
                : null;
            // Several picks: a tick at the right of each ticked row, after its note.
            var ticked = Multiple && _manyPicked.Contains(c.Tag);
            if (Multiple && c.Tag.Length > 0)
            {
                var tick = new FontIcon { Glyph = "\uE73E", FontSize = 12, Foreground = Theme.B(Theme.Current.AccentText), VerticalAlignment = VerticalAlignment.Center, Opacity = ticked ? 1 : 0 };
                right = right is null ? tick : new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { right, tick } };
            }
            Button? action = null;
            if (c.Action is { Length: > 0 } act && right is null)
            {
                action = CrewButton("\uE896", act);
                action.Visibility = Visibility.Collapsed;
                action.Click += (_, _) => Pick(c.Tag);
                right = action;
            }
            var rich = c.Sub is not null || c.Icon is not null || c.Initials is not null;
            var row = Ticks ? TickRow(c, c.Tag == Selected) : rich ? RichRow(c, right, Multiple ? ticked : c.Tag == Selected) : AutoUi.Line(c.Label, right, bold: isPick || ticked);
            var item = new ListViewItem
            {
                Tag = c.Tag,
                Content = row,
                MinHeight = 0,
                Padding = rich ? new Thickness(0) : new Thickness(c.Group is null ? 12 : 24, 6, 12, 6),
                Margin = rich ? new Thickness(0, 1, 0, 1) : new Thickness(0),
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
            };
            if (Ticks)
            {
                item.Padding = new Thickness(12, 9, 12, 9);
                item.Resources["ListViewItemSelectionIndicatorVisualEnabled"] = false;
            }
            // A row with an icon shows it's chosen by Crew's picked mark (in the row), not the list's own fill and bar.
            if (rich)
            {
                item.Resources["ListViewItemSelectionIndicatorVisualEnabled"] = false;
                var clear = Theme.B(Theme.Current.Card, 0);
                foreach (var key in new[] { "ListViewItemBackgroundSelected", "ListViewItemBackgroundSelectedPointerOver", "ListViewItemBackgroundSelectedPressed" })
                    item.Resources[key] = key == "ListViewItemBackgroundSelected" ? clear : Theme.B(Theme.Current.Card2);
            }
            if (action is not null) Hover(item, () => action.Visibility = Visibility.Visible, () => action.Visibility = Visibility.Collapsed);
            if (c.Off) { item.IsEnabled = false; row.Opacity = 0.5; }
            _list.Items.Add(item);
            if (c.Tag == Selected && !Multiple) _list.SelectedItem = item;
            if (isPick) marked = item;
        }
        AddAuto(); // nothing after the none choice
        if (marked is not null)
        {
            _list.SelectedItem = marked;
            _list.ScrollIntoView(marked);
            if (_focusPick) marked.Focus(FocusState.Programmatic); // Enter confirms
        }
        // Still looking for more: their group's label and a skeleton row where they'll show.
        var loading = _loading && _groupFilter.Length == 0;
        if (loading)
        {
            if (_loadingGroup is { } later && later != group)
                _list.Items.Add(new ListViewItem
                {
                    IsEnabled = false,
                    MinHeight = 0,
                    Padding = new Thickness(12, 10, 12, 2),
                    Content = DescriptionView.Caps(later, Theme.Current.Text3),
                });
            _list.Items.Add(new ListViewItem
            {
                IsEnabled = false,
                MinHeight = 0,
                Padding = new Thickness(_loadingGroup is null ? 12 : 24, 7, 12, 7),
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
                Content = new StackPanel { Spacing = 6, Children = { Bone(140, 12), Bone(220, 10) } },
            });
        }
        if (matches.Count > MaxShown)
            _list.Items.Add(new ListViewItem { IsEnabled = false, Content = Text($"{matches.Count - MaxShown} more: type to narrow down", "CaptionTextBlockStyle", Theme.B(Theme.Current.Text3)) });
        if (matches.Count == 0 && !loading)
            _list.Items.Add(new ListViewItem { IsEnabled = false, Content = Text("Nothing matches.", "BodyTextBlockStyle", Theme.B(Theme.Current.Text3)) });
    }

    /// <summary>
    /// The footer under the list (Add project, Show more): a row of its own across the popup, under a divider, its icon
    /// and words as a row's, the hover a row's.
    /// </summary>
    private Button FooterButton()
    {
        var p = Theme.Current;
        var b = new Button
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Left,
            Padding = new Thickness(12, 8, 12, 8),
            CornerRadius = new CornerRadius(6),
            BorderThickness = new Thickness(0),
            Content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, Children = { _moreIcon, _moreText } },
        };
        var clear = Theme.B(p.Card, 0);
        Paint(b, clear, Theme.B(p.Card2), Theme.B(p.Card2), Theme.B(p.Text2), Theme.B(p.Text1), clear, clear);
        _moreRow.BorderBrush = Theme.B(p.Border);
        _moreRow.BorderThickness = new Thickness(0, 1, 0, 0);
        _moreRow.Padding = new Thickness(0, 6, 0, 0);
        _moreRow.Child = b;
        return b;
    }

    private static Grid TickRow(Choice c, bool chosen)
    {
        var p = Theme.Current;
        var label = new TextBlock { Text = c.Label, FontSize = 13.5, MinWidth = 24, Foreground = Theme.B(p.Text1), FontWeight = chosen ? Microsoft.UI.Text.FontWeights.SemiBold : Microsoft.UI.Text.FontWeights.Normal };
        var note = new TextBlock { Text = c.Note ?? "", FontSize = 12, Foreground = Theme.B(p.Text3), VerticalAlignment = VerticalAlignment.Center };
        var tick = new FontIcon { Glyph = "\uE73E", FontSize = 13, Foreground = Theme.B(p.AccentText), VerticalAlignment = VerticalAlignment.Center, Visibility = chosen ? Visibility.Visible : Visibility.Collapsed };
        var row = new Grid { ColumnSpacing = 10 };
        foreach (var w in new[] { GridLength.Auto, new GridLength(1, GridUnitType.Star), GridLength.Auto }) row.ColumnDefinitions.Add(new ColumnDefinition { Width = w });
        Grid.SetColumn(note, 1);
        Grid.SetColumn(tick, 2);
        row.Children.Add(label);
        row.Children.Add(note);
        row.Children.Add(tick);
        return row;
    }

    /// <summary>
    /// A row with an icon and a second line: the icon in a small rounded tile, the label over its
    /// <see cref="Choice.Sub"/>, the note at the right; the chosen one with Crew's picked mark (a soft tint and a bar).
    /// </summary>
    private static Grid RichRow(Choice c, FrameworkElement? right, bool chosen)
    {
        var mark = PickedMark(radius: 6, inset: 10);
        mark.Visibility = chosen ? Visibility.Visible : Visibility.Collapsed;
        var line = RichLine(c, right, chosen);
        line.Margin = new Thickness(10, 6, 12, 6);
        return new Grid { Children = { mark, line } };
    }

    private static Grid RichLine(Choice c, FrameworkElement? right, bool chosen)
    {
        var p = Theme.Current;
        var grid = new Grid { ColumnSpacing = 10 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        if (c.Initials is { Length: > 0 } letters)
        {
            var tint = c.Tint ?? p.Accent;
            grid.Children.Add(new Border
            {
                Width = 30,
                Height = 30,
                CornerRadius = new CornerRadius(8),
                Background = Theme.Soft(tint),
                VerticalAlignment = VerticalAlignment.Center,
                Child = new TextBlock
                {
                    Text = letters,
                    FontSize = 12,
                    FontWeight = Microsoft.UI.Text.FontWeights.Bold,
                    Foreground = Theme.B(Theme.TextOn(tint)),
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                },
            });
        }
        else if (c.Icon?.Invoke() is { } icon)
        {
            icon.Width = icon.Height = 14;
            icon.HorizontalAlignment = HorizontalAlignment.Center;
            icon.VerticalAlignment = VerticalAlignment.Center;
            icon.Foreground = Theme.B(c.Tint is { } t ? Theme.TextOn(t) : chosen ? p.AccentText : p.Text2);
            grid.Children.Add(new Border
            {
                Width = 28,
                Height = 28,
                CornerRadius = new CornerRadius(7),
                Background = c.Tint is { } t2 ? Theme.Soft(t2) : chosen ? Theme.Soft(p.Accent) : Theme.B(p.Card2),
                VerticalAlignment = VerticalAlignment.Center,
                Child = icon,
            });
        }
        var words = new StackPanel { Spacing = 1, VerticalAlignment = VerticalAlignment.Center };
        words.Children.Add(new TextBlock
        {
            Text = c.Label,
            FontSize = 13,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            Foreground = Theme.B(p.Text1),
            TextTrimming = TextTrimming.CharacterEllipsis,
        });
        if (c.Sub is { Length: > 0 } sub)
            words.Children.Add(new TextBlock { Text = sub, FontSize = 11, Foreground = Theme.B(p.Text3), TextTrimming = TextTrimming.CharacterEllipsis });
        Grid.SetColumn(words, 1);
        grid.Children.Add(words);
        if (right is not null)
        {
            right.VerticalAlignment = VerticalAlignment.Center;
            // Counts (↑2 ↓19) in the accent: something to pull or push; other notes stay quiet.
            if (right is TextBlock note)
            {
                note.FontSize = 12;
                note.Foreground = Theme.B(note.Text.IndexOfAny(['↑', '↓']) >= 0 ? p.AccentText : p.Text3);
            }
            Grid.SetColumn(right, 2);
            grid.Children.Add(right);
        }
        return grid;
    }
}
