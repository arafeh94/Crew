using Crew.App.Services;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using static Crew.App.Views.WindowHelpers;

namespace Crew.App.Views;

/// <summary>
/// Settings' building blocks, one look on every tab: section labels, group cards with dividers, setting rows (label
/// and help on the left, the controls on the right), switches, pills, a segmented choice and chip lists.
/// </summary>
internal static class SettingsKit
{
    public static readonly FontFamily Mono = new("Cascadia Mono, Consolas");

    /// <summary>A small upper-case heading over a group.</summary>
    public static TextBlock SectionLabel(string text) => new()
    {
        Text = text.ToUpperInvariant(),
        FontSize = 11.5,
        FontWeight = FontWeights.SemiBold,
        CharacterSpacing = 60,
        Foreground = Theme.B(Theme.Current.Text2),
        Margin = new Thickness(0, 14, 0, 8),
    };

    /// <summary>A bigger heading with one line under it, for a tab with two big parts (Jira).</summary>
    public static StackPanel SectionTitle(string title, string description) => new()
    {
        Spacing = 2,
        Margin = new Thickness(0, 18, 0, 0),
        Children =
        {
            new TextBlock { Text = title, FontSize = 17, FontWeight = FontWeights.SemiBold, Foreground = Theme.B(Theme.Current.Text1) },
            Help(description),
        },
    };

    /// <summary>Muted help text.</summary>
    public static TextBlock Help(string text) => new()
    {
        Text = text,
        FontSize = 12.5,
        Foreground = Theme.B(Theme.Current.Text2),
        TextWrapping = TextWrapping.Wrap,
    };

    /// <summary>A rounded card holding rows, a thin line between each.</summary>
    public static Border Group(params UIElement[] rows)
    {
        var stack = new StackPanel();
        for (var i = 0; i < rows.Length; i++) stack.Children.Add(i == 0 ? rows[i] : Divided(rows[i]));
        return GroupCard(stack);
    }

    /// <summary>The group card around any content.</summary>
    public static Border GroupCard(UIElement content) => new()
    {
        Background = Theme.B(Theme.Current.Card),
        BorderBrush = Theme.B(Theme.Current.Border),
        BorderThickness = new Thickness(1),
        CornerRadius = new CornerRadius(8),
        Child = content,
    };

    /// <summary>A row with the divider line above it (every row of a group but the first).</summary>
    public static Border Divided(UIElement row) => new()
    {
        BorderBrush = Theme.B(Theme.Current.Border),
        BorderThickness = new Thickness(0, 1, 0, 0),
        Child = row,
    };

    /// <summary>An on/off switch with no On/Off words beside it.</summary>
    public static ToggleSwitch Switch(ToggleSwitch t, string name)
    {
        t.Header = null;
        t.OnContent = "";
        t.OffContent = "";
        t.MinWidth = 0;
        t.VerticalAlignment = VerticalAlignment.Center;
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(t, name);
        return t;
    }

    /// <summary>A small tinted pill: "ok", "Connected", "Installed".</summary>
    public static Border Pill(string text, string hex, string textHex) => new()
    {
        Background = Theme.Soft(hex),
        CornerRadius = new CornerRadius(10),
        Padding = new Thickness(9, 2, 9, 3),
        VerticalAlignment = VerticalAlignment.Center,
        Child = new TextBlock { Text = text, FontSize = 12, FontWeight = FontWeights.SemiBold, Foreground = Theme.B(textHex) },
    };

    /// <summary>The success pill.</summary>
    public static Border Ok(string text) => Pill(text, Theme.Current.Success, Theme.Current.SuccessText);

