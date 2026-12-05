using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Windows.System;
using static Crew.App.Views.WindowHelpers;

namespace Crew.App.Views;

/// <summary>
/// A dropdown of many choices with a search box on top, like the assignee picker: choices sit under their group's
/// heading (e.g. a model's provider) with an optional note on the right (free, local, paid). Typing filters on every
/// word (label, group or note); Enter picks the first match, Down moves into the list. Long lists show the first
/// <see cref="MaxShown"/> matches, so it opens at once even with hundreds of choices.
/// </summary>
public sealed class SearchPicker : IPicker
{
    public sealed record Choice(string Tag, string Label, string? Group = null, string? Note = null);

    private const int MaxShown = 150;

    private readonly Button _button;
    private readonly FontIcon _icon = new() { FontSize = 13, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _label = new() { TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
    private readonly Flyout _flyout = new() { Placement = FlyoutPlacementMode.BottomEdgeAlignedLeft };
    private readonly TextBox _search = new();
    private readonly ListView _list = new() { SelectionMode = ListViewSelectionMode.Single, MaxHeight = 420 };
    private IReadOnlyList<Choice> _choices = [];

    /// <summary>The popup's widest: long labels are cut with "…" beyond it.</summary>
    private const double MaxPopupWidth = 560;

    public SearchPicker(string glyph, string searchHint)
    {
        _icon.Glyph = glyph;
        _search.PlaceholderText = searchHint;
        _button = PickerButton(_icon, _label);
        _button.Flyout = _flyout;

        // A hard width: long labels are cut with "…" instead of widening the popup past the window (the presenter's
        // own scroll area would otherwise let the list grow sideways).
        _flyout.Content = new StackPanel { Spacing = 6, MaxWidth = MaxPopupWidth, Children = { _search, _list } };
        _flyout.FlyoutPresenterStyle = new Style(typeof(FlyoutPresenter))
        {
            BasedOn = WindowHelpers.FlyoutBase(),
            Setters =
            {
                new Setter(FrameworkElement.MaxWidthProperty, MaxPopupWidth + 12),
                new Setter(Control.PaddingProperty, new Thickness(6)),
                new Setter(ScrollViewer.HorizontalScrollModeProperty, ScrollMode.Disabled),
                new Setter(ScrollViewer.HorizontalScrollBarVisibilityProperty, ScrollBarVisibility.Disabled),
            },
        };
        _flyout.Opening += (_, _) =>
        {
            _search.Text = "";
            Fill("");
            ((StackPanel)_flyout.Content).MinWidth = Math.Min(Math.Max(_button.ActualWidth, 360), MaxPopupWidth);
        };
        _flyout.Opened += (_, _) => _search.Focus(FocusState.Programmatic);
        _search.TextChanged += (_, _) => Fill(_search.Text);
        _search.KeyDown += (_, e) =>
        {
            if (e.Key == VirtualKey.Enter && _list.Items.OfType<ListViewItem>().FirstOrDefault(i => i.Tag is string) is { } first)
            {
                Pick((string)first.Tag);
                e.Handled = true;
            }
            else if (e.Key == VirtualKey.Down && _list.Items.Count > 0)
            {
                _list.Focus(FocusState.Keyboard);
                e.Handled = true;
            }
        };
        _list.KeyDown += (_, e) =>
        {
            if (e.Key == VirtualKey.Enter && (_list.SelectedItem as ListViewItem)?.Tag is string tag) { Pick(tag); e.Handled = true; }
        };
    }

    public UIElement Root => _button;

    /// <summary>Shown while nothing is chosen.</summary>
    public string? Placeholder { get; init; }

    /// <summary>
    /// An "add" menu, not a setting: the button always shows <see cref="Placeholder"/> and every pick raises
    /// <see cref="Changed"/> (e.g. adding a model to a list).
    /// </summary>
    public bool Command { get; init; }

    public void Open() => _flyout.ShowAt(_button);

    public void OpenAt(FrameworkElement anchor) => _flyout.ShowAt(anchor);

    /// <summary>The chosen tag ("" for none).</summary>
    public string Selected { get; private set; } = "";

    /// <summary>Raised when the user picks a choice (not when <see cref="Set"/> is called).</summary>
    public event Action<string>? Changed;

    /// <summary>Fills the choices and shows <paramref name="selected"/> (none if it isn't there).</summary>
    public void Set(IReadOnlyList<Choice> choices, string selected)
    {
        _choices = choices;
        Selected = !Command && choices.Any(c => c.Tag == selected) ? selected : "";
        ShowLabel();
    }

    private void ShowLabel()
    {
        var c = _choices.FirstOrDefault(x => x.Tag == Selected && Selected.Length > 0);
        _label.Text = c is null ? Placeholder ?? "" : c.Group is null ? c.Label : $"{c.Group} / {c.Label}";
        _label.Foreground = Brush(c is null ? "TextFillColorSecondaryBrush" : "TextFillColorPrimaryBrush");
    }

    private void Pick(string tag)
    {
        _flyout.Hide();
        if (tag == Selected && !Command) return;
        if (!Command) Selected = tag;
        ShowLabel();
        Changed?.Invoke(tag);
    }

    private void Fill(string query)
    {
        _list.Items.Clear();
        var words = query.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var matches = _choices.Where(c =>
        {
            var text = $"{c.Group} {c.Label} {c.Note}";
            return words.All(w => text.Contains(w, StringComparison.CurrentCultureIgnoreCase));
        }).ToList();
        string? group = null;
        foreach (var c in matches.Take(MaxShown))
        {
            if (c.Group is not null && c.Group != group)
            {
                group = c.Group;
                _list.Items.Add(new ListViewItem
                {
                    IsEnabled = false,
                    MinHeight = 0,
                    Padding = new Thickness(12, 8, 12, 2),
                    Content = new TextBlock { Text = group, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, Foreground = Brush("TextFillColorTertiaryBrush") },
                });
            }
            var row = new Grid { ColumnSpacing = 12 };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.Children.Add(new TextBlock { Text = c.Label, TextTrimming = TextTrimming.CharacterEllipsis });
            if (c.Note is { Length: > 0 } note)
            {
                var n = new TextBlock { Text = note, Foreground = Brush("TextFillColorTertiaryBrush") };
                Grid.SetColumn(n, 1);
                row.Children.Add(n);
            }
            var item = new ListViewItem
            {
                Tag = c.Tag,
                Content = row,
                MinHeight = 0,
                Padding = new Thickness(c.Group is null ? 12 : 24, 6, 12, 6),
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
            };
            item.Tapped += (_, _) => Pick(c.Tag);
            _list.Items.Add(item);
            if (c.Tag == Selected) _list.SelectedItem = item;
        }
        if (matches.Count > MaxShown)
            _list.Items.Add(new ListViewItem { IsEnabled = false, Content = Text($"{matches.Count - MaxShown} more: type to narrow down", "CaptionTextBlockStyle", "TextFillColorTertiaryBrush") });
        if (matches.Count == 0)
            _list.Items.Add(new ListViewItem { IsEnabled = false, Content = Text("Nothing matches.", "BodyTextBlockStyle", "TextFillColorTertiaryBrush") });
    }
}
