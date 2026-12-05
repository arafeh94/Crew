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
/// Inline (the issue page's Assign tab): the same search and rows drawn in place instead of in a dropdown, each
/// person with an avatar and the chosen one marked "Assigned".
/// </summary>
public sealed class PeoplePicker : IPicker
{
    public const string GroupTag = "group:";

    private sealed record Entry(string? Tag, string Text, int Kind, int Count = 0); // Kind: 0 fixed, 1 group, 2 member, 3 label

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
    private readonly bool _inline;
    private readonly UIElement? _inlineRoot;

    /// <param name="pickGroups">False for choosing one person (assigning): groups show as headings only.</param>
    /// <param name="inline">The search and the list in place (no button, no dropdown).</param>
    public PeoplePicker(bool pickGroups = true, bool inline = false)
    {
        _pickGroups = pickGroups;
        _inline = inline;
        _button = PickerButton(_lead, _label);
        if (inline)
        {
            _search.PlaceholderText = "Search people";
            _list.MaxHeight = 440;
            _inlineRoot = new StackPanel { Spacing = 6, Children = { _search, _list } };
        }
        else _button.Flyout = _flyout;

        if (!inline) _flyout.Content = new StackPanel { Spacing = 6, Children = { _search, _list } };
        _flyout.FlyoutPresenterStyle = new Style(typeof(FlyoutPresenter))
        {
            BasedOn = WindowHelpers.FlyoutBase(),
            Setters = { new Setter(FrameworkElement.MinWidthProperty, 260), new Setter(Control.PaddingProperty, new Thickness(6)) },
        };
        _flyout.Opening += (_, _) =>
        {
            _search.Text = "";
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
                Pick((string)first.Tag);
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
            if (e.Key == VirtualKey.Enter && (_list.SelectedItem as ListViewItem)?.Tag is string tag) { Pick(tag); e.Handled = true; }
        };
    }

    public UIElement Root => _inlineRoot ?? _button;

    /// <summary>Shown while nothing is chosen. With it, <see cref="Set"/> leaves the picker empty instead of taking the first choice.</summary>
    public string? Placeholder { get; init; }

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
        if (_inline) Fill(_search.Text);
    }

    private void Pick(string tag)
    {
        _flyout.Hide();
        if (tag == Selected) return;
        Selected = tag;
        ShowLabel();
        Mark();
        Changed?.Invoke(tag);
    }

    /// <summary>Inline: "Assigned" beside the chosen person only.</summary>
    private void Mark()
    {
        foreach (var (tag, marker) in _markers) marker.Visibility = tag == Selected ? Visibility.Visible : Visibility.Collapsed;
    }

    private readonly Dictionary<string, TextBlock> _markers = [];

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

    /// <summary>Inline: avatar, name, and "Assigned" when it's the chosen one.</summary>
    private UIElement InlineRow(Entry e)
    {
        var p = Crew.App.Services.Theme.Current;
        var marker = new TextBlock
        {
            Text = "Assigned",
            FontSize = 12,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            Foreground = Crew.App.Services.Theme.B(p.AccentText),
            VerticalAlignment = VerticalAlignment.Center,
            Visibility = Visibility.Collapsed,
        };
        _markers[e.Tag!] = marker;
        var row = new Grid { ColumnSpacing = 10 };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var avatar = Avatar(e.Tag!.Length > 0 ? e.Text : null, 26);
        var name = new TextBlock { Text = e.Text, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
        Grid.SetColumn(name, 1);
        Grid.SetColumn(marker, 2);
        row.Children.Add(avatar);
        row.Children.Add(name);
        row.Children.Add(marker);
        return row;
    }

    private void Fill(string query)
    {
        var signature = string.Join("\n", _fixed.Select(f => f.Tag + "=" + f.Label)) + "\n#" + string.Join("\n", _team.Select(m => m.AccountId + "=" + m.DisplayName + "=" + m.Group));
        if (_builtFor != signature) Build(signature);
        var shown = Entries(query).Select(KeyOf).ToHashSet();
        foreach (var (key, item) in _rows) item.Visibility = shown.Contains(key) ? Visibility.Visible : Visibility.Collapsed;
        _noMatch!.Visibility = shown.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        _list.SelectedItem = _rows.Values.FirstOrDefault(i => i.Tag is string t && t == Selected && i.Visibility == Visibility.Visible);
        Mark();
    }

    /// <summary>Builds every row (all entries, no search) once; <see cref="Fill"/> shows the ones that match.</summary>
    private void Build(string signature)
    {
        var started = System.Diagnostics.Stopwatch.StartNew();
        _builtFor = signature;
        _rows.Clear();
        _markers.Clear();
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
                _ when _inline && e.Tag is not null => InlineRow(e),
                _ => new TextBlock { Text = e.Text },
            };
            if (e.Tag is null) item.IsEnabled = false;
            else item.Tapped += (_, _) => Pick(e.Tag);
            _rows[KeyOf(e)] = item;
            _list.Items.Add(item);
        }
        Mark();
        _noMatch = new ListViewItem { IsEnabled = false, Content = Text("No one matches.", "BodyTextBlockStyle", "TextFillColorTertiaryBrush") };
        _list.Items.Add(_noMatch);
        Crew.App.Services.Log.Write($"timing: people picker built {entries.Count} rows in {started.ElapsedMilliseconds} ms");
    }
}