    /// <summary>A result line under a row (a check's or a load's answer), hidden while empty.</summary>
    public static TextBlock Result(TextBlock t)
    {
        t.Style = null;
        t.FontSize = 12.5;
        t.Foreground = Theme.B(Theme.Current.Text2);
        t.TextWrapping = TextWrapping.Wrap;
        void Show() => t.Visibility = string.IsNullOrEmpty(t.Text) ? Visibility.Collapsed : Visibility.Visible;
        t.RegisterPropertyChangedCallback(TextBlock.TextProperty, (_, _) => Show());
        Show();
        return t;
    }

    /// <summary>A list whose rows reorder by drag: no scrolling of its own, no selection or row looks.</summary>
    public static ListView ReorderList(double gap) =>
        Plain(new ListView { SelectionMode = ListViewSelectionMode.None, CanReorderItems = true, CanDragItems = true, AllowDrop = true, IsItemClickEnabled = false }, gap);

    /// <summary>Makes a list plain: rows full width, <paramref name="gap"/> between them, no hover or selected colour.</summary>
    public static ListView Plain(ListView list, double gap)
    {
        ScrollViewer.SetVerticalScrollMode(list, ScrollMode.Disabled);
        ScrollViewer.SetVerticalScrollBarVisibility(list, ScrollBarVisibility.Disabled);
        list.ItemContainerStyle = new Style(typeof(ListViewItem))
        {
            Setters =
            {
                new Setter(Control.PaddingProperty, new Thickness(0)),
                new Setter(FrameworkElement.MarginProperty, new Thickness(0, 0, 0, gap)),
                new Setter(FrameworkElement.MinHeightProperty, 0d),
                new Setter(Control.HorizontalContentAlignmentProperty, HorizontalAlignment.Stretch),
            },
        };
        var clear = Theme.B(Theme.Current.Page, 0);
        foreach (var key in new[] { "ListViewItemBackgroundPointerOver", "ListViewItemBackgroundPressed", "ListViewItemBackgroundSelected", "ListViewItemBackgroundSelectedPointerOver", "ListViewItemBackgroundSelectedPressed" })
            list.Resources[key] = clear;
        return list;
    }

    /// <summary>
    /// A segmented choice for a few fixed options (Board view): one pressed segment. <paramref name="changed"/> gets
    /// the picked key. <paramref name="wrap"/>: many options (a project's statuses) as a row of chips with no frame,
    /// wrapping onto more lines. <paramref name="marked"/>: an accent dot after the options it's true for (a status the
    /// user changed); Select repaints the dots too. <paramref name="hint"/>: a few words on a long hover over the options
    /// whose label doesn't say enough (null for the others).
    /// </summary>
    public static (Border Root, Action<string> Select) Segmented(IReadOnlyList<(string Key, string Label)> options, string selected, Action<string> changed,
        bool wrap = false, Func<string, bool>? marked = null, Func<string, string?>? hint = null)
    {
        var p = Theme.Current;
        Panel row = wrap ? new PullRequestsPage.WrapRow { Spacing = 4, LineSpacing = 4 } : new StackPanel { Orientation = Orientation.Horizontal, Spacing = 2 };
        var buttons = new List<(string Key, Button Button, Microsoft.UI.Xaml.Shapes.Ellipse Dot)>();
        void Select(string key)
        {
            foreach (var (k, b, dot) in buttons)
            {
                var on = k == key;
                var edge = wrap && on ? Theme.B(p.Border) : Theme.B(p.Page, 0); // a chip row: the picked chip has a border
                Paint(b, on ? Theme.B(p.Card2) : Theme.B(p.Page, 0), Theme.B(p.Card2), Theme.B(p.Border),
                    Theme.B(on ? p.Text1 : p.Text2), Theme.B(p.Text1), edge, edge);
                b.FontWeight = on ? FontWeights.SemiBold : FontWeights.Normal;
                dot.Visibility = marked?.Invoke(k) == true ? Visibility.Visible : Visibility.Collapsed;
                Microsoft.UI.Xaml.Automation.AutomationProperties.SetItemStatus(b, on ? "Current" : "");
            }
        }
        foreach (var (key, label) in options)
        {
            var dot = new Microsoft.UI.Xaml.Shapes.Ellipse { Width = 6, Height = 6, Fill = Theme.B(p.Accent), VerticalAlignment = VerticalAlignment.Center, Visibility = Visibility.Collapsed };
            var b = new Button
            {
                Content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 7, Children = { new TextBlock { Text = label }, dot } },
                Padding = wrap ? new Thickness(11, 5, 11, 6) : new Thickness(12, 4, 12, 5),
                MinHeight = 0,
                CornerRadius = new CornerRadius(wrap ? 6 : 4),
                FontSize = 13,
            };
            if (wrap) b.BorderThickness = new Thickness(1);
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(b, label);
            if (hint?.Invoke(key) is { Length: > 0 } words) Hint(b, words);
            b.Click += (_, _) => { Select(key); changed(key); };
            buttons.Add((key, b, dot));
            row.Children.Add(b);
        }
        Select(selected);
        var root = wrap
            ? new Border { Child = row }
            : new Border
            {
                Background = Theme.B(p.Page),
                BorderBrush = Theme.B(p.Border),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(3),
                VerticalAlignment = VerticalAlignment.Center,
                Child = row,
            };
        return (root, Select);
    }
}

