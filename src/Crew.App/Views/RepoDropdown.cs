using Crew.App.Services;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Windows.System;
using static Crew.App.Views.WindowHelpers;

namespace Crew.App.Views;

/// <summary>
/// The Git tab's repository list (its repository block, and an empty shortcut square), made as <see cref="BranchDropdown"/>:
/// at the left All, Recent and Linked, with Link repos and Add project under them; at the right a search over the picked
/// group, each project's name over the branch it's on. Typing searches every group.
/// </summary>
internal sealed class RepoDropdown
{
    /// <param name="Under">Below the name: the branch checked out, or a linked project's repositories.</param>
    public sealed record Row(string Tag, string Name, string Under, bool Linked = false, bool Recent = false, bool Current = false);

    private const double PopupWidth = 620, PopupHeight = 440;
    private static readonly string[] Groups = ["All", "Recent", "Linked"];

    private readonly Flyout _flyout = new() { Placement = FlyoutPlacementMode.BottomEdgeAlignedLeft };
    private readonly TextBox _search = new() { PlaceholderText = "Find a project" };
    private readonly ListView _list = new() { SelectionMode = ListViewSelectionMode.None, IsItemClickEnabled = true, Padding = new Thickness(8, 8, 8, 4) };
    private readonly Button _link = CrewButton("\uE71B", "Link repos"), _add = CrewButton("\uE710", "Add project", primary: true);
    private readonly BranchDropdown.Rail _groups = new(accent: true);
    private readonly Dictionary<string, ListViewItem> _lines = []; // the rows made so far: another group shows them again
    private IReadOnlyList<Row> _rows = [];
    private string _group = Groups[0], _shown = "";
    private bool _groupInSearch;

    /// <summary>A project picked: its <see cref="Row.Tag"/>.</summary>
    public event Action<string>? Picked;

    public event Action? Opening, Closed, Link, Add;

    /// <summary>What All says when there is nothing to pick.</summary>
    public string Empty { get; init; } = "No projects here.";

