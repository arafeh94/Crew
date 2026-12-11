using Crew.App.Services;
using Crew.Core.Board;
using Crew.Core.Settings;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using static Crew.App.Views.SettingsKit;
using static Crew.App.Views.WindowHelpers;

namespace Crew.App.Views;

/// <summary>
/// Settings → Jira → Views: the views Home's board offers, one row each. A click on a row opens its editor in place.
/// All and In Progress are built in: they can be changed, not deleted, and come first; the user's own drag into order.
/// Saved with the page, as every setting here.
/// </summary>
public sealed partial class SettingsPage
{
    private readonly StackPanel _viewsBuiltIn = new();
    private readonly ListView _viewsOwn = ReorderList(0);
    private readonly List<ViewRow> _viewRows = [];
    private FrameworkElement _viewsTitle = null!;
    private IReadOnlyList<string>? _viewTypes;
    private bool _viewTypesAsked;

    /// <summary>One view's row, built once and kept; its editor is built the first time it opens.</summary>
    private sealed class ViewRow
    {
        public required HomeView View { get; set; }
        public required Border Root { get; init; }
        public required FontIcon Icon { get; init; }
        public required TextBlock Name { get; init; }
        public required TextBlock Line { get; init; }
        public required Button Toggle { get; init; }
        public required Border EditorHolder { get; init; }
        public TextBox? NameBox { get; set; }

        /// <summary>Fills the editor's pickers with the types, statuses and people known now.</summary>
        public Action? FillPickers { get; set; }
        public TextBlock? Count { get; set; }
        public Border? Counting { get; set; }
        public int CountRun { get; set; }
        public bool Open => EditorHolder.Visibility == Visibility.Visible;
    }

    private FrameworkElement[] ViewsSection()
    {
        _buildSection = "Views";
        _rows.Add(new SettingRow("Views", "Each sets the board's type, state, people, filters, grouping and sort") { Tab = _buildTab, Section = "Views" });
        var add = CrewButton("\uE710", "New view", primary: true);
        add.VerticalAlignment = VerticalAlignment.Bottom;
        add.Click += (_, _) => NewView();
        var head = new Grid { ColumnSpacing = 12 };
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        head.Children.Add(SectionTitle("Views", "Each one sets the board's type, state, people, filters and grouping in one click."));
        Grid.SetColumn(add, 1);
        head.Children.Add(add);
        _viewsTitle = head;

        Track(() => System.Text.Json.JsonSerializer.Serialize(ViewsNow()), () =>
        {
            var was = ViewsNow();
            return () => LoadViews(was);
        });
        var card = GroupCard(new StackPanel { Children = { _viewsBuiltIn, _viewsOwn } });
        card.Margin = new Thickness(0, 12, 0, 0);
        return [head, card];
    }

    /// <summary>The views as they'd be saved: Crew's own two, then the user's in the order shown.</summary>
    private List<HomeView> ViewsNow() =>
        _viewsBuiltIn.Children.Concat(_viewsOwn.Items.OfType<UIElement>())
            .Select(e => _viewRows.FirstOrDefault(r => ReferenceEquals(r.Root, e))?.View).OfType<HomeView>().ToList();

    private void LoadViews(IReadOnlyList<HomeView> views)
    {
        _viewRows.Clear();
        _viewsBuiltIn.Children.Clear();
        _viewsOwn.Items.Clear();
        foreach (var v in views) AddViewRow(v);
    }