/// <summary>
/// One setting: its label (with help text and any result or error under it) on the left, its controls on the right.
/// On a narrow page the controls go under the text.
/// </summary>
internal sealed class SettingRow
{
    public Grid Root { get; }
    public TextBlock Label { get; }
    public TextBlock Help { get; }
    public StackPanel Controls { get; }
    private readonly StackPanel _under = new() { Spacing = 4 };
    private readonly TextBlock _error;
    private bool _narrow;

    /// <summary>Its tab and section, for search ("tab" is the sidebar's key).</summary>
    public string Tab { get; set; } = "";
    public string Section { get; set; } = "";
    public bool HasError => _error.Visibility == Visibility.Visible;

    public SettingRow(string label, string? help, params UIElement[] controls)
    {
        var p = Theme.Current;
        Label = new TextBlock { Text = label, FontSize = 14, FontWeight = FontWeights.Medium, Foreground = Theme.B(p.Text1), TextWrapping = TextWrapping.Wrap };
        Help = SettingsKit.Help(help ?? "");
        Help.Visibility = string.IsNullOrEmpty(help) ? Visibility.Collapsed : Visibility.Visible;
        _error = new TextBlock { FontSize = 12.5, Foreground = Theme.B(p.CriticalText), TextWrapping = TextWrapping.Wrap, Visibility = Visibility.Collapsed };
        var left = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center, Children = { Label, Help, _under, _error } };
        Controls = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Right };
        foreach (var c in controls) Add(c);
        Root = new Grid
        {
            ColumnSpacing = 24,
            RowSpacing = 10,
            Padding = new Thickness(18, 12, 18, 12),
            MinHeight = 60,
            Background = Theme.B(p.Page, 0),
        };
        Root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        Root.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        Root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        Root.Children.Add(left);
        Grid.SetColumn(Controls, 1);
        Root.Children.Add(Controls);
        // Narrow: the controls under the text, left-aligned, so nothing runs off the side.
        Root.SizeChanged += (_, e) =>
        {
            var narrow = e.NewSize.Width < 620;
            if (narrow == _narrow) return;
            _narrow = narrow;
            Grid.SetColumn(Controls, narrow ? 0 : 1);
            Grid.SetRow(Controls, narrow ? 1 : 0);
            Controls.HorizontalAlignment = narrow ? HorizontalAlignment.Left : HorizontalAlignment.Right;
        };
    }

    public void Add(UIElement c)
    {
        if (c is FrameworkElement f) f.VerticalAlignment = VerticalAlignment.Center;
        Controls.Children.Add(c);
    }

    /// <summary>A line under the help text (a check's result, a note).</summary>
    public SettingRow Under(UIElement e)
    {
        _under.Children.Add(e);
        return this;
    }

    public void SetError(string? message)
    {
        _error.Text = message ?? "";
        _error.Visibility = string.IsNullOrEmpty(message) ? Visibility.Collapsed : Visibility.Visible;
    }

    /// <summary>Lit while a search matches it.</summary>
    public void Highlight(bool on) => Root.Background = on ? Theme.Soft(Theme.Current.Accent) : Theme.B(Theme.Current.Page, 0);

    /// <summary>The words a search looks in.</summary>
    public bool Matches(string query) =>
        Label.Text.Contains(query, StringComparison.CurrentCultureIgnoreCase)
        || Help.Text.Contains(query, StringComparison.CurrentCultureIgnoreCase)
        || Section.Contains(query, StringComparison.CurrentCultureIgnoreCase);
}

