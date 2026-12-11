using Crew.App.Services;
using Crew.Core.Board;
using Crew.Core.Settings;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Documents;
using static Crew.App.Views.WindowHelpers;

namespace Crew.App.Views;

/// <summary>
/// Settings → Jira → Status filters: one row per filter (its name and the statuses it shows, picked from the projects'
/// real ones), like the Notification rules. Add opens the shared AI box: describe a filter for the AI to write it, or
/// write it yourself as "Name: Status, Status". The board's status filter has a + tile that opens Settings here.
/// Nothing is saved until Save.
/// </summary>
public sealed partial class SettingsPage
{
    private readonly StackPanel _filterRows = new() { Spacing = 8 };
    private readonly List<(TextBox Name, GridPicker Statuses, UIElement Row, Button Chip)> _filters = [];
    private FrameworkElement _filtersBlock = null!;
    private FrameworkElement? _filterAi;
    private TextBox? _filterDescribe;

    /// <summary>The projects' statuses as picker tiles (workflow order), once loaded; until then a row offers its own.</summary>
    private IReadOnlyList<(string Tag, string Label, string Glyph)> _statusChoices = [];
    private bool _statusesAsked;
    private Button? _filterAdd; // the row's last chip

    /// <summary>The filters as chips (a click opens that filter to change it), the box Add filter opens, and the open ones.</summary>
    private FrameworkElement StatusFiltersBlock()
    {
        var (ai, describe) = AiBox("Describe a filter, e.g. everything being tested, or write it: Review & QA: In Review, In QA",
            "Write filter", "AI couldn't write the filter: ", WriteFiltersAsync);
        ai.Visibility = Visibility.Collapsed; // Add filter opens it
        _filterAi = ai;
        _filterDescribe = describe;
        LoadStatusChoices();
        // Add filter: the last chip of the row, in the chips' look.
        _filterAdd = new Button
        {
            Content = RulesEditor.ChipContent("\uE710", "Add filter", menu: false),
            Padding = new Thickness(10, 4, 10, 5),
            MinHeight = 0,
            CornerRadius = new CornerRadius(4),
        };
        Style(_filterAdd, ButtonKind.Outlined);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(_filterAdd, "Add filter");
        _filterAdd.Click += (_, _) => OpenFilterBox();
        _filterChips.Children.Add(_filterAdd);
        _filterChips.Margin = new Thickness(0, 8, 0, 0);
        return _filtersBlock = new StackPanel { Spacing = 10, Children = { _filterChips, ai, _filterRows } };
    }

