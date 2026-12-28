using Crew.App.Services;
using Crew.Core.Sql;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using static Crew.App.Views.WindowHelpers;

namespace Crew.App.Views;

/// <summary>
/// The row over a SQL result's grid that filters it: a search box (every column), a chip per filtered column (a click
/// changes it, its × drops it), Clear, and how many rows show. A column's own filter opens from the funnel in its
/// header (<see cref="Open"/>): a condition, or values ticked from the ones the rows have.
/// </summary>
internal sealed class SqlFilterBar
{
    private sealed record Chip(Border Root, TextBlock Label, Button Edit, Button Drop);

    /// <summary>The most values listed in a column's filter (typing narrows them).</summary>
    private const int MaxValues = 100;

    private readonly IReadOnlyList<SqlColumn> _columns;
    private readonly Func<IEnumerable<string?[]>> _rows;
    private readonly TextBox _search = new() { PlaceholderText = "Filter rows", Width = 240 };
    private readonly PullRequestsPage.WrapRow _chipRow = new() { Spacing = 8, LineSpacing = 6 };
    private readonly Dictionary<int, Chip> _chips = [];
    private readonly Button _clear = CrewButton("\uE894", "Clear", text: true);
    private readonly TextBlock _count = new() { FontSize = 12.5, VerticalAlignment = VerticalAlignment.Center };
    private readonly DispatcherTimer _typing = new() { Interval = TimeSpan.FromMilliseconds(150) };

    public Grid Root { get; } = new() { ColumnSpacing = 10, Padding = new Thickness(8, 6, 12, 6) };

    public SqlRowFilter Filter { get; }

    /// <summary>The filter changed: the grid shows other rows.</summary>
    public event Action? Changed;

    /// <param name="rows">The rows a column's values are listed from.</param>
    public SqlFilterBar(IReadOnlyList<SqlColumn> columns, Func<IEnumerable<string?[]>> rows, SqlRowFilter? filter)
    {
        (_columns, _rows, Filter) = (columns, rows, filter ?? new SqlRowFilter());
        _count.Foreground = Theme.B(Theme.Current.Text2);
        AutomationProperties.SetName(_search, "Filter rows");
        var field = SearchField(_search);
        field.VerticalAlignment = VerticalAlignment.Center;
        _chipRow.VerticalAlignment = VerticalAlignment.Center;
        _clear.VerticalAlignment = VerticalAlignment.Center;
        foreach (var w in new[] { GridLength.Auto, new GridLength(1, GridUnitType.Star), GridLength.Auto }) Root.ColumnDefinitions.Add(new ColumnDefinition { Width = w });
        Grid.SetColumn(_chipRow, 1);
        Grid.SetColumn(_count, 2);
        Root.Children.Add(field);
        Root.Children.Add(_chipRow);
        Root.Children.Add(_count);
        _chipRow.Children.Add(_clear);

        _search.Text = Filter.Search;
        _search.TextChanged += (_, _) =>
        {
            _typing.Stop();
            _typing.Start();
        };
        _typing.Tick += (_, _) =>
        {
            _typing.Stop();
            if (Filter.Search == _search.Text.Trim()) return;
            Filter.Search = _search.Text.Trim();
            Raise();
        };
        _clear.Click += (_, _) => Clear();
        ShowChips();
    }

    public void Clear()
    {
        _typing.Stop();
        Filter.Search = "";
        Filter.Columns.Clear();
        _search.Text = "";
        Raise();
    }

    public void Focus() => _search.Focus(FocusState.Programmatic);

    /// <summary>"8 of 500 rows", or "500 rows" with no filter.</summary>
    public void ShowCount(string text) => _count.Text = text;

    private void Raise()
    {
        ShowChips();
        Changed?.Invoke();
    }

    private void Put(int column, SqlColumnFilter? filter)
    {
        if (filter is null or { Empty: true }) Filter.Columns.Remove(column);
        else Filter.Columns[column] = filter;
        Raise();
    }