/// <summary>
/// A comma-separated list shown as chips with an inline box to add one (project keys, base branches). The list is
/// kept in <c>backing</c>'s text, so everything that reads it (Save, the first-run steps) stays the same. With
/// <c>joiner</c> the chips read in order ("app → uat → dev") and a click on one moves it or removes it. Paths, which
/// may hold commas, take <c>separator</c> ';' as PATH does (new lines always separate too). The separator ends a chip
/// however it gets into the box (typed on any keyboard layout, pasted), and only it: a key's code never does, so
/// Shift+; (":" in C:\) and a layout's ü or $ type as they are. <c>refuse</c> says why a value can't be one (a toast; the
/// value stays in the box to fix).
/// </summary>
internal sealed class ChipList
{
    private readonly TextBox _backing;
    private readonly PullRequestsPage.WrapRow _row = new() { Spacing = 6, LineSpacing = 6 };
    private readonly TextBox _input;
    private readonly bool _upper;
    private readonly string? _joiner;
    private readonly char _separator;
    private readonly Func<string, string?>? _refuse;
    private bool _writing;

    public Border Root { get; }

    public ChipList(TextBox backing, string placeholder, bool upper = false, string? joiner = null, double width = 300, char separator = ',',
        Func<string, string?>? refuse = null)
    {
        var p = Theme.Current;
        _backing = backing;
        _upper = upper;
        _joiner = joiner;
        _separator = separator;
        _refuse = refuse;
        _input = new TextBox
        {
            PlaceholderText = placeholder,
            MinWidth = 90,
            BorderThickness = new Thickness(0),
            Background = Theme.B(p.Page, 0),
            Padding = new Thickness(4, 3, 4, 3),
            MinHeight = 0,
            VerticalAlignment = VerticalAlignment.Center,
        };
        foreach (var key in new[] { "TextControlBackgroundFocused", "TextControlBackgroundPointerOver" })
            _input.Resources[key] = Theme.B(p.Page, 0);
        foreach (var key in new[] { "TextControlBorderBrushFocused", "TextControlBorderBrushPointerOver" })
            _input.Resources[key] = Theme.B(p.Page, 0);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(_input, placeholder);
        _input.KeyDown += (_, e) =>
        {
            if (e.Key == Windows.System.VirtualKey.Enter)
            {
                e.Handled = Take();
            }
            else if (e.Key == Windows.System.VirtualKey.Back && _input.Text.Length == 0 && Values().Count > 0)
            {
                var list = Values();
                list.RemoveAt(list.Count - 1);
                Write(list);
                e.Handled = true;
            }
        };
        _input.TextChanged += (_, _) =>
        {
            if (!_input.Text.Contains(_separator)) return; // the separator typed or pasted: what's before it is a chip
            if (!Take()) _input.Text = ""; // only separators
        };
        _input.LostFocus += (_, _) => Take();
        _backing.RegisterPropertyChangedCallback(TextBox.TextProperty, (_, _) => { if (!_writing) Render(); }); // also while the box is off screen
        Root = new Border
        {
            Background = Theme.B(p.Page),
            BorderBrush = Theme.B(p.Border),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(5, 4, 5, 4),
            Width = width,
            VerticalAlignment = VerticalAlignment.Center,
            Child = _row,
        };
        Render();
    }

