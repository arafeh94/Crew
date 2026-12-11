using Crew.App.Services;
using Crew.Core.Board;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using static Crew.App.Views.WindowHelpers;

namespace Crew.App.Views;

/// <summary>
/// A view's other filters (priority, due date, epic, last update) as chips: a click on one changes it, its × drops it.
/// Under Home's toolbar for the view on screen, and in Settings → Jira → Views, where + Filter adds one. Each kind has
/// one chip, built once and kept: hidden while its filter isn't set.
/// </summary>
internal sealed class ViewFilterChips
{
    private sealed record Chip(Border Root, TextBlock Label, Button Edit, Button Drop);

    private readonly AppHost _host = AppHost.Instance;
    private readonly PullRequestsPage.WrapRow _row = new() { Spacing = 8, LineSpacing = 8 };
    private readonly Dictionary<string, Chip> _chips = [];
    private readonly Button? _add;
    private readonly GridPicker _priority = new() { Multiple = true, Header = "Priority" };
    private readonly GridPicker _due = new() { Placeholder = "", Header = "Due date" };
    private readonly GridPicker _updated = new() { Placeholder = "", Header = "Last update" };
    private readonly SearchPicker _epics = new(Glyphs.Type("Epic"), "Search epics") { Command = true, Placeholder = "" };
    private IReadOnlyList<ViewEpic> _epicList = [];

    public FrameworkElement Root => _row;

    /// <summary>The filters shown.</summary>
    public ViewFilters Value { get; private set; } = new();

    /// <summary>The user added, changed or dropped a filter.</summary>
    public event Action<ViewFilters>? Changed;

    /// <param name="add">A + Filter button after the chips, offering the kinds that aren't set.</param>
    public ViewFilterChips(bool add = false)
    {
        foreach (var (kind, _) in ViewFilters.Kinds)
        {
            var chip = _chips[kind] = NewChip(kind);
            _row.Children.Add(chip.Root);
        }
        if (add)
        {
            _add = new Button
            {
                Content = RulesEditor.ChipContent("\uE710", "Filter", menu: false),
                Padding = new Thickness(10, 4, 10, 5),
                MinHeight = 0,
                CornerRadius = new CornerRadius(6),
            };
            Style(_add, ButtonKind.Outlined);
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(_add, "Add filter");
            var menu = new MenuFlyout();
            menu.Opening += (_, _) =>
            {
                menu.Items.Clear();
                var set = Value.Set().Select(f => f.Kind).ToHashSet();
                foreach (var (kind, label) in ViewFilters.Kinds)
                {
                    var item = new MenuFlyoutItem { Text = label, Icon = new FontIcon { Glyph = Glyph(kind) }, IsEnabled = !set.Contains(kind) };
                    // Once the menu has closed: a flyout opened while another closes can close with it.
                    item.Click += (_, _) => _add.DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () => Edit(kind, _add));
                    menu.Items.Add(item);
                }
            };
            _add.Flyout = menu;
            _row.Children.Add(_add);
        }

