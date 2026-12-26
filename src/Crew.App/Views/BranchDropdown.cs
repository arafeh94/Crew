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
/// The Git tab's branch list: at the left its groups (Recent, Shared, Yours, On origin, All), a linked project's
/// repositories under them and New branch; at the right a search over the picked group, each branch with its last commit.
/// Typing searches every group at once; a name that isn't there can be created. In a linked project each name shows
/// once, with the letters of the repositories that have it. Its surfaces are the tab's side panel's.
/// </summary>
internal sealed class BranchDropdown
{
    /// <summary>A repository's letters, in its colour (a linked project's rows).</summary>
    public sealed record RepoMark(string Repo, string Letters, string Tint);

    /// <param name="Counts">"↑2 ↓3", or in a linked project "SW ↓11"; "" when even with origin.</param>
    /// <param name="Origin">Only on origin: picking it checks it out.</param>
    /// <param name="Repos">The repositories that have it (a linked project's).</param>
    /// <param name="Last">Its last commit's title.</param>
    /// <param name="At">When that was: Yours and On origin go by it.</param>
    public sealed record Row(string Tag, string Name, string Group, string When, string Counts, bool Current = false, bool Origin = false, IReadOnlyList<string>? Repos = null,
        string Last = "", DateTimeOffset At = default);

    private const double PopupWidth = 680, PopupHeight = 500, RowHeight = 56;
    internal const double RailWidth = 176;
    private const int MaxShown = 150;