    /// <summary>The chips as the filter is: a kept column's changes its words, a new one gets its own, a dropped one's goes.</summary>
    private void ShowChips()
    {
        foreach (var (c, chip) in _chips.Where(x => !Filter.Columns.ContainsKey(x.Key)).ToList())
        {
            _chipRow.Children.Remove(chip.Root);
            _chips.Remove(c);
        }
        foreach (var (c, f) in Filter.Columns)
        {
            if (!_chips.TryGetValue(c, out var chip))
            {
                _chips[c] = chip = NewChip(c);
                _chipRow.Children.Insert(_chipRow.Children.Count - 1, chip.Root); // Clear stays last
            }
            var how = f.Describe(_columns[c].Kind);
            chip.Label.Text = how;
            AutomationProperties.SetName(chip.Edit, $"{_columns[c].Name} {how}");
            AutomationProperties.SetName(chip.Drop, $"Remove {_columns[c].Name} filter");
        }
        _clear.Visibility = Filter.On ? Visibility.Visible : Visibility.Collapsed;
    }

    private Chip NewChip(int column)
    {
        var p = Theme.Current;
        var label = new TextBlock { FontSize = 12.5, MaxWidth = 260, TextTrimming = TextTrimming.CharacterEllipsis, Foreground = Theme.B(p.Text1), VerticalAlignment = VerticalAlignment.Center };
        Button Part(UIElement content, Thickness padding)
        {
            var b = new Button { Content = content, Padding = padding, MinHeight = 0, MinWidth = 0, CornerRadius = new CornerRadius(13), BorderThickness = new Thickness(0), VerticalAlignment = VerticalAlignment.Stretch };
            Paint(b, Theme.B(p.Accent, 0), Theme.B(p.Accent, 0x30), Theme.B(p.Accent, 0x45), Theme.B(p.AccentText), Theme.B(p.AccentText), Theme.B(p.Accent, 0), Theme.B(p.Accent, 0));
            return b;
        }
        var edit = Part(new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 5,
            Children =
            {
                new TextBlock { Text = _columns[column].Name, FontSize = 12.5, FontWeight = FontWeights.SemiBold, MaxWidth = 200, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center },
                label,
            },
        }, new Thickness(12, 4, 5, 5));
        var drop = Part(new FontIcon { Glyph = "\uE711", FontSize = 9 }, new Thickness(7, 6, 10, 7));
        var root = new Border
        {
            Background = Theme.Soft(p.Accent),
            CornerRadius = new CornerRadius(13),
            VerticalAlignment = VerticalAlignment.Center,
            Child = new StackPanel { Orientation = Orientation.Horizontal, Children = { edit, drop } },
        };
        edit.Click += (_, _) => Open(column, edit);
        drop.Click += (_, _) => Put(column, null);
        return new Chip(root, label, edit, drop);
    }

    /// <summary>A column's filter, at its funnel or its chip: Apply (or Enter) sets it, Clear drops it.</summary>
    public void Open(int column, FrameworkElement anchor)
    {
        var p = Theme.Current;
        var (col, now) = (_columns[column], Filter.Columns.GetValueOrDefault(column));
        var ops = SqlColumnFilter.Offered(col.Kind);
        var ticked = new HashSet<string>(StringComparer.Ordinal);
        var nullTicked = false;
        foreach (var v in now?.Values ?? []) { if (v is null) nullTicked = true; else ticked.Add(v); }
        var rows = _rows().ToList();

        var title = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            Children =
            {
                new TextBlock { Text = col.Name, FontSize = 13, FontWeight = FontWeights.SemiBold, Foreground = Theme.B(p.Text1), MaxWidth = 200, TextTrimming = TextTrimming.CharacterEllipsis },
                new TextBlock { Text = col.Type, FontSize = 11.5, Foreground = Theme.B(p.Text3), VerticalAlignment = VerticalAlignment.Center },
            },
        };
        var op = new ComboBox { Width = 132, ItemsSource = ops.Select(o => SqlColumnFilter.Name(o, col.Kind)).ToList(), SelectedIndex = Math.Max(0, now is null ? 0 : ops.ToList().IndexOf(now.Op)) };
        AutomationProperties.SetName(op, "Condition");
        var text = new TextBox { Text = now?.Text ?? "", PlaceholderText = "Value" };
        AutomationProperties.SetName(text, "Value");
        Grid.SetColumn(text, 1);
        var condition = new Grid { ColumnSpacing = 8, Children = { op, text } };
        condition.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        condition.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var list = new StackPanel();
        void Fill()
        {
            list.Children.Clear();
            var part = SqlColumnFilter.TakesText(ops[op.SelectedIndex]) && ops[op.SelectedIndex] != SqlFilterOp.NotContains ? text.Text.Trim() : "";
            foreach (var (value, count) in SqlRowFilter.Values(rows, column, part, MaxValues))
            {
                var shown = value is null ? "NULL" : value.Length == 0 ? "empty" : value.Length > 200 ? value[..200] : value;
                var name = new TextBlock
                {
                    Text = shown.ReplaceLineEndings(" "),
                    FontFamily = SettingsKit.Mono,
                    FontSize = 12.5,
                    FontStyle = string.IsNullOrEmpty(value) ? Windows.UI.Text.FontStyle.Italic : Windows.UI.Text.FontStyle.Normal,
                    Foreground = Theme.B(string.IsNullOrEmpty(value) ? p.Text3 : p.Text1),
                    TextTrimming = TextTrimming.CharacterEllipsis,
                };
                var n = new TextBlock { Text = count.ToString(System.Globalization.CultureInfo.InvariantCulture), FontSize = 11.5, Foreground = Theme.B(p.Text2), VerticalAlignment = VerticalAlignment.Center };
                Grid.SetColumn(n, 1);
                var line = new Grid { Width = 246, ColumnSpacing = 8, Children = { name, n } };
                line.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                line.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                var tick = new CheckBox { Content = line, MinWidth = 0, MinHeight = 28, Padding = new Thickness(8, 4, 0, 4), IsChecked = value is null ? nullTicked : ticked.Contains(value) };
                AutomationProperties.SetName(tick, $"{shown}, {count}");
                tick.Click += (_, _) =>
                {
                    var on = tick.IsChecked == true;
                    if (value is null) nullTicked = on;
                    else if (on) ticked.Add(value);
                    else ticked.Remove(value);
                };
                list.Children.Add(tick);
            }
            if (list.Children.Count == 0) list.Children.Add(new TextBlock { Text = "No values match", FontSize = 12.5, Foreground = Theme.B(p.Text2), Margin = new Thickness(0, 4, 0, 4) });
        }
        void ShowText() => text.Visibility = SqlColumnFilter.TakesText(ops[op.SelectedIndex]) ? Visibility.Visible : Visibility.Collapsed;

        var heads = new Grid
        {
            Children =
            {
                new TextBlock { Text = "Values", FontSize = 11.5, FontWeight = FontWeights.SemiBold, Foreground = Theme.B(p.Text2) },
                new TextBlock { Text = "Rows", FontSize = 11.5, FontWeight = FontWeights.SemiBold, Foreground = Theme.B(p.Text2), HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 0, 14, 0) },
            },
        };
        var clear = CrewButton("\uE894", "Clear");
        var apply = CrewButton("\uE73E", "Apply", primary: true);
        var flyout = new Flyout
        {
            Placement = Microsoft.UI.Xaml.Controls.Primitives.FlyoutPlacementMode.BottomEdgeAlignedLeft,
            FlyoutPresenterStyle = new Style(typeof(FlyoutPresenter)) { BasedOn = FlyoutBase(), Setters = { new Setter(Control.PaddingProperty, new Thickness(14)) } },
            Content = new StackPanel
            {
                Width = 296,
                Spacing = 10,
                Children =
                {
                    title, condition, heads,
                    new ScrollViewer { Content = list, MaxHeight = 200, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled },
                    new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right, Children = { clear, apply } },
                },
            },
        };
        void Apply()
        {
            flyout.Hide();
            List<string?>? values = ticked.Count > 0 || nullTicked ? [.. ticked, .. nullTicked ? new string?[] { null } : []] : null;
            Put(column, new SqlColumnFilter(column, ops[op.SelectedIndex], text.Text.Trim(), values));
        }
        op.SelectionChanged += (_, _) => { ShowText(); Fill(); };
        text.TextChanged += (_, _) => Fill();
        text.KeyDown += (_, e) =>
        {
            if (e.Key != Windows.System.VirtualKey.Enter) return;
            e.Handled = true;
            Apply();
        };
        apply.Click += (_, _) => Apply();
        clear.Click += (_, _) => { flyout.Hide(); Put(column, null); };
        flyout.Opened += (_, _) => { if (text.Visibility == Visibility.Visible) text.Focus(FocusState.Programmatic); };
        ShowText();
        Fill();
        flyout.ShowAt(anchor);
    }
}