    private List<string> Values() =>
        _backing.Text.Split([_separator, '\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Distinct(StringComparer.OrdinalIgnoreCase).ToList();

    /// <summary>Adds what's typed; true when there was something.</summary>
    private bool Take()
    {
        var typed = _input.Text.Trim().Trim(_separator);
        if (typed.Length == 0) return false;
        var list = Values();
        var count = list.Count;
        string? refused = null;
        foreach (var part in typed.Split([_separator, '\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var v = _upper ? part.ToUpperInvariant() : part;
            if (_refuse?.Invoke(v) is { } why)
            {
                if (refused is null) Toast(Root, why, error: true);
                refused ??= v;
                continue;
            }
            if (!list.Contains(v, StringComparer.OrdinalIgnoreCase)) list.Add(v);
        }
        _input.Text = refused ?? ""; // a refused one stays to fix
        _input.SelectionStart = _input.Text.Length;
        if (refused is null || list.Count > count) Write(list); // only refused: nothing to write (and leaving the box stays possible)
        return true;
    }

    private void Write(List<string> list)
    {
        _writing = true;
        _backing.Text = string.Join(_separator + " ", list);
        _writing = false;
        Render();
        _input.Focus(FocusState.Programmatic);
    }

    private void Render()
    {
        var p = Theme.Current;
        _row.Children.Clear();
        var list = Values();
        for (var i = 0; i < list.Count; i++)
        {
            var index = i;
            var value = list[i];
            if (i > 0 && _joiner is not null)
                _row.Children.Add(new TextBlock { Text = _joiner, Foreground = Theme.B(p.Text3), VerticalAlignment = VerticalAlignment.Center });
            var chip = new Button
            {
                Content = new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    Spacing = 6,
                    Children =
                    {
                        new TextBlock { Text = value, FontSize = 12.5, FontWeight = FontWeights.SemiBold },
                        new FontIcon { Glyph = _joiner is null ? "\uE711" : "\uE70D", FontSize = 9 },
                    },
                },
                Padding = new Thickness(8, 2, 7, 3),
                MinHeight = 0,
                MinWidth = 0,
                CornerRadius = new CornerRadius(4),
                VerticalAlignment = VerticalAlignment.Center,
            };
            Paint(chip, Theme.Soft(p.Accent), Theme.B(p.Accent, 0x40), Theme.B(p.Accent, 0x55), Theme.B(p.AccentText), Theme.B(p.AccentText),
                Theme.B(p.Accent, 0x55), Theme.B(p.Accent));
            if (_joiner is null)
            {
                Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(chip, "Remove " + value);
                chip.Click += (_, _) => { var l = Values(); l.RemoveAt(index); Write(l); };
            }
            else
            {
                // In order: move it earlier or later, or remove it.
                Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(chip, value);
                var menu = new MenuFlyout();
                var earlier = MenuItem("Move earlier", "\uE76B", () => { var l = Values(); (l[index - 1], l[index]) = (l[index], l[index - 1]); Write(l); }, enabled: i > 0);
                var later = MenuItem("Move later", "\uE76C", () => { var l = Values(); (l[index + 1], l[index]) = (l[index], l[index + 1]); Write(l); }, enabled: i < list.Count - 1);
                var remove = MenuItem("Remove", "\uE711", () => { var l = Values(); l.RemoveAt(index); Write(l); });
                menu.Items.Add(earlier);
                menu.Items.Add(later);
                menu.Items.Add(new MenuFlyoutSeparator());
                menu.Items.Add(remove);
                chip.Flyout = menu;
            }
            _row.Children.Add(chip);
        }
        _row.Children.Add(_input);
    }
}