    private readonly Flyout _flyout = new() { Placement = FlyoutPlacementMode.BottomEdgeAlignedLeft };
    private readonly TextBox _search = new() { PlaceholderText = "Find a branch" };
    private readonly Button _new = CrewButton("\uE710", "New branch", primary: true);
    private readonly ListView _list = new() { SelectionMode = ListViewSelectionMode.None, IsItemClickEnabled = true, Padding = new Thickness(8, 8, 8, 4) };
    private readonly Border _createRow = new() { Visibility = Visibility.Collapsed };
    private readonly TextBlock _createText = new() { FontSize = 13, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
    private readonly Grid _panel;
    private static readonly string[] Groups = ["Recent", "Shared", "Yours", "On origin", "All"];
    private readonly Rail _groups = new(accent: true);
    private readonly Rail _scopes = new(accent: false); // a linked project: all its repositories, or one alone
    private readonly StackPanel _repos;
    private string _group = Groups[0];
    private bool _groupInSearch; // a group picked while searching narrows the search to it
    private readonly Dictionary<string, ListViewItem> _lines = []; // the rows made so far: another group shows them again
    private IReadOnlyList<Row> _shared = [], _rows = [];
    private IReadOnlyList<RepoMark> _marks = [];
    private string _shown = "";
    private bool _open;

    /// <summary>A branch picked: its <see cref="Row.Tag"/>.</summary>
    public event Action<string>? Picked;

    /// <summary>New branch, with the name typed so far ("" from the button with nothing typed).</summary>
    public event Action<string>? New;

    public event Action? Opening, Closed;

    /// <summary>A linked project's branches in use, each with the repositories on it; more than one: the list opens with them, each a click from being everyone's.</summary>
    public IReadOnlyList<(string Branch, IReadOnlyList<RepoMark> Repos)> Differ { get; set; } = [];

    /// <summary>One of <see cref="Differ"/> picked for every repository.</summary>
    public event Action<string>? UseInAll;

    private readonly Border _differ = new() { Visibility = Visibility.Collapsed, Margin = new Thickness(8, 8, 8, 0) };
    private string _differShown = "";

    /// <summary>The repository it's about in a linked project; "" all of them (each time it opens, unless opened for one).</summary>
    public string Scope { get; private set; } = "";

    /// <summary>Another <see cref="Scope"/> was picked: the owner sets its rows.</summary>
    public event Action? ScopeChanged;

    /// <summary>The choices of <see cref="Scope"/>: a repository ("" all) and its label; none hides them.</summary>
    public void SetScopes(IReadOnlyList<(string Tag, string Label, RepoMark? Mark)> scopes)
    {
        _repos.Visibility = scopes.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        if (scopes.Count > 0) _scopes.Set(scopes, Scope);
    }

    /// <summary>A row's right-click menu (null: none).</summary>
    public Func<Row, MenuFlyout?>? Menu { get; set; }

    /// <summary>What a typed name becomes as a branch's (spaces turn into "-"); "" when it can't be one.</summary>
    public Func<string, string>? NameOf { get; set; }

    public BranchDropdown()
    {
        var p = Theme.Current;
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
        _createRow.Padding = new Thickness(8, 6, 8, 6);
        _createRow.Child = create;

        _repos = new StackPanel { Margin = new Thickness(0, 12, 0, 0), Spacing = 4, Visibility = Visibility.Collapsed };
        _repos.Children.Add(new TextBlock { Text = "Repos", FontSize = 11.5, FontWeight = FontWeights.SemiBold, Foreground = Theme.B(p.Text3), Margin = new Thickness(12, 0, 0, 2) });
        _repos.Children.Add(_scopes.Root);
        _groups.Set(Groups.Select(g => (g, g, (RepoMark?)null)).ToList(), _group);
        _groups.Picked += tag =>
        {
            (_group, _groupInSearch) = (tag, _search.Text.Trim().Length > 0);
            Fill();
            _search.Focus(FocusState.Programmatic);
        };
        _scopes.Picked += tag =>
        {
            Scope = tag;
            ScopeChanged?.Invoke();
            _search.Focus(FocusState.Programmatic);
        };

        var rail = new Grid { Background = Theme.B(p.Strip), BorderBrush = Theme.B(p.Border), BorderThickness = new Thickness(0, 0, 1, 0), Padding = new Thickness(8, 12, 8, 10), RowSpacing = 10 };
        rail.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        rail.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        rail.Children.Add(new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = new StackPanel { Children = { _groups.Root, _repos } } });
        _new.HorizontalAlignment = HorizontalAlignment.Stretch;
        _new.Height = 36;
        Grid.SetRow(_new, 1);
        rail.Children.Add(_new);

        var top = SearchTop(_search);

        var right = new Grid();
        right.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        right.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        right.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        right.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        Grid.SetRow(_differ, 1);
        Grid.SetRow(_list, 2);
        Grid.SetRow(_createRow, 3);
        right.Children.Add(_differ);
        right.Children.Add(top);
        right.Children.Add(_list);
        right.Children.Add(_createRow);

        _panel = new Grid { Width = PopupWidth, Height = PopupHeight, Background = Theme.B(p.Page) };
        _panel.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(RailWidth) });
        _panel.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        Grid.SetColumn(right, 1);
        _panel.Children.Add(rail);
        _panel.Children.Add(right);
        _flyout.Content = _panel;
        _flyout.FlyoutPresenterStyle = Presenter(PopupWidth);
        _flyout.Opening += (_, _) =>
        {
            (_group, _groupInSearch) = (Groups[0], false);
            _panel.Height = _flyout.XamlRoot is { } root ? Math.Clamp(root.Size.Height - 130, 260, PopupHeight) : PopupHeight; // a low window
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
        _search.TextChanged += (_, _) =>
        {
            if (string.IsNullOrWhiteSpace(_search.Text)) _groupInSearch = false;
            Fill();
        };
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

    // ---- Shared with RepoDropdown, so the two look the same --------------------------------------------------------

    /// <summary>The popup itself: the side panel's surface; <paramref name="padding"/>: round a form (Commit, Create pull request).</summary>
    internal static Style Presenter(double width, Thickness padding = default) => new(typeof(FlyoutPresenter))
    {
        BasedOn = FlyoutBase(),
        Setters =
        {
            new Setter(FrameworkElement.MaxWidthProperty, width + 2),
            new Setter(Control.PaddingProperty, padding),
            new Setter(Control.BackgroundProperty, Theme.B(Theme.Current.Page)),
            new Setter(Control.BorderBrushProperty, Theme.B(Theme.Current.Border)),
            new Setter(ScrollViewer.HorizontalScrollModeProperty, ScrollMode.Disabled),
            new Setter(ScrollViewer.HorizontalScrollBarVisibilityProperty, ScrollBarVisibility.Disabled),
        },
    };

    /// <summary>The search on the list's own surface, with a line under it instead of a box round it.</summary>
    internal static Border SearchTop(TextBox search)
    {
        var field = SearchPill(search);
        var bare = Theme.B(Theme.Current.Page);
        foreach (var key in new[] { "TextControlBackground", "TextControlBackgroundPointerOver", "TextControlBackgroundFocused", "TextControlBorderBrush", "TextControlBorderBrushPointerOver", "TextControlElevationBorderBrush", "TextControlBorderBrushFocused", "TextControlElevationBorderFocusedBrush" })
            search.Resources[key] = bare;
        (search.Background, search.BorderBrush, search.FontSize) = (bare, bare, 14);
        return new Border { BorderBrush = Theme.B(Theme.Current.Border), BorderThickness = new Thickness(0, 0, 0, 1), Padding = new Thickness(6, 6, 6, 6), Child = field };
    }

    internal static Border CurrentPill() => new()
    {
        Background = Theme.Soft(Theme.Current.Accent),
        CornerRadius = new CornerRadius(11),
        Padding = new Thickness(10, 3, 10, 4),
        VerticalAlignment = VerticalAlignment.Center,
        Child = new TextBlock { Text = "Current", FontSize = 11.5, FontWeight = FontWeights.SemiBold, Foreground = Theme.B(Theme.Current.AccentText) },
    };

    /// <summary>A row of the list: outlined in the accent when it's the current one.</summary>
    internal static ListViewItem RowItem(object tag, UIElement content, bool current)
    {
        var p = Theme.Current;
        return new()
        {
            Tag = tag,
            Content = new Border
            {
                Height = RowHeight,
                CornerRadius = new CornerRadius(8),
                BorderThickness = new Thickness(1),
                BorderBrush = Theme.B(current ? p.Accent : p.Card, current ? (byte)255 : (byte)0),
                Background = Theme.B(p.Card, current ? (byte)255 : (byte)0),
                Child = content,
            },
            MinHeight = 0,
            Padding = new Thickness(0),
            Margin = new Thickness(0, 0, 0, 4),
            CornerRadius = new CornerRadius(8),
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
        };
    }

    /// <param name="scope">In a linked project, the repository to open it for ("" all).</param>
    public void OpenAt(FrameworkElement anchor, string scope = "")
    {
        Scope = scope;
        _flyout.ShowAt(anchor);
    }

    public void Hide() => _flyout.Hide();

    public bool IsOpen => _open;

    /// <summary>The list's rows (in their order, grouped), the shared branches, and a linked project's repositories.</summary>
    public void Set(IReadOnlyList<Row> shared, IReadOnlyList<Row> rows, IReadOnlyList<RepoMark>? marks = null)
    {
        (_shared, _rows, _marks) = (shared, rows, marks ?? []);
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

    private static string Key(Row r) => $"{r.Tag}|{r.Name}|{r.When}|{r.Counts}|{r.Current}|{r.Last}|{string.Join(",", r.Repos ?? [])}";

    /// <summary>A group's branches: the one checked out leads Recent.</summary>
    private List<Row> Of(string group)
    {
        var all = _shared.Concat(_rows).DistinctBy(r => r.Tag).ToList();
        return group switch
        {
            "Recent" => all.Where(r => r.Current).Concat(_rows.Where(r => r.Group == "Recent" && !r.Current)).ToList(),
            "Shared" => _shared.ToList(),
            "Yours" => _rows.Where(r => !r.Origin).OrderByDescending(r => r.At).ToList(),
            "On origin" => _rows.Where(r => r.Origin).OrderByDescending(r => r.At).ToList(),
            _ => [.. _shared, .. _rows.Where(r => !r.Origin).OrderByDescending(r => r.At), .. _rows.Where(r => r.Origin).OrderByDescending(r => r.At)],
        };
    }

    private void Fill()
    {
        var words = _search.Text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var searching = words.Length > 0;
        List<Row> Hits(string g) => Of(g).Where(r => words.All(w => r.Name.Contains(w, StringComparison.OrdinalIgnoreCase))).ToList();
        var group = searching && !_groupInSearch ? "All" : _group; // typing looks everywhere
        var all = Hits(group);
        ShowDiffer(Differ.Count > 1 && Scope.Length == 0 && !searching);
        _groups.Select(group);
        foreach (var g in Groups) _groups.Count(g, g == group ? all.Count : Hits(g).Count);
        var name = Typed();
        var create = searching && name.Length > 0 && _shared.Concat(_rows).All(r => r.Name != name);
        _createRow.Visibility = create ? Visibility.Visible : Visibility.Collapsed;
        _createText.Text = "Create " + name;
        // The same list again (a read after a fetch that changed nothing here): left as it is, scroll and focus too.
        var typed = string.Join("\n", words);
        var key = group + "\n" + typed + "\n#" + string.Join("\n", all.Select(Key)) + "\n#" + string.Join(",", _marks.Select(m => m.Repo));
        if (key == _shown) return;
        _shown = key;

        _list.Items.Clear();
        if (_lines.Count > 600) _lines.Clear();
        foreach (var r in all.Take(MaxShown))
        {
            var k = $"{Key(r)}|{_marks.Count}|{typed}";
            if (!_lines.TryGetValue(k, out var line)) _lines[k] = line = Line(r, words);
            _list.Items.Add(line);
        }
        if (all.Count > MaxShown) _list.Items.Add(Note($"{all.Count - MaxShown} more: type to narrow down"));
        if (all.Count == 0) _list.Items.Add(Note(searching ? "No branch matches." : "No branches here."));
    }

    /// <summary>"Repos on different branches": each branch in use, who is on it, and a button that puts them all there.</summary>
    private void ShowDiffer(bool show)
    {
        _differ.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        if (!show) return;
        var key = string.Join("\n", Differ.Select(d => d.Branch + "|" + string.Join(",", d.Repos.Select(r => r.Repo))));
        if (key == _differShown) return;
        _differShown = key;
        var p = Theme.Current;
        var rows = new StackPanel { Spacing = 8 };
        rows.Children.Add(new TextBlock { Text = "Repos on different branches", FontSize = 13.5, FontWeight = FontWeights.SemiBold, Foreground = Theme.B(p.WarningText) });
        foreach (var (branch, repos) in Differ)
        {
            var row = new Grid { ColumnSpacing = 10 };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.Children.Add(new StackPanel
            {
                Spacing = 1,
                VerticalAlignment = VerticalAlignment.Center,
                Children =
                {
                    new TextBlock { Text = string.Join(", ", repos.Select(r => Crew.Core.Git.LinkedGit.NameOf(r.Repo))), FontSize = 12, Foreground = Theme.B(p.Text2), TextTrimming = TextTrimming.CharacterEllipsis },
                    new TextBlock { Text = branch.Length > 0 ? branch : "No branch", FontSize = 13.5, FontWeight = FontWeights.SemiBold, Foreground = Theme.B(p.Text1), TextTrimming = TextTrimming.CharacterEllipsis },
                },
            });
            if (branch.Length > 0)
            {
                var use = CrewButton(BranchIcon(), "Use for all");
                use.VerticalAlignment = VerticalAlignment.Center;
                Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(use, "Use for all, " + branch);
                use.Click += (_, _) => Leave(() => UseInAll?.Invoke(branch));
                Grid.SetColumn(use, 1);
                row.Children.Add(use);
            }
            rows.Children.Add(row);
        }
        (_differ.Background, _differ.CornerRadius, _differ.Padding, _differ.Child) = (Theme.B(p.Card), new CornerRadius(8), new Thickness(14, 10, 10, 10), rows);
    }

    internal static ListViewItem Note(string text) =>
        new() { IsEnabled = false, MinHeight = 0, Padding = new Thickness(10, 8, 10, 8), Content = new TextBlock { Text = text, FontSize = 12.5, Foreground = Theme.B(Theme.Current.Text3) } };

    /// <summary>One branch: its name over its last commit; at the right who has it, when it was last worked on and its counts, or Current.</summary>
    private ListViewItem Line(Row r, string[] words)
    {
        var p = Theme.Current;
        var grid = new Grid { ColumnSpacing = 10, Padding = new Thickness(14, 0, 12, 0) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        void Put(FrameworkElement e, int column)
        {
            e.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(e, column);
            grid.Children.Add(e);
        }
        var name = new TextBlock { FontSize = 13.5, FontWeight = FontWeights.SemiBold, Foreground = Theme.B(p.Text1), TextTrimming = TextTrimming.CharacterEllipsis };
        Mark(name, r.Name, words);
        var text = new StackPanel { Spacing = 1, Children = { name } };
        if (r.Last.Length > 0) text.Children.Add(new TextBlock { Text = r.Last, FontSize = 12, Foreground = Theme.B(p.Text2), TextTrimming = TextTrimming.CharacterEllipsis, MaxLines = 1 });
        Put(text, 0);
        if (r.Current)
        {
            var on = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10 };
            if (r.Counts.Length > 0) on.Children.Add(CountsText(r.Counts));
            on.Children.Add(CurrentPill());
            Put(on, 2);
        }
        else
        {
            if (r.Repos is { } has && _marks.Count > 0)
            {
                var marks = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4 };
                foreach (var m in _marks.Where(m => has.Contains(m.Repo))) marks.Children.Add(Chip(m));
                Put(marks, 1);
            }
            var side = new StackPanel { MinWidth = 36, Spacing = 1, Children = { new TextBlock { Text = r.When, FontSize = 12, Foreground = Theme.B(p.Text2), HorizontalAlignment = HorizontalAlignment.Right } } };
            if (r.Counts.Length > 0) side.Children.Add(CountsText(r.Counts));
            Put(side, 2);
        }
        var item = RowItem(r, grid, r.Current);
        var where = r.Repos is { Count: > 0 } repos ? ", in " + string.Join(", ", repos.Select(Crew.Core.Git.LinkedGit.NameOf)) : "";
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(item, r.Name + (r.Current ? ", current" : "") + (r.Origin ? ", on origin" : "") + where);
        item.ContextFlyout = Menu?.Invoke(r);
        Press(item, () => Pick(r));
        return item;
    }

    private static TextBlock CountsText(string counts) => new()
    {
        Text = counts, FontSize = 12, FontWeight = FontWeights.SemiBold, Foreground = Theme.B(Theme.Current.AccentText),
        HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center,
    };

    /// <summary>A column of choices at the left, one picked: the groups (tinted in the accent, with how many each holds) or the repositories.</summary>
    internal sealed class Rail(bool accent)
    {
        private readonly List<(string Tag, Button Box, TextBlock Label, TextBlock Count)> _items = [];
        private string _shape = "";

        public StackPanel Root { get; } = new() { Spacing = 2 };

        public event Action<string>? Picked;

        public void Set(IReadOnlyList<(string Tag, string Label, RepoMark? Mark)> items, string selected)
        {
            var shape = string.Join("\n", items);
            if (shape != _shape)
            {
                _shape = shape;
                Root.Children.Clear();
                _items.Clear();
                foreach (var (tag, text, mark) in items)
                {
                    var label = new TextBlock { Text = text, FontSize = 13, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
                    var count = new TextBlock { FontSize = 12, VerticalAlignment = VerticalAlignment.Center };
                    var line = new Grid { ColumnSpacing = 8 };
                    line.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                    line.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                    line.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                    if (mark is not null) line.Children.Add(Chip(mark));
                    else line.ColumnSpacing = 0;
                    Grid.SetColumn(label, 1);
                    Grid.SetColumn(count, 2);
                    line.Children.Add(label);
                    line.Children.Add(count);
                    var box = new Button
                    {
                        HorizontalAlignment = HorizontalAlignment.Stretch,
                        HorizontalContentAlignment = HorizontalAlignment.Stretch,
                        Height = 32,
                        MinHeight = 0,
                        Padding = new Thickness(mark is null ? 12 : 8, 0, 10, 0),
                        CornerRadius = new CornerRadius(7),
                        BorderThickness = new Thickness(0),
                        Content = line,
                    };
                    Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(box, text);
                    box.Click += (_, _) =>
                    {
                        Select(tag);
                        Picked?.Invoke(tag);
                    };
                    _items.Add((tag, box, label, count));
                    Root.Children.Add(box);
                }
            }
            Select(selected);
        }

        public void Count(string tag, int n)
        {
            var i = _items.First(x => x.Tag == tag);
            i.Count.Text = n.ToString();
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(i.Box, $"{i.Label.Text}, {n}");
        }

        public void Select(string tag)
        {
            var p = Theme.Current;
            foreach (var (t, box, label, count) in _items)
            {
                var on = t == tag;
                var back = on ? accent ? Theme.Soft(p.Accent) : Theme.B(p.Card2) : Theme.B(p.Card, 0);
                var ink = Theme.B(!on ? p.Text2 : accent ? p.AccentText : p.Text1);
                Paint(box, back, on ? back : Theme.B(p.Card), on ? back : Theme.B(p.Card2), ink, ink, back, back);
                label.Foreground = ink;
                label.FontWeight = on ? FontWeights.SemiBold : FontWeights.Normal;
                count.Foreground = Theme.B(p.Text2);
                Microsoft.UI.Xaml.Automation.AutomationProperties.SetItemStatus(box, on ? "Current" : "");
            }
        }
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
    internal static void Mark(TextBlock t, string name, string[] words)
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