        _priority.PickedChanged += picked => Put(Value with { Priorities = [.. picked] });
        _due.Changed += tag => Put(Value with { Due = tag });
        _updated.Changed += tag => Put(Value with { Updated = tag });
        _epics.Changed += key =>
        {
            if (Value.Epics.Any(e => e.Key == key)) Put(Value with { Epics = Value.Epics.Where(e => e.Key != key).ToList() });
            else if (_epicList.FirstOrDefault(e => e.Key == key) is { } epic) Put(Value with { Epics = [.. Value.Epics, epic] });
        };
        Set(Value);
    }

    /// <summary>Shows <paramref name="filters"/> (no <see cref="Changed"/>).</summary>
    public void Set(ViewFilters filters)
    {
        Value = filters;
        var set = filters.Set().ToDictionary(f => f.Kind, f => f.Text);
        foreach (var (kind, chip) in _chips)
        {
            chip.Root.Visibility = set.ContainsKey(kind) ? Visibility.Visible : Visibility.Collapsed;
            if (!set.TryGetValue(kind, out var text) || chip.Label.Text == text) continue;
            chip.Label.Text = text;
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(chip.Edit, text);
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(chip.Drop, "Remove " + text);
        }
        _row.Visibility = _add is not null || set.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void Put(ViewFilters filters)
    {
        Set(filters);
        Changed?.Invoke(filters);
    }

    private static string Glyph(string kind) => kind switch
    {
        ViewFilters.PriorityKind => "\uE7C1", // flag
        ViewFilters.DueKind => "\uE787",      // calendar
        ViewFilters.EpicKind => Glyphs.Type("Epic"),
        _ => "\uE81C",                        // history
    };

    private Chip NewChip(string kind)
    {
        var p = Theme.Current;
        var label = new TextBlock { FontSize = 12.5, MaxWidth = 360, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
        Button Part(UIElement content, Thickness padding)
        {
            var b = new Button { Content = content, Padding = padding, MinHeight = 0, MinWidth = 0, CornerRadius = new CornerRadius(6), BorderThickness = new Thickness(0) };
            Paint(b, Theme.B(p.Info, 0), Theme.B(p.Info, 0x30), Theme.B(p.Info, 0x45), Theme.B(p.InfoText), Theme.B(p.InfoText), Theme.B(p.Info, 0), Theme.B(p.Info, 0));
            return b;
        }
        var edit = Part(new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 7,
            Children = { new FontIcon { Glyph = Glyph(kind), FontSize = 12, VerticalAlignment = VerticalAlignment.Center }, label },
        }, new Thickness(10, 4, 5, 5));
        var drop = Part(new FontIcon { Glyph = "\uE711", FontSize = 9 }, new Thickness(7, 6, 9, 7));
        drop.VerticalAlignment = VerticalAlignment.Stretch;
        var root = new Border
        {
            Background = Theme.Soft(p.Info),
            CornerRadius = new CornerRadius(6),
            VerticalAlignment = VerticalAlignment.Center,
            Child = new StackPanel { Orientation = Orientation.Horizontal, Children = { edit, drop } },
        };
        edit.Click += (_, _) => Edit(kind, edit);
        drop.Click += (_, _) => Put(Value.Without(kind));
        return new Chip(root, label, edit, drop);
    }

    /// <summary>Opens the choices of one kind at <paramref name="anchor"/>.</summary>
    private async void Edit(string kind, FrameworkElement anchor)
    {
        try
        {
            switch (kind)
            {
                case ViewFilters.PriorityKind:
                    var names = (await _host.PrioritiesAsync(CancellationToken.None)).ToList();
                    names.AddRange(Value.Priorities.Where(x => !names.Contains(x, StringComparer.OrdinalIgnoreCase)).ToList()); // renamed in Jira: still there to drop
                    _priority.SetMany(names.Select(n => (n, n, IssuePage.PriorityGlyph(n))).ToList(), Value.Priorities);
                    _priority.OpenAt(anchor);
                    break;
                case ViewFilters.DueKind:
                    _due.Set(ViewFilters.DueChoices.Select(c => (c.Tag, c.Label, c.Tag switch
                    {
                        ViewFilters.Overdue => "\uE7BA", // warning
                        ViewFilters.NoDue => "\uE711",   // x
                        _ => "\uE787",                   // calendar
                    })).ToList(), Value.Due ?? "");
                    _due.OpenAt(anchor);
                    break;
                case ViewFilters.UpdatedKind:
                    _updated.Set(ViewFilters.UpdatedChoices.Select(c => (c.Tag, c.Label, c.Tag[0] == '-' ? "\uE823" : "\uE81C")).ToList(), Value.Updated ?? "");
                    _updated.OpenAt(anchor);
                    break;
                case ViewFilters.EpicKind:
                    var open = (await _host.OpenIssues.ListAsync())
                        .Where(i => string.Equals(i.Type, "Epic", StringComparison.OrdinalIgnoreCase)).Select(i => new ViewEpic(i.Key, i.Summary));
                    // The chosen ones first, a closed one too, so each can be taken off again.
                    _epicList = Value.Epics.Concat(open).DistinctBy(e => e.Key).ToList();
                    var chosen = Value.Epics.Select(e => e.Key).ToHashSet();
                    _epics.Set(_epicList.Select(e => new SearchPicker.Choice(e.Key, e.Name, Note: e.Key,
                        Icon: () => new FontIcon { Glyph = chosen.Contains(e.Key) ? "\uE73E" : Glyphs.Type("Epic"), FontSize = 13 })).ToList(), "");
                    _epics.OpenAt(anchor);
                    break;
            }
        }
        catch (Exception ex)
        {
            Log.Write($"view filter {kind}: {ex.Message}");
            Toast(anchor, "Couldn't read the choices from Jira: " + ex.Message, error: true);
        }
    }
}