    private ViewRow AddViewRow(HomeView view, int? at = null)
    {
        var p = Theme.Current;
        var own = !HomeViews.BuiltIn(view);
        var icon = new FontIcon { FontSize = 15, Width = 18, VerticalAlignment = VerticalAlignment.Center };
        var name = new TextBlock { FontSize = 14, FontWeight = FontWeights.SemiBold, Foreground = Theme.B(p.Text1), TextTrimming = TextTrimming.CharacterEllipsis };
        var line = new TextBlock { FontSize = 12.5, Foreground = Theme.B(p.Text2), TextTrimming = TextTrimming.CharacterEllipsis };
        var title = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { name } };
        if (!own) title.Children.Add(Pill("Built in", p.Text3, p.Text2));
        var texts = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center, Children = { title, line } };
        var toggle = IconButton(new FontIcon { Glyph = "\uE70D", FontSize = 11 }, "Edit");
        toggle.Width = toggle.Height = 30;
        var right = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center };
        if (own) right.Children.Add(new FontIcon { Glyph = "\uE76F", FontSize = 14, Foreground = Theme.B(p.Text3), VerticalAlignment = VerticalAlignment.Center }); // the grip
        right.Children.Add(toggle);
        // A grid, not a button: a press on it can start the drag. The arrow is the keyboard's way in.
        var head = new Grid { ColumnSpacing = 14, Padding = new Thickness(18, 10, 12, 10), Background = Theme.B(p.Card2, 0) };
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(texts, 1);
        Grid.SetColumn(right, 2);
        head.Children.Add(icon);
        head.Children.Add(texts);
        head.Children.Add(right);
        var holder = new Border { Visibility = Visibility.Collapsed };
        var root = Divided(new StackPanel { Children = { head, holder } });
        if (view.Id == HomeViews.AllId) root.BorderThickness = new Thickness(0); // the first row has no line above it
        var row = new ViewRow { View = view, Root = root, Icon = icon, Name = name, Line = line, Toggle = toggle, EditorHolder = holder };
        Hover(head, () => head.Background = Theme.B(p.Card2), () => head.Background = Theme.B(p.Card2, 0));
        head.Tapped += (_, _) => ToggleView(row);
        toggle.Tapped += (_, e) => e.Handled = true; // its click does it; not twice
        toggle.Click += (_, _) => ToggleView(row);
        _viewRows.Add(row);
        if (!own) _viewsBuiltIn.Children.Add(root);
        else _viewsOwn.Items.Insert(Math.Min(at ?? _viewsOwn.Items.Count, _viewsOwn.Items.Count), root);
        ShowViewRow(row);
        return row;
    }

    private string? ViewPerson(string accountId) => TeamNow().FirstOrDefault(m => m.AccountId == accountId) is { } m ? PeopleNames.Of(m) : null;

    private void ShowViewRow(ViewRow row)
    {
        row.Icon.Glyph = Glyphs.View(row.View.Icon);
        row.Name.Text = row.View.Name;
        row.Line.Text = HomeViews.Line(row.View, ViewPerson);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(row.Toggle, $"{(row.Open ? "Close" : "Edit")} {row.View.Name}");
    }

    /// <summary>Opens a view's editor under its row (the one open before closes), or closes it.</summary>
    private void ToggleView(ViewRow row)
    {
        var open = !row.Open;
        foreach (var r in _viewRows.Where(r => r.Open || r == row).ToList())
        {
            var on = r == row && open;
            if (on) r.EditorHolder.Child ??= ViewEditor(r);
            r.EditorHolder.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
            ((FontIcon)r.Toggle.Content).Glyph = on ? "\uE70E" : "\uE70D";
            ShowViewRow(r);
        }
        if (!open) return;
        row.FillPickers?.Invoke();
        LoadStatusChoices();
        LoadViewTypes();
        _ = CountViewAsync(row, wait: false);
    }

    /// <summary>The editor changed the view: its row says so, and how many issues it finds is asked again.</summary>
    private void ChangeView(ViewRow row, HomeView view, bool count = true)
    {
        row.View = view;
        ShowViewRow(row);
        if (count) _ = CountViewAsync(row, wait: true);
    }

    private StackPanel ViewEditor(ViewRow row)
    {
        static Grid Field(string label, FrameworkElement control)
        {
            var g = new Grid { ColumnSpacing = 12 };
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(120) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            g.Children.Add(new TextBlock { Text = label, FontSize = 13, Foreground = Theme.B(Theme.Current.Text2), VerticalAlignment = VerticalAlignment.Center });
            control.HorizontalAlignment = HorizontalAlignment.Left;
            control.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(control, 1);
            g.Children.Add(control);
            return g;
        }
        static FrameworkElement Wide(UIElement picker)
        {
            var b = (Button)picker;
            b.MinWidth = 324;
            b.HorizontalContentAlignment = HorizontalAlignment.Left;
            return b;
        }

        var icon = new GridPicker(columns: 5) { IconOnly = true };
        icon.Set(Glyphs.ViewIconChoices(), row.View.Icon);
        icon.Changed += id => ChangeView(row, row.View with { Icon = id }, count: false);
        var name = row.NameBox = new TextBox { Text = row.View.Name, Width = 270, VerticalAlignment = VerticalAlignment.Center };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(name, "View name");
        name.TextChanged += (_, _) =>
        {
            if (name.Text.Trim() is { Length: > 0 } n && n != row.View.Name) ChangeView(row, row.View with { Name = n }, count: false);
        };
        name.LostFocus += (_, _) => { if (name.Text.Trim().Length == 0) name.Text = row.View.Name; }; // a view always has a name

        var types = new GridPicker { Multiple = true, Placeholder = "All types" };
        types.PickedChanged += picked => ChangeView(row, row.View with { Types = [.. picked] });
        var statuses = new GridPicker { Multiple = true, Placeholder = "All states" };
        statuses.PickedChanged += picked => ChangeView(row, row.View with { Statuses = [.. picked] });
        var people = new PeoplePicker { Multiple = true };
        people.PickedChanged += picked => ChangeView(row, row.View with { People = [.. picked] });
        row.FillPickers = () =>
        {
            types.SetMany(BoardFilter.Types([], row.View.Types.Concat(_viewTypes ?? [])).Select(t => (t, t, Glyphs.Type(t))).ToList(), row.View.Types);
            statuses.SetMany(ChoicesWith(row.View.Statuses), row.View.Statuses);
            people.SetMany([("", "Everyone"), (HomeViews.Me, "Assigned to me"), (HomeViews.Unassigned, "Unassigned")], TeamNow(), row.View.People);
        };

        var filters = new ViewFilterChips(add: true);
        filters.Set(row.View.Filters);
        filters.Changed += f => ChangeView(row, row.View with { Filters = f });
        var (group, _) = Segmented(BoardGrouping.All.Select(g => (g.Tag, g.Label)).ToList(), BoardGrouping.Of(row.View.GroupBy),
            tag => ChangeView(row, row.View with { GroupBy = tag }, count: false));
        var sort = new GridPicker();
        sort.Set(BoardSort.All.Select(x => (x.Tag, x.Label, MainWindow.SortGlyph(x.Tag))).ToList(), BoardSort.Of(row.View.Sort));
        sort.Changed += tag => ChangeView(row, row.View with { Sort = tag }, count: false);

        row.Count = new TextBlock { FontSize = 13, Foreground = Theme.B(Theme.Current.Text2), VerticalAlignment = VerticalAlignment.Center };
        row.Counting = Bone(96, 12);
        row.Counting.VerticalAlignment = VerticalAlignment.Center;
        row.Counting.Visibility = Visibility.Collapsed;
        var foot = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 14, Margin = new Thickness(0, 4, 0, 0) };
        if (!HomeViews.BuiltIn(row.View))
        {
            var delete = CrewButton("\uE74D", "Delete");
            delete.Click += (_, _) => DeleteView(row);
            foot.Children.Add(delete);
        }
        foot.Children.Add(row.Count);
        foot.Children.Add(row.Counting);

        var nameRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { icon.Root, name } };
        return new StackPanel
        {
            Spacing = 12,
            Padding = new Thickness(50, 4, 18, 18),
            Children =
            {
                Field("Name", nameRow), Field("Task type", Wide(types.Root)), Field("State", Wide(statuses.Root)), Field("Team members", Wide(people.Root)),
                Field("Filters", filters.Root), Field("Group by", group), Field("Sort by", Wide(sort.Root)), foot,
            },
        };
    }

    /// <summary>A new view with the filters the board has now, open to name it. Also the last tile of Home's views.</summary>
    private void NewView()
    {
        var row = AddViewRow(HomeViews.Now(_host.Settings) with { Name = HomeViews.FreeName(_viewRows.Select(r => r.View.Name)) });
        ToggleView(row);
        BringIntoView(row.Root);
        // Opened with Settings (Home's New view): focused once it's on screen.
        row.Root.DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
        {
            row.NameBox?.Focus(FocusState.Programmatic);
            row.NameBox?.SelectAll();
        });
    }

    private void DeleteView(ViewRow row)
    {
        var at = _viewsOwn.Items.IndexOf(row.Root);
        if (at < 0) return;
        _viewsOwn.Items.RemoveAt(at);
        _viewRows.Remove(row);
        var view = row.View;
        Toast(_viewsOwn, $"{view.Name} deleted.", action: ("Undo", () => { if (_viewRows.All(r => r.View.Id != view.Id)) AddViewRow(view, at); }));
    }

    /// <summary>"12 issues match": asked of Jira a moment after the last change (<paramref name="wait"/>), only for the open view.</summary>
    private async Task CountViewAsync(ViewRow row, bool wait)
    {
        if (row.Count is not { } text || row.Counting is not { } bone) return;
        var run = ++row.CountRun;
        var s = new CrewSettings { ProjectKeys = SplitList(_projects.Text), Team = TeamNow() };
        HomeViews.Show(s, row.View);
        var asks = _host.IsConfigured && s.ProjectKeys.Count > 0 && (s.Team.Count > 0 || s.BoardMineOnly || s.BoardUnassigned);
        text.Text = "";
        bone.Visibility = asks ? Visibility.Visible : Visibility.Collapsed;
        if (!asks) return;
        if (wait) await Task.Delay(700);
        if (run != row.CountRun) return;
        var answer = "";
        try
        {
            var n = await _host.Jira.CountAsync(BoardFilter.Jql(s), CancellationToken.None);
            answer = n == 1 ? "1 issue matches" : $"{n:N0} issues match";
        }
        catch (Exception ex)
        {
            Log.Write("view count: " + ex.Message);
            if (run == row.CountRun) Toast(text, "Couldn't count the view's issues: " + ex.Message, error: true);
        }
        if (run != row.CountRun) return;
        bone.Visibility = Visibility.Collapsed;
        text.Text = answer;
    }

    /// <summary>Reads the projects' issue types once, then offers them in the open editor (its choices kept).</summary>
    private void LoadViewTypes()
    {
        if (_viewTypesAsked || !_host.IsConfigured) return;
        _viewTypesAsked = true;
        _ = Task.Run(async () =>
        {
            try
            {
                var loaded = await _host.BoardTypesAsync(CancellationToken.None);
                App.RunOnUi(() => { _viewTypes = loaded; FillOpenView(); });
            }
            catch (Exception ex)
            {
                _viewTypesAsked = false; // asked again when a view opens
                Log.Write("settings: types for the views: " + ex.Message);
            }
        });
    }

    private void FillOpenView() => _viewRows.FirstOrDefault(r => r.Open)?.FillPickers?.Invoke();
}
