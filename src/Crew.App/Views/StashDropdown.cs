using Crew.App.Services;
using Crew.Core.Git;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using static Crew.App.Views.WindowHelpers;

namespace Crew.App.Views;

/// <summary>
/// The Git tab's stashes, made as <see cref="BranchDropdown"/>: at the left All and This branch, a linked project's
/// repositories under them and Stash; at the right a search over the picked group, each stash with Apply, Pop and a bin.
/// It stays open while they work: the rows change in place.
/// </summary>
internal sealed class StashDropdown
{
    /// <param name="Here">Made on the branch its repository has checked out.</param>
    public sealed record Row(string Repo, StashEntry Stash, string When, bool Here)
    {
        public string Key => $"{Repo}|{Stash.Message}|{Stash.At.ToUnixTimeSeconds()}";
    }

    private sealed record Shown(ListViewItem Item, TextBlock Under);

    private const double PopupWidth = 680, PopupHeight = 460;
    private static readonly string[] Groups = ["All", "This branch"];

    private readonly Flyout _flyout = new() { Placement = FlyoutPlacementMode.BottomEdgeAlignedRight };
    private readonly TextBox _search = new() { PlaceholderText = "Find a stash" };
    private readonly ListView _list = new() { SelectionMode = ListViewSelectionMode.None, Padding = new Thickness(8, 8, 8, 4) };
    private readonly Button _stash = CrewButton("\uE8F1", "Stash", primary: true);
    private readonly BranchDropdown.Rail _groups = new(accent: true), _scopes = new(accent: false);
    private readonly StackPanel _repos = new() { Margin = new Thickness(0, 12, 0, 0), Spacing = 4, Visibility = Visibility.Collapsed };
    private readonly Dictionary<string, Shown> _lines = []; // the rows made so far
    private readonly Dictionary<string, string> _refs = []; // each stash's ref now: they move up as others are dropped
    private IReadOnlyList<Row> _rows = [];
    private IReadOnlyList<BranchDropdown.RepoMark> _marks = [];
    private string _group = Groups[0], _scope = "", _shown = "";

    /// <summary>A stash's action: the repository, its ref now and its title.</summary>
    public event Action<string, string, string>? Apply, Pop, Drop;

    /// <summary>Puts the uncommitted changes aside.</summary>
    public event Action? Stash;