    /// <summary>Shows the box for a new filter and puts the cursor in it.</summary>
    private void OpenFilterBox()
    {
        if (_filterAi is null || _filterDescribe is not { } box) return;
        _filterAi.Visibility = Visibility.Visible;
        // Opened with Settings (the board's + tile): focused once it's on screen.
        box.DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () => box.Focus(FocusState.Programmatic));
    }

    /// <summary>
    /// The box's lightning button: lines in the exact form with real statuses are taken as written; anything else goes
    /// to the AI. A filter whose name is already a row changes that row; the others are added.
    /// </summary>
    private async Task<(string? Done, string? Error)> WriteFiltersAsync(string text)
    {
        var known = _statusChoices.Select(c => c.Tag).ToList();
        string? Real(string s) => known.FirstOrDefault(k => k.Equals(s, StringComparison.OrdinalIgnoreCase));
        var own = BoardFilter.ParseCustom(text);
        List<StatusFilter>? filters;
        if (own.Count > 0 && known.Count > 0 && own.All(f => f.Statuses.All(s => Real(s) is not null)))
            filters = own.Select(f => f with { Statuses = f.Statuses.Select(s => Real(s)!).ToList() }).ToList();
        else
        {
            var (written, error) = await _host.WriteStatusFiltersAsync(text, CancellationToken.None);
            if (written is null) return (null, error);
            filters = written;
        }
        int added = 0, changed = 0;
        foreach (var f in filters)
        {
            var row = _filters.FirstOrDefault(x => x.Name.Text.Trim().Equals(f.Name, StringComparison.OrdinalIgnoreCase));
            if (row.Statuses is { } picker)
            {
                picker.SetMany(ChoicesWith(f.Statuses), f.Statuses);
                changed++;
            }
            else
            {
                AddFilterRow(f, open: true);
                added++;
            }
        }
        if (_filterAi is not null) _filterAi.Visibility = Visibility.Collapsed;
        var parts = new List<string>();
        if (added > 0) parts.Add($"{added} filter{(added == 1 ? "" : "s")} added");
        if (changed > 0) parts.Add($"{changed} changed");
        return (parts.Count == 0 ? "No filter written." : string.Join(", ", parts) + ". Check, then Save.", null);
    }

    /// <summary>
    /// One filter: a chip ("Name · statuses") and, under the chips, its editor (name, the statuses it shows as a tile
    /// grid, and remove), shown while the chip is open.
    /// </summary>
    private void AddFilterRow(StatusFilter? f, bool open = false)
    {
        var p = Theme.Current;
        var name = new TextBox { Text = f?.Name ?? "", PlaceholderText = "Review & QA" };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(name, "Filter name");
        var statuses = new GridPicker { Multiple = true, Placeholder = "Pick statuses" };
        statuses.SetMany(ChoicesWith(f?.Statuses ?? []), f?.Statuses ?? []);
        var button = (FrameworkElement)statuses.Root;
        button.HorizontalAlignment = HorizontalAlignment.Stretch;
        var remove = IconButton("\uE74D", "Remove filter");
        var row = FilterGrid(name, button, remove);
        row.Visibility = open ? Visibility.Visible : Visibility.Collapsed;

        var title = new Run { FontWeight = Microsoft.UI.Text.FontWeights.SemiBold };
        var which = new Run { Foreground = Theme.B(p.Text2) };
        var label = new TextBlock { FontSize = 13, MaxWidth = 360, TextTrimming = TextTrimming.CharacterEllipsis };
        label.Inlines.Add(title);
        label.Inlines.Add(which);
        var chip = new Button { Content = label, Padding = new Thickness(10, 4, 10, 5), MinHeight = 0, CornerRadius = new CornerRadius(4) };
        Style(chip, ButtonKind.Outlined);
        void Show()
        {
            title.Text = name.Text.Trim().Length > 0 ? name.Text.Trim() : "New filter";
            which.Text = statuses.Picked.Count > 0 ? "  ·  " + string.Join(", ", statuses.Picked) : "";
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(chip, title.Text + which.Text);
            chip.BorderBrush = row.Visibility == Visibility.Visible ? Theme.B(p.Accent) : Theme.B(p.Border);
        }
        name.TextChanged += (_, _) => Show();
        statuses.PickedChanged += _ => Show();
        chip.Click += (_, _) =>
        {
            row.Visibility = row.Visibility == Visibility.Visible ? Visibility.Collapsed : Visibility.Visible;
            Show();
            if (row.Visibility == Visibility.Visible) name.Focus(FocusState.Programmatic);
        };
        Show();
        var entry = (name, statuses, (UIElement)row, chip);
        _filters.Add(entry);
        _filterRows.Children.Add(row);
        _filterChips.Children.Insert(_filterAdd is { } add && _filterChips.Children.IndexOf(add) is >= 0 and var at ? at : _filterChips.Children.Count, chip);
        remove.Click += (_, _) =>
        {
            _filters.Remove(entry);
            _filterRows.Children.Remove(row);
            _filterChips.Children.Remove(chip);
        };
    }

    private void ClearFilters()
    {
        _filters.Clear();
        _filterRows.Children.Clear();
        _filterChips.Children.Clear();
        if (_filterAdd is not null) _filterChips.Children.Add(_filterAdd); // Add filter stays, last
    }

    /// <summary>The projects' statuses, plus any of <paramref name="picked"/> they don't have (so they stay chosen).</summary>
    private List<(string Tag, string Label, string Glyph)> ChoicesWith(IEnumerable<string> picked)
    {
        var list = _statusChoices.ToList();
        foreach (var s in picked)
            if (!list.Any(c => c.Tag.Equals(s, StringComparison.OrdinalIgnoreCase))) list.Add((s, s, Glyphs.Status(s)));
        return list;
    }

    /// <summary>Reads the projects' statuses once; each row's picker then offers them all (its choices kept).</summary>
    private void LoadStatusChoices()
    {
        if (_statusesAsked || !_host.IsConfigured) return;
        _statusesAsked = true;
        _ = Task.Run(async () =>
        {
            try
            {
                var loaded = BoardFilter.Ordered(await _host.StatusesAsync(CancellationToken.None));
                App.RunOnUi(() =>
                {
                    _statusChoices = loaded.Select(x => (x.Name, x.Name, Glyphs.Status(x.Name, x.Category))).ToList();
                    foreach (var (_, picker, _, _) in _filters)
                    {
                        var picked = picker.Picked.ToList();
                        picker.SetMany(ChoicesWith(picked), picked);
                    }
                    FillOpenView();
                });
            }
            catch (Exception ex) { Log.Write($"settings: statuses for the filters: {ex.Message}"); }
        });
    }

    /// <summary>The filters as saved: rows with a name and at least one status, once per name.</summary>
    private List<StatusFilter> FiltersNow() =>
        _filters.Select(x => new StatusFilter(x.Name.Text.Trim(), x.Statuses.Picked.ToList()))
            .Where(f => f.Name.Length > 0 && f.Statuses.Count > 0)
            .DistinctBy(f => f.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();

    private static Grid FilterGrid(params FrameworkElement[] cells)
    {
        var row = new Grid { ColumnSpacing = 12 };
        foreach (var w in new[] { new GridLength(240), new GridLength(1, GridUnitType.Star), new GridLength(40) })
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = w });
        for (var i = 0; i < cells.Length; i++)
        {
            cells[i].VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(cells[i], i);
            row.Children.Add(cells[i]);
        }
        return row;
    }

    /// <summary>A part of a section under its own heading (Jira → Team, Jira → Status filters).</summary>
    private static StackPanel SubSection(string title, params UIElement[] children)
    {
        var p = new StackPanel { Spacing = 12, Margin = new Thickness(0, 12, 0, 0) };
        p.Children.Add(Text(title, "BodyStrongTextBlockStyle"));
        foreach (var c in children) p.Children.Add(c);
        return p;
    }
}
