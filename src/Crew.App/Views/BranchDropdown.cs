using Crew.App.Services;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Documents;
using Windows.System;
using static Crew.App.Views.WindowHelpers;

namespace Crew.App.Views;

/// <summary>
/// The Git tab's branch list: a search with New branch beside it, the shared branches (dev, uat, app, main) side by side,
/// then one line per branch. Typing searches this PC and origin at once; a name that isn't there can be created. In a
/// linked project each name shows once, with the letters of the repositories that have it.
/// </summary>
internal sealed class BranchDropdown
{
    /// <summary>A repository's letters, in its colour (a linked project's rows).</summary>
    public sealed record RepoMark(string Repo, string Letters, string Tint);

    /// <param name="Counts">"↑2 ↓3", or in a linked project "SW ↓11"; "" when even with origin.</param>
    /// <param name="Origin">Only on origin: picking it checks it out.</param>
    /// <param name="Repos">The repositories that have it (a linked project's).</param>
    public sealed record Row(string Tag, string Name, string Group, string When, string Counts, bool Current = false, bool Origin = false, IReadOnlyList<string>? Repos = null);

    private const double PopupWidth = 510, LinkedWidth = 590, RowHeight = 34;
    private const int MaxShown = 150;

    private readonly Flyout _flyout = new() { Placement = FlyoutPlacementMode.BottomEdgeAlignedLeft };
    private readonly TextBox _search = new() { PlaceholderText = "Find a branch" };
    private readonly Button _new = CrewButton("\uE710", "New branch");
    private readonly Grid _tiles = new() { ColumnSpacing = 8 };
    private readonly ListView _list = new() { SelectionMode = ListViewSelectionMode.None, IsItemClickEnabled = true, MaxHeight = 440 };
    private readonly Border _createRow = new() { Visibility = Visibility.Collapsed };
    private readonly TextBlock _createText = new() { FontSize = 13, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
    private readonly StackPanel _panel;
    private readonly FilterChips _scopes = new(); // a linked project: all its repositories, or one alone
    private IReadOnlyList<Row> _shared = [], _rows = [];
    private IReadOnlyList<RepoMark> _marks = [];
    private string _shown = "";
    private bool _open;

    /// <summary>A branch picked: its <see cref="Row.Tag"/>.</summary>
    public event Action<string>? Picked;

    /// <summary>New branch, with the name typed so far ("" from the button with nothing typed).</summary>
    public event Action<string>? New;

    public event Action? Opening, Closed;

    /// <summary>The repository it's about in a linked project; "" all of them (each time it opens, unless opened for one).</summary>
    public string Scope { get; private set; } = "";

    /// <summary>Another <see cref="Scope"/> was picked: the owner sets its rows.</summary>
    public event Action? ScopeChanged;

    /// <summary>The choices of <see cref="Scope"/>: a tag, its label and how many branches it has; none hides them.</summary>
    public void SetScopes(IReadOnlyList<(string Tag, string Label, int Count)> scopes)
    {
        _scopes.Root.Visibility = scopes.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        if (scopes.Count > 0) _scopes.Set(scopes, Scope);
    }

    /// <summary>A row's right-click menu (null: none).</summary>
    public Func<Row, MenuFlyout?>? Menu { get; set; }

    /// <summary>What a typed name becomes as a branch's (spaces turn into "-"); "" when it can't be one.</summary>
    public Func<string, string>? NameOf { get; set; }

    public BranchDropdown()
    {
        var p = Theme.Current;
        for (var i = 0; i < 4; i++) _tiles.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var head = new Grid { ColumnSpacing = 8 };
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        _new.Height = SearchHeight;
        Grid.SetColumn(_new, 1);
        head.Children.Add(SearchField(_search));
        head.Children.Add(_new);
        _list.ItemContainerTransitions = new Microsoft.UI.Xaml.Media.Animation.TransitionCollection(); // rows are there when it opens

        var create = new Button
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Left,
            Padding = new Thickness(12, 8, 12, 8),
            CornerRadius = new CornerRadius(6),
            BorderThickness = new Thickness(0),
            Content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, Children = { new FontIcon { Glyph = "\uE710", FontSize = 13, Foreground = Theme.B(p.AccentText) }, _createText } },
        };
        var clear = Theme.B(p.Card, 0);
        Paint(create, clear, Theme.B(p.Card2), Theme.B(p.Card2), Theme.B(p.Text1), Theme.B(p.Text1), clear, clear);
        create.Click += (_, _) => MakeNew();
        _createRow.BorderBrush = Theme.B(p.Border);
        _createRow.BorderThickness = new Thickness(0, 1, 0, 0);
        _createRow.Padding = new Thickness(0, 6, 0, 0);
        _createRow.Child = create;

