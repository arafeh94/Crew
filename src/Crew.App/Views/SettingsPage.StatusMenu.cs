using Crew.App.Services;
using Crew.Core.Issues;
using Crew.Core.Jira;
using Crew.Core.Settings;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using static Crew.App.Views.SettingsKit;
using static Crew.App.Views.WindowHelpers;

namespace Crew.App.Views;

/// <summary>
/// Settings → Jira → Status menu order (under People &amp; groups): this user's order of the moves in the status menu
/// per "from" status, and "Back to where it was" per status. Saved at once on each change, in this user's settings
/// only (StatusMenuStore), never in Jira, so it's not part of the page's Save. Statuses and moves come from the
/// project's workflow (read by a Jira admin), else from the moves Crew has seen in the status menu.
/// </summary>
public sealed partial class SettingsPage
{
    private string _menuProject = "", _menuStatus = "";
    private readonly Border _menuFrom = new();
    private Action<string>? _menuSelect;
    private string _menuChipKeys = "-";
    private readonly ToggleSwitch _menuBack = new();
    private readonly GridPicker _menuIcon = new(columns: 4);
    private readonly ListView _menuList = ReorderList(6);
    private readonly TextBlock _menuEmpty = Help("");
    private readonly StackPanel _menuLoading = new() { Spacing = 8, Children = { Bone(180, 14), SkeletonLines(3) } };
    private readonly TextBlock _menuDefault = Help("");
    private readonly Grid _menuFooter = new() { ColumnSpacing = 12, Margin = new Thickness(0, 6, 0, 0) };
    private readonly Dictionary<string, MenuRow> _menuRows = new(StringComparer.OrdinalIgnoreCase);
    private bool _menuQuiet;

    /// <summary>One move's row, built once per project, status and move and kept (re-arranged, never redrawn).</summary>
    private sealed record MenuRow(Grid Root, TextBlock Number, Button Up, Button Down, TextBox Section, Transition Move);

    private FrameworkElement StatusMenuSection()
    {
        _buildSection = "Status menu order";
        _rows.Add(new SettingRow("Status menu order", "Order of the status menu's moves, Back to where it was") { Tab = _buildTab, Section = "Status menu order" });

        var resetAll = CrewButton("", "Reset all", text: true);
        resetAll.Click += (_, _) => ResetAllMenus();
        var title = new Grid { ColumnSpacing = 12 };
        title.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        title.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        title.Children.Add(SectionTitle("Status menu order", "Drag to set the order of moves in your status menu, name its sections and pick each status's icon. Only you see it."));
        resetAll.VerticalAlignment = VerticalAlignment.Bottom;
        Grid.SetColumn(resetAll, 1);
        title.Children.Add(resetAll);

        var projects = _host.Settings.ProjectKeys.Select(k => k.Trim().ToUpperInvariant()).Where(k => k.Length > 0).Distinct().ToList();
        _menuProject = projects.FirstOrDefault() ?? "";
        var parts = new List<UIElement> { title };
        if (projects.Count > 1)
        {
            var (seg, _) = Segmented(projects.Select(k => (k, k)).ToList(), _menuProject, k => { _menuStatus = ""; ShowMenuProject(k); _ = ReadWorkflowAsync(k); });
            seg.HorizontalAlignment = HorizontalAlignment.Left;
            seg.Margin = new Thickness(0, 10, 0, 0);
            parts.Add(seg);
        }

        _menuBack.Toggled += (_, _) => { if (!_menuQuiet) SaveMenu(); };
        _menuIcon.Changed += id =>
        {
            var status = _menuStatus;
            try { StatusMenuStore.Change(s => s.SetStatusIcon(status, id.Length == 0 ? null : id)); }
            catch (Exception ex) { Toast(_menuList, "Couldn't save the icon: " + ex.Message, error: true); }
        };
        _menuList.DragItemsCompleted += (_, _) => { Renumber(); SaveMenu(); };

        var reset = CrewButton("", "Reset");
        reset.Click += (_, _) => ResetMenu();
        var dot = new Microsoft.UI.Xaml.Shapes.Ellipse { Width = 6, Height = 6, Fill = Theme.B(Theme.Current.Accent), VerticalAlignment = VerticalAlignment.Center };
        var note = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center, Children = { dot, _menuDefault } };
        _menuFooter.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        _menuFooter.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        _menuFooter.Children.Add(note);
        Grid.SetColumn(reset, 1);
        _menuFooter.Children.Add(reset);