    public StashDropdown()
    {
        var p = Theme.Current;
        _list.ItemContainerTransitions = new Microsoft.UI.Xaml.Media.Animation.TransitionCollection(); // rows are there when it opens
        _groups.Set(Groups.Select(g => (g, g, (BranchDropdown.RepoMark?)null)).ToList(), _group);
        _groups.Picked += tag => { _group = tag; Fill(); };
        _scopes.Picked += tag => { _scope = tag; Fill(); };
        _repos.Children.Add(new TextBlock { Text = "Repos", FontSize = 11.5, FontWeight = FontWeights.SemiBold, Foreground = Theme.B(p.Text3), Margin = new Thickness(12, 0, 0, 2) });
        _repos.Children.Add(_scopes.Root);

        (_stash.HorizontalAlignment, _stash.Height) = (HorizontalAlignment.Stretch, 36);
        Hint(_stash, "Put your uncommitted changes aside");
        _stash.Click += (_, _) => Stash?.Invoke();
        var rail = new Grid { Background = Theme.B(p.Strip), BorderBrush = Theme.B(p.Border), BorderThickness = new Thickness(0, 0, 1, 0), Padding = new Thickness(8, 12, 8, 10), RowSpacing = 10 };
        rail.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        rail.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        rail.Children.Add(new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = new StackPanel { Children = { _groups.Root, _repos } } });
        Grid.SetRow(_stash, 1);
        rail.Children.Add(_stash);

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
            (_group, _scope) = (Groups[0], "");
            panel.Height = _flyout.XamlRoot is { } root ? Math.Clamp(root.Size.Height - 130, 260, PopupHeight) : PopupHeight; // a low window
            Fill();
        };
        _flyout.Opened += (_, _) =>
        {
            _search.Focus(FocusState.Programmatic);
            HideOwnClear(_search);
        };
        _flyout.Closing += (_, _) => _search.Text = "";
        _search.TextChanged += (_, _) => Fill();
    }

    public void OpenAt(FrameworkElement anchor) => _flyout.ShowAt(anchor);

    /// <summary>The stashes as they are now, newest first, and a linked project's repositories (none: one repository).</summary>
    public void Set(IReadOnlyList<Row> rows, IReadOnlyList<BranchDropdown.RepoMark> marks)
    {
        _rows = rows.DistinctBy(r => r.Key).ToList();
        _marks = marks;
        _refs.Clear();
        foreach (var r in _rows) _refs[r.Key] = r.Stash.Ref;
        foreach (var gone in _lines.Keys.Where(k => !_refs.ContainsKey(k[..k.LastIndexOf('\n')])).ToList()) _lines.Remove(gone);
        if (_flyout.IsOpen) Fill();
    }

    private void Fill()
    {
        if (_scope.Length > 0 && _marks.All(m => m.Repo != _scope)) _scope = "";
        _repos.Visibility = _marks.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        if (_marks.Count > 0) _scopes.Set([("", "All", null), .. _marks.Select(m => (m.Repo, LinkedGit.NameOf(m.Repo), (BranchDropdown.RepoMark?)m))], _scope);
        var words = _search.Text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        List<Row> Hits(string g) => _rows.Where(r => (_scope.Length == 0 || r.Repo == _scope) && (g == "All" || r.Here)
            && words.All(w => r.Stash.Message.Contains(w, StringComparison.OrdinalIgnoreCase))).ToList();
        var all = Hits(_group);
        _groups.Select(_group);
        foreach (var g in Groups) _groups.Count(g, g == _group ? all.Count : Hits(g).Count);
        var chips = _marks.Count > 0 && _scope.Length == 0;
        var look = $"\n{chips}{string.Join(" ", words)}";
        var lines = all.Select(r =>
        {
            if (!_lines.TryGetValue(r.Key + look, out var line)) _lines[r.Key + look] = line = Line(r, words, chips);
            var under = Under(r);
            if (line.Under.Text != under) line.Under.Text = under; // "4m" to "5m", in place
            return line;
        }).ToList();
        var key = $"{_group}|{_scope}{look}\n{string.Join("\n", all.Select(r => r.Key))}";
        if (key == _shown) return;
        _shown = key;
        _list.Items.Clear();
        foreach (var l in lines) _list.Items.Add(l.Item);
        if (all.Count == 0) _list.Items.Add(BranchDropdown.Note(words.Length > 0 ? "No stash matches." : _group == "All" ? "No stashes." : "No stashes from this branch."));
    }

    private static string Under(Row r) => r.Stash.Face().Branch is { Length: > 0 } on ? $"{on} · {r.When}" : r.When;

    /// <summary>One stash: what it holds over the branch and when, then its repository's letters, Apply, Pop and a bin.</summary>
    private Shown Line(Row r, string[] words, bool chip)
    {
        var p = Theme.Current;
        var title = r.Stash.Face().Title;
        var name = new TextBlock { FontSize = 13.5, FontWeight = FontWeights.SemiBold, Foreground = Theme.B(p.Text1), TextTrimming = TextTrimming.CharacterEllipsis };
        BranchDropdown.Mark(name, title, words);
        Hint(name, r.Stash.Message);
        var under = new TextBlock { FontSize = 12, Foreground = Theme.B(p.Text2), TextTrimming = TextTrimming.CharacterEllipsis, MaxLines = 1 };
        var grid = new Grid { ColumnSpacing = 6, Padding = new Thickness(14, 0, 8, 0) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        void Put(FrameworkElement e)
        {
            e.VerticalAlignment = VerticalAlignment.Center;
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            Grid.SetColumn(e, grid.ColumnDefinitions.Count - 1);
            grid.Children.Add(e);
        }
        grid.Children.Add(new StackPanel { Spacing = 1, VerticalAlignment = VerticalAlignment.Center, Children = { name, under } });
        if (chip && _marks.FirstOrDefault(m => m.Repo == r.Repo) is { } mark) Put(BranchDropdown.Chip(mark));
        static Button Small(Button b)
        {
            (b.MinHeight, b.Height, b.Padding) = (0, 28, new Thickness(10, 0, 10, 0));
            return b;
        }
        var apply = Small(CrewButton("", "Apply", text: true));
        var pop = Small(CrewButton("", "Pop"));
        var drop = ToolButton("\uE74D", "Drop");
        Hint(apply, "Put the changes back, keep the stash");
        Hint(pop, "Put the changes back and drop the stash");
        Hint(drop, "Drop the stash");
        Put(apply);
        Put(pop);
        Put(drop);
        var item = BranchDropdown.RowItem(r, grid, current: false);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(item, title);
        var key = r.Key;
        void Do(Action<string, string, string>? what)
        {
            if (_refs.TryGetValue(key, out var at)) what?.Invoke(r.Repo, at, title);
        }
        apply.Click += (_, _) => Do(Apply);
        pop.Click += (_, _) => Do(Pop);
        drop.Click += async (_, _) =>
        {
            // Asked in the row itself, the list staying open (its changes are gone for good once dropped).
            if (await InlineConfirm.InPlaceAsync((Border)item.Content, "Drop this stash?", "Drop")) Do(Drop);
        };
        return new Shown(item, under);
    }
}