        _panel = new StackPanel { Spacing = 10, Children = { head, _scopes.Root, _tiles, _list, _createRow } };
        _scopes.Root.Visibility = Visibility.Collapsed;
        _scopes.Picked += tag =>
        {
            Scope = tag;
            ScopeChanged?.Invoke();
            _search.Focus(FocusState.Programmatic);
        };
        _flyout.Content = _panel;
        _flyout.FlyoutPresenterStyle = new Style(typeof(FlyoutPresenter))
        {
            BasedOn = FlyoutBase(),
            Setters =
            {
                new Setter(FrameworkElement.MaxWidthProperty, LinkedWidth + 26),
                new Setter(Control.PaddingProperty, new Thickness(12)),
                new Setter(ScrollViewer.HorizontalScrollModeProperty, ScrollMode.Disabled),
                new Setter(ScrollViewer.HorizontalScrollBarVisibilityProperty, ScrollBarVisibility.Disabled),
            },
        };
        _flyout.Opening += (_, _) =>
        {
            Opening?.Invoke();
            _open = true;
            Fill();
        };
        _flyout.Opened += (_, _) =>
        {
            _search.Focus(FocusState.Programmatic);
            HideOwnClear(_search);
        };
        _flyout.Closing += (_, _) => _search.Text = ""; // while it's still on screen: emptied after, the box doesn't say so and Clear stays
        _flyout.Closed += (_, _) => { _open = false; Closed?.Invoke(); };
        _new.Click += (_, _) => MakeNew();
        _search.TextChanged += (_, _) => Fill();
        _search.KeyDown += (_, e) =>
        {
            if (e.Key == VirtualKey.Enter)
            {
                e.Handled = true;
                if (_search.Text.Trim().Length == 0) return;
                if (_list.Items.OfType<ListViewItem>().Select(i => i.Tag).OfType<Row>().FirstOrDefault() is { } first) Pick(first);
                else if (_createRow.Visibility == Visibility.Visible) MakeNew();
            }
            else if (e.Key == VirtualKey.Down && _list.Items.OfType<ListViewItem>().FirstOrDefault(i => i.Tag is Row) is { } row)
            {
                e.Handled = true;
                row.Focus(FocusState.Keyboard);
            }
        };
        // A row that is its own ListViewItem reports its content as the clicked item.
        _list.ItemClick += (_, e) =>
        {
            if (_list.Items.OfType<ListViewItem>().FirstOrDefault(i => ReferenceEquals(i.Content, e.ClickedItem) || ReferenceEquals(i, e.ClickedItem)) is { Tag: Row r }) Pick(r);
        };
    }

    /// <param name="scope">In a linked project, the repository to open it for ("" all).</param>
    public void OpenAt(FrameworkElement anchor, string scope = "")
    {
        Scope = scope;
        _flyout.ShowAt(anchor);
    }

    public void Hide() => _flyout.Hide();

    /// <summary>The list's rows (in their order, grouped), the shared branches for the tiles (at most four), and a linked project's repositories.</summary>
    public void Set(IReadOnlyList<Row> shared, IReadOnlyList<Row> rows, IReadOnlyList<RepoMark>? marks = null)
    {
        (_shared, _rows, _marks) = (shared.Take(4).ToList(), rows, marks ?? []);
        if (_open) Fill(); // read again while it's open: changed in place, the search as typed
    }

    private string Typed()
    {
        var t = _search.Text.Trim();
        return t.Length == 0 ? "" : NameOf?.Invoke(t) ?? t;
    }

    /// <summary>Closes the list, then does what was picked (it may open a box of its own).</summary>
    private void Leave(Action then)
    {
        _flyout.Hide();
        _list.DispatcherQueue.TryEnqueue(() => then());
    }

    private void MakeNew()
    {
        var name = Typed(); // read first: the search empties when the list opens again
        Leave(() => New?.Invoke(name));
    }

    private void Pick(Row r)
    {
        _flyout.Hide();
        if (!r.Current) Picked?.Invoke(r.Tag);
    }

    private static string Key(Row r) => $"{r.Tag}|{r.Name}|{r.Group}|{r.When}|{r.Counts}|{r.Current}|{string.Join(",", r.Repos ?? [])}";

    private void Fill()
    {
        var words = _search.Text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var searching = words.Length > 0;
        var all = searching
            ? _shared.Concat(_rows).DistinctBy(r => r.Tag).Where(r => words.All(w => r.Name.Contains(w, StringComparison.OrdinalIgnoreCase)))
                .Select(r => r with { Group = r.Origin ? "On origin" : "On this PC" }).OrderBy(r => r.Origin).ToList()
            : _rows.ToList();
        // The same list again (a read after a fetch that changed nothing here): left as it is, scroll and focus too.
        var key = string.Join("\n", words) + "\n#" + string.Join("\n", _shared.Concat(all).Select(Key)) + "\n#" + string.Join(",", _marks.Select(m => m.Repo));
        var name = Typed();
        var create = searching && name.Length > 0 && _shared.Concat(_rows).All(r => r.Name != name);
        _createRow.Visibility = create ? Visibility.Visible : Visibility.Collapsed;
        _createText.Text = "Create " + name;
        if (key == _shown) return;
        _shown = key;

        _panel.Width = _scopes.Root.Visibility == Visibility.Visible ? LinkedWidth : PopupWidth;
        FillTiles(searching);
        _list.Items.Clear();
        var counts = all.GroupBy(r => r.Group).ToDictionary(g => g.Key, g => g.Count());
        string? group = null;
        foreach (var r in all.Take(MaxShown))
        {
            if (r.Group != group) _list.Items.Add(Heading(group = r.Group, counts[r.Group]));
            _list.Items.Add(Line(r, words));
        }
        if (all.Count > MaxShown) _list.Items.Add(Note($"{all.Count - MaxShown} more: type to narrow down"));
        if (all.Count == 0) _list.Items.Add(Note(searching ? "No branch matches." : "No other branches."));
    }

    private void FillTiles(bool searching)
    {
        _tiles.Visibility = searching || _shared.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        if (searching) return;
        var p = Theme.Current;
        _tiles.Children.Clear();
        for (var i = 0; i < _shared.Count; i++)
        {
            var r = _shared[i];
            var name = new TextBlock { Text = r.Name, FontSize = 13, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis };
            var sub = new TextBlock
            {
                Text = r.Current ? "Current" + (r.Counts.Length > 0 ? " · " + r.Counts : "") : r.Counts.Length > 0 ? r.Counts : r.Origin ? "On origin" : "Up to date",
                FontSize = 11.5,
                Foreground = Theme.B(r.Counts.Length > 0 || r.Current ? p.AccentText : p.Text3),
                TextTrimming = TextTrimming.CharacterEllipsis,
            };
            var tile = new Button
            {
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Left,
                Padding = new Thickness(12, 7, 12, 8),
                CornerRadius = new CornerRadius(8),
                BorderThickness = new Thickness(1),
                Content = new StackPanel { Spacing = 1, Children = { name, sub } },
            };
            var edge = Theme.B(r.Current ? p.AccentText : p.Border);
            Paint(tile, Theme.B(p.Card2), Theme.B(p.Border), Theme.B(p.Border), Theme.B(p.Text1), Theme.B(p.Text1), edge, edge);
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(tile, r.Name + ", " + sub.Text);
            tile.Click += (_, _) => Pick(r);
            tile.ContextFlyout = Menu?.Invoke(r);
            Grid.SetColumn(tile, i);
            _tiles.Children.Add(tile);
        }
    }

    private static ListViewItem Note(string text) =>
        new() { IsEnabled = false, MinHeight = 0, Padding = new Thickness(10, 8, 10, 8), Content = new TextBlock { Text = text, FontSize = 12.5, Foreground = Theme.B(Theme.Current.Text3) } };

    private static ListViewItem Heading(string text, int count)
    {
        var line = new Grid();
        line.Children.Add(new TextBlock { Text = text, FontSize = 12, FontWeight = FontWeights.SemiBold, Foreground = Theme.B(Theme.Current.Text3) });
        line.Children.Add(new TextBlock { Text = count.ToString(), FontSize = 12, Foreground = Theme.B(Theme.Current.Text3), HorizontalAlignment = HorizontalAlignment.Right });
        return new ListViewItem { IsEnabled = false, MinHeight = 0, Padding = new Thickness(10, 10, 12, 4), HorizontalContentAlignment = HorizontalAlignment.Stretch, Content = line };
    }

    /// <summary>One branch: a tick when it's checked out, its name, its counts or repositories, and when it was last worked on.</summary>
    private ListViewItem Line(Row r, string[] words)
    {
        var p = Theme.Current;
        var grid = new Grid { ColumnSpacing = 10, Height = RowHeight };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(16) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(48) });
        void Put(FrameworkElement e, int column)
        {
            e.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(e, column);
            grid.Children.Add(e);
        }
        if (r.Current) Put(new FontIcon { Glyph = "\uE73E", FontSize = 12, Foreground = Theme.B(p.SuccessText) }, 0);
        var name = new TextBlock { FontSize = 13, Foreground = Theme.B(p.Text1), TextTrimming = TextTrimming.CharacterEllipsis, FontWeight = r.Current ? FontWeights.SemiBold : FontWeights.Normal };
        Mark(name, r.Name, words);
        Put(name, 1);
        if (r.Counts.Length > 0) Put(new TextBlock { Text = r.Counts, FontSize = 12, FontWeight = FontWeights.SemiBold, Foreground = Theme.B(p.AccentText) }, 2);
        else if (r.Origin) Put(new TextBlock { Text = "origin", FontSize = 12, Foreground = Theme.B(p.Text3) }, 2);
        if (_marks.Count > 0)
        {
            // A column per repository, so the letters line up down the list.
            var marks = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4 };
            foreach (var m in _marks)
            {
                var chip = Chip(m);
                chip.Opacity = r.Repos?.Contains(m.Repo) == true ? 1 : 0;
                marks.Children.Add(chip);
            }
            Put(marks, 3);
        }
        Put(new TextBlock { Text = r.When, FontSize = 12, Foreground = Theme.B(p.Text3), HorizontalAlignment = HorizontalAlignment.Right }, 4);
        var item = new ListViewItem
        {
            Tag = r,
            Content = grid,
            MinHeight = 0,
            Padding = new Thickness(10, 0, 12, 0),
            CornerRadius = new CornerRadius(6),
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
        };
        var has = r.Repos is { Count: > 0 } on ? ", in " + string.Join(", ", on.Select(Crew.Core.Git.LinkedGit.NameOf)) : "";
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(item, r.Name + (r.Current ? ", current" : "") + (r.Origin ? ", on origin" : "") + has);
        item.ContextFlyout = Menu?.Invoke(r);
        Press(item, () => Pick(r));
        return item;
    }

    /// <summary>A repository's two letters on its colour, small (branch rows, the Commit panel).</summary>
    public static Border Chip(RepoMark m) => new()
    {
        MinWidth = 28,
        Height = 20,
        CornerRadius = new CornerRadius(5),
        Background = Theme.Soft(m.Tint),
        VerticalAlignment = VerticalAlignment.Center,
        Child = new TextBlock { Text = m.Letters, FontSize = 10.5, FontWeight = FontWeights.Bold, Foreground = Theme.B(Theme.TextOn(m.Tint)), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center },
    };

    /// <summary>The name with what was typed in the accent colour.</summary>
    private static void Mark(TextBlock t, string name, string[] words)
    {
        var on = new bool[name.Length];
        foreach (var w in words)
            for (var at = name.IndexOf(w, StringComparison.OrdinalIgnoreCase); at >= 0; at = name.IndexOf(w, at + w.Length, StringComparison.OrdinalIgnoreCase))
                Array.Fill(on, true, at, w.Length);
        if (!on.Contains(true)) { t.Text = name; return; }
        for (var i = 0; i < name.Length;)
        {
            var to = i;
            while (to < name.Length && on[to] == on[i]) to++;
            var run = new Run { Text = name[i..to] };
            if (on[i]) run.Foreground = Theme.B(Theme.Current.AccentText);
            t.Inlines.Add(run);
            i = to;
        }
    }
}