    public RepoDropdown()
    {
        var p = Theme.Current;
        _list.ItemContainerTransitions = new Microsoft.UI.Xaml.Media.Animation.TransitionCollection(); // rows are there when it opens
        _groups.Set(Groups.Select(g => (g, g, (BranchDropdown.RepoMark?)null)).ToList(), _group);
        _groups.Picked += tag =>
        {
            (_group, _groupInSearch) = (tag, _search.Text.Trim().Length > 0);
            Fill();
            _search.Focus(FocusState.Programmatic);
        };

        foreach (var b in new[] { _link, _add }) (b.HorizontalAlignment, b.Height) = (HorizontalAlignment.Stretch, 36);
        var rail = new Grid { Background = Theme.B(p.Strip), BorderBrush = Theme.B(p.Border), BorderThickness = new Thickness(0, 0, 1, 0), Padding = new Thickness(8, 12, 8, 10), RowSpacing = 8 };
        rail.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        rail.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        rail.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        Grid.SetRow(_link, 1);
        Grid.SetRow(_add, 2);
        rail.Children.Add(_groups.Root);
        rail.Children.Add(_link);
        rail.Children.Add(_add);

        var right = new Grid();
        right.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        right.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        right.Children.Add(BranchDropdown.SearchTop(_search));
        Grid.SetRow(_list, 1);
        right.Children.Add(_list);

        var panel = new Grid { Width = PopupWidth, Height = PopupHeight, Background = Theme.B(p.Page) };
        panel.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(BranchDropdown.RailWidth) });
        panel.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        Grid.SetColumn(right, 1);
        panel.Children.Add(rail);
        panel.Children.Add(right);
        _flyout.Content = panel;
        _flyout.FlyoutPresenterStyle = BranchDropdown.Presenter(PopupWidth);

        _flyout.Opening += (_, _) =>
        {
            (_group, _groupInSearch) = (Groups[0], false);
            panel.Height = _flyout.XamlRoot is { } root ? Math.Clamp(root.Size.Height - 130, 260, PopupHeight) : PopupHeight; // a low window
            Opening?.Invoke();
            Fill();
        };
        _flyout.Opened += (_, _) =>
        {
            _search.Focus(FocusState.Programmatic);
            HideOwnClear(_search);
        };
        _flyout.Closing += (_, _) => _search.Text = "";
        _flyout.Closed += (_, _) => Closed?.Invoke();
        _link.Click += (_, _) => Leave(() => Link?.Invoke());
        _add.Click += (_, _) => Leave(() => Add?.Invoke());
        _search.TextChanged += (_, _) =>
        {
            if (string.IsNullOrWhiteSpace(_search.Text)) _groupInSearch = false;
            Fill();
        };
        _search.KeyDown += (_, e) =>
        {
            var first = _list.Items.OfType<ListViewItem>().FirstOrDefault(i => i.Tag is Row);
            if (e.Key == VirtualKey.Enter)
            {
                e.Handled = true;
                if (_search.Text.Trim().Length > 0 && first?.Tag is Row r) Pick(r);
            }
            else if (e.Key == VirtualKey.Down && first is not null)
            {
                e.Handled = true;
                first.Focus(FocusState.Keyboard);
            }
        };
        // A row that is its own ListViewItem reports its content as the clicked item.
        _list.ItemClick += (_, e) =>
        {
            if (_list.Items.OfType<ListViewItem>().FirstOrDefault(i => ReferenceEquals(i.Content, e.ClickedItem) || ReferenceEquals(i, e.ClickedItem)) is { Tag: Row r }) Pick(r);
        };
    }

    public void OpenAt(FrameworkElement anchor) => _flyout.ShowAt(anchor);

    /// <summary>The projects in their order, and whether there are repositories left to link.</summary>
    public void Set(IReadOnlyList<Row> rows, bool canLink)
    {
        _rows = rows;
        _link.Visibility = canLink ? Visibility.Visible : Visibility.Collapsed;
        if (_flyout.IsOpen) Fill();
    }

    /// <summary>Closes the list, then does what was picked (it may open a box of its own).</summary>
    private void Leave(Action then)
    {
        _flyout.Hide();
        _list.DispatcherQueue.TryEnqueue(() => then());
    }

    private void Pick(Row r)
    {
        _flyout.Hide();
        if (!r.Current) Picked?.Invoke(r.Tag);
    }

    private void Fill()
    {
        var words = _search.Text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        List<Row> Hits(string g) => _rows.Where(r => (g == "All" || (g == "Linked" ? r.Linked : r.Recent)) && words.All(w => r.Name.Contains(w, StringComparison.OrdinalIgnoreCase))).ToList();
        var group = words.Length > 0 && !_groupInSearch ? "All" : _group; // typing looks everywhere
        var all = Hits(group);
        _groups.Select(group);
        foreach (var g in Groups) _groups.Count(g, g == group ? all.Count : Hits(g).Count);
        var typed = string.Join("\n", words);
        var key = $"{group}\n{typed}\n#{string.Join("\n", all)}";
        if (key == _shown) return;
        _shown = key;
        _list.Items.Clear();
        if (_lines.Count > 300) _lines.Clear();
        foreach (var r in all)
        {
            var k = $"{r}|{typed}";
            if (!_lines.TryGetValue(k, out var line)) _lines[k] = line = Line(r, words);
            _list.Items.Add(line);
        }
        if (all.Count == 0) _list.Items.Add(BranchDropdown.Note(words.Length > 0 ? "No project matches." : group == "Linked" ? "No linked projects." : group == "All" ? Empty : "No projects here."));
    }

    /// <summary>One project: its letters on its colour, its name over its branch, and Current.</summary>
    private ListViewItem Line(Row r, string[] words)
    {
        var p = Theme.Current;
        var tint = Theme.Project(r.Name);
        var name = new TextBlock { FontSize = 13.5, FontWeight = FontWeights.SemiBold, Foreground = Theme.B(p.Text1), TextTrimming = TextTrimming.CharacterEllipsis };
        BranchDropdown.Mark(name, r.Name, words);
        var text = new StackPanel { Spacing = 1, VerticalAlignment = VerticalAlignment.Center, Children = { name } };
        if (r.Under.Length > 0) text.Children.Add(new TextBlock { Text = r.Under, FontSize = 12, Foreground = Theme.B(p.Text2), TextTrimming = TextTrimming.CharacterEllipsis, MaxLines = 1 });
        var grid = new Grid { ColumnSpacing = 12, Padding = new Thickness(10, 0, 12, 0) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.Children.Add(new Border
        {
            Width = 34,
            Height = 34,
            CornerRadius = new CornerRadius(8),
            Background = Theme.Soft(tint),
            VerticalAlignment = VerticalAlignment.Center,
            Child = r.Linked
                ? new FontIcon { Glyph = "\uE71B", FontSize = 15, Foreground = Theme.B(Theme.TextOn(tint)) }
                : new TextBlock { Text = Crew.Core.Git.QuickSwitch.Initials(r.Name), FontSize = 12.5, FontWeight = FontWeights.Bold, Foreground = Theme.B(Theme.TextOn(tint)), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center },
        });
        Grid.SetColumn(text, 1);
        grid.Children.Add(text);
        if (r.Current)
        {
            var on = BranchDropdown.CurrentPill();
            Grid.SetColumn(on, 2);
            grid.Children.Add(on);
        }
        var item = BranchDropdown.RowItem(r, grid, r.Current);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(item, r.Name + (r.Linked ? ", linked" : "") + (r.Current ? ", current" : ""));
        Press(item, () => Pick(r));
        return item;
    }
}