        var fromRow = new StackPanel { Padding = new Thickness(18, 0, 18, 16), Children = { SectionLabel("Moves from"), _menuFrom } };
        var iconRow = SRow("Icon", "Shown for this status everywhere in Crew. Automatic: Crew picks from the name.", _menuIcon.Root).Root;
        var backRow = SRow("Put “Back to where it was” first",
            "Reads the task's history when the menu opens; shown when a move goes back there",
            Switch(_menuBack, "Put Back to where it was first")).Root;
        var list = new StackPanel { Padding = new Thickness(12, 10, 12, 10), Children = { _menuLoading, _menuEmpty, _menuList, _menuFooter } };
        parts.Add(new Border { Margin = new Thickness(0, 12, 0, 0), Child = Group(fromRow, iconRow, backRow, list) });

        ShowMenuProject(_menuProject);
        _ = ReadWorkflowAsync(_menuProject);
        var section = Page([.. parts]);
        return section;
    }

    /// <summary>Reads the workflow (at most once a day; Jira admins only) and shows it when it came in.</summary>
    private async Task ReadWorkflowAsync(string project)
    {
        if (project.Length == 0) return;
        var had = _host.Settings.For(project)?.Workflow;
        _menuLoading.Visibility = had is null && (_host.Settings.For(project)?.Seen.Count ?? 0) == 0 ? Visibility.Visible : Visibility.Collapsed;
        if (_menuLoading.Visibility == Visibility.Visible) { _menuEmpty.Visibility = Visibility.Collapsed; _menuList.Visibility = Visibility.Collapsed; }
        var read = await StatusMenuStore.WorkflowAsync(project, false, CancellationToken.None);
        _menuLoading.Visibility = Visibility.Collapsed;
        if (project == _menuProject && (read != had || _menuList.Items.Count == 0)) ShowMenuProject(project);
    }

    private void ShowMenuProject(string project)
    {
        _menuProject = project;
        var menu = _host.Settings.For(project);
        var statuses = menu?.StatusNames() ?? [];
        if (!statuses.Contains(_menuStatus, StringComparer.OrdinalIgnoreCase)) _menuStatus = statuses.FirstOrDefault() ?? "";
        FillFromChoices();
        ShowMenuStatus(_menuStatus);
    }

    /// <summary>
    /// The "Moves from" chips: every status, an accent dot on those this user changed. Built again only when the
    /// statuses change (another project, the workflow came in); otherwise only repainted.
    /// </summary>
    private void FillFromChoices()
    {
        var statuses = _host.Settings.For(_menuProject)?.StatusNames() ?? [];
        var keys = _menuProject + "\n" + string.Join("\n", statuses);
        if (keys == _menuChipKeys) { _menuSelect?.Invoke(_menuStatus); return; }
        _menuChipKeys = keys;
        var (root, select) = Segmented(statuses.Select(s => (s, s)).ToList(), _menuStatus, ShowMenuStatus, wrap: true,
            marked: s => _host.Settings.For(_menuProject)?.Prefs(s) is { IsDefault: false });
        _menuFrom.Child = root;
        _menuSelect = select;
    }

    private void ShowMenuStatus(string status)
    {
        _menuStatus = status;
        var menu = _host.Settings.For(_menuProject);
        var prefs = menu?.Prefs(status);
        var moves = status.Length > 0 ? menu?.MovesFrom(status) ?? [] : [];
        var ordered = MoveOrder.Apply(MoveOrder.Default(status, moves, menu?.Workflow), prefs?.Order);
        _menuQuiet = true;
        _menuBack.IsOn = prefs?.BackFirst == true;
        _menuQuiet = false;
        _menuBack.IsEnabled = status.Length > 0;
        _menuIcon.Root.Visibility = status.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        if (status.Length > 0)
        {
            var icons = Glyphs.StatusIconChoices();
            var auto = Crew.Core.Board.StatusIcons.For(status, menu?.Workflow?.CategoryOf(status), StatusIconStore.Pick(status));
            _menuIcon.Set([("", "Automatic", icons.First(i => i.Id == auto).Glyph), .. icons.Select(i => (i.Id, i.Label, i.Glyph))],
                _host.Settings.MyStatusIcon(status) ?? "");
        }
        _menuFrom.Visibility = status.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        _menuSelect?.Invoke(status);
        _menuList.Items.Clear();
        foreach (var m in ordered)
        {
            var row = MenuRowFor(status, m);
            row.Section.Text = prefs?.Sections.TryGetValue(m.Id, out var section) == true ? section : "";
            _menuList.Items.Add(row.Root);
        }
        _menuEmpty.Text = status.Length == 0
            ? "Crew lists your statuses after it reads the project's workflow (needs a Jira admin), or once you've opened the status menu on a task."
            : ordered.Count == 0 ? $"Open the status menu on a task in {status} once, and its moves show here." : "";
        _menuEmpty.Visibility = _menuEmpty.Text.Length > 0 && _menuLoading.Visibility != Visibility.Visible ? Visibility.Visible : Visibility.Collapsed;
        _menuList.Visibility = ordered.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        Renumber();
        ShowMenuFooter();
    }

    private MenuRow MenuRowFor(string status, Transition m)
    {
        var key = $"{_menuProject}|{status}|{m.Id}";
        if (_menuRows.TryGetValue(key, out var kept)) return kept;
        var p = Theme.Current;
        var grip = new FontIcon { Glyph = "", FontSize = 14, Foreground = Theme.B(p.Text3), VerticalAlignment = VerticalAlignment.Center };
        var number = new TextBlock { FontSize = 12, FontWeight = FontWeights.SemiBold, Foreground = Theme.B(p.Text3), MinWidth = 14, VerticalAlignment = VerticalAlignment.Center };
        var pill = StatusPill(m.ToStatus);
        var name = new TextBlock { Text = m.Name, FontSize = 12.5, Foreground = Theme.B(p.Text3), VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
        Button Arrow(string glyph, string label)
        {
            var b = IconButton(new FontIcon { Glyph = glyph, FontSize = 12 }, label);
            b.Width = b.Height = 30;
            b.CornerRadius = new CornerRadius(6);
            return b;
        }
        var section = new TextBox
        {
            PlaceholderText = "Section",
            Width = 130,
            FontSize = 12,
            MinHeight = 0,
            Padding = new Thickness(8, 4, 8, 4),
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 8, 0),
        };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(section, $"Section for {m.ToStatus}");
        var up = Arrow("", $"Move {m.ToStatus} up");
        var down = Arrow("", $"Move {m.ToStatus} down");
        var left = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12, VerticalAlignment = VerticalAlignment.Center, Children = { grip, number, pill, name } };
        var arrows = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 2, VerticalAlignment = VerticalAlignment.Center, Children = { section, up, down } };
        var root = new Grid
        {
            Background = Theme.B(p.Card2),
            BorderBrush = Theme.B(p.Border),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(12, 4, 6, 4),
        };
        root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        root.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        root.Children.Add(left);
        Grid.SetColumn(arrows, 1);
        root.Children.Add(arrows);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(root, $"{m.ToStatus}, {m.Name}");
        var row = new MenuRow(root, number, up, down, section, m);
        up.Click += (_, _) => MoveMenuRow(row, -1);
        down.Click += (_, _) => MoveMenuRow(row, 1);
        // A section is saved when the box is left or Enter is pressed, and only when it changed.
        void SaveSection()
        {
            var had = _host.Settings.For(_menuProject)?.Prefs(_menuStatus)?.Sections.GetValueOrDefault(m.Id) ?? "";
            if (section.Text.Trim() != had) SaveMenu();
        }
        section.LostFocus += (_, _) => SaveSection();
        section.KeyDown += (_, e) => { if (e.Key == Windows.System.VirtualKey.Enter) { SaveSection(); e.Handled = true; } };
        return _menuRows[key] = row;
    }

    private IEnumerable<MenuRow> ShownRows() =>
        _menuList.Items.OfType<Grid>().Select(g => _menuRows.Values.First(r => r.Root == g));

    private void MoveMenuRow(MenuRow row, int by)
    {
        var at = _menuList.Items.IndexOf(row.Root);
        var to = at + by;
        if (at < 0 || to < 0 || to >= _menuList.Items.Count) return;
        _menuList.Items.RemoveAt(at);
        _menuList.Items.Insert(to, row.Root);
        Renumber();
        SaveMenu();
        // Keep the keyboard on the row that moved: the same arrow while it can go further, else the other.
        var next = by < 0 ? (row.Up.IsEnabled ? row.Up : row.Down) : (row.Down.IsEnabled ? row.Down : row.Up);
        next.Focus(FocusState.Keyboard);
    }

    /// <summary>Numbers the rows and dims ↑ on the first and ↓ on the last, in place.</summary>
    private void Renumber()
    {
        var rows = ShownRows().ToList();
        for (var i = 0; i < rows.Count; i++)
        {
            rows[i].Number.Text = (i + 1).ToString();
            rows[i].Up.IsEnabled = i > 0;
            rows[i].Down.IsEnabled = i < rows.Count - 1;
        }
    }

    private IReadOnlyList<Transition> DefaultOrder()
    {
        var menu = _host.Settings.For(_menuProject);
        return MoveOrder.Default(_menuStatus, menu?.MovesFrom(_menuStatus) ?? [], menu?.Workflow);
    }

    /// <summary>Saves the shown order and switch for the status (the default order is saved as no order).</summary>
    private void SaveMenu()
    {
        if (_menuProject.Length == 0 || _menuStatus.Length == 0) return;
        var ids = ShownRows().Select(r => r.Move.Id).ToList();
        var prefs = new StatusMenuPrefs
        {
            Order = ids.SequenceEqual(DefaultOrder().Select(m => m.Id)) ? [] : ids,
            BackFirst = _menuBack.IsOn,
            Sections = ShownRows().Where(r => r.Section.Text.Trim().Length > 0).ToDictionary(r => r.Move.Id, r => r.Section.Text.Trim()),
        };
        var (project, status) = (_menuProject, _menuStatus);
        try { StatusMenuStore.Change(s => s.SetPrefs(project, status, prefs)); }
        catch (Exception ex)
        {
            Log.Write($"status menu: save failed: {ex.Message}");
            Toast(_menuList, "Couldn't save the menu order: " + ex.Message, error: true);
            return;
        }
        FillFromChoices();
        ShowMenuFooter();
    }

    /// <summary>The footer, only when this status's order is the user's own: the default order and Reset.</summary>
    private void ShowMenuFooter()
    {
        var prefs = _host.Settings.For(_menuProject)?.Prefs(_menuStatus);
        var order = prefs is { Order.Count: > 0 };
        _menuFooter.Visibility = order || prefs is { Sections.Count: > 0 } ? Visibility.Visible : Visibility.Collapsed;
        _menuDefault.Text = order ? "Changed by you. Default: " + string.Join(", ", DefaultOrder().Select(m => m.ToStatus)) : "Sections set by you.";
    }

    /// <summary>This status back to the default order, with no sections ("Back to" stays as it is).</summary>
    private void ResetMenu()
    {
        var defaults = DefaultOrder();
        _menuList.Items.Clear();
        foreach (var m in defaults)
        {
            var row = MenuRowFor(_menuStatus, m);
            row.Section.Text = "";
            _menuList.Items.Add(row.Root);
        }
        Renumber();
        SaveMenu();
        Toast(_menuList, $"{_menuStatus}: back to the default order, no sections.");
    }

    /// <summary>Every status of the project back to the default (order and "Back to"), with Undo.</summary>
    private void ResetAllMenus()
    {
        var menu = _host.Settings.For(_menuProject);
        if (menu is null || menu.Statuses.Count == 0) { Toast(_menuList, "Your status menu already uses the default order."); return; }
        var project = _menuProject;
        var was = menu.Statuses.ToDictionary(p => p.Key, p => p.Value);
        void Set(Dictionary<string, StatusMenuPrefs> to)
        {
            try { StatusMenuStore.Change(s => s.Make(project).Statuses = to); }
            catch (Exception ex) { Toast(_menuList, "Couldn't save the menu order: " + ex.Message, error: true); return; }
            if (project == _menuProject) ShowMenuProject(project);
        }
        Set([]);
        Toast(_menuList, "Every status menu is back to the default.", action: ("Undo", () => Set(was)));
    }
}
