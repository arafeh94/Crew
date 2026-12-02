using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Windows.System;
using static Crew.App.Views.WindowHelpers;

namespace Crew.App.Views;

/// <summary>
/// A dropdown whose choices show as a grid of icon tiles. The button shows the chosen choice's icon and label.
/// </summary>
public sealed class GridPicker : IPicker
{
    private const double TileWidth = 96, TileHeight = 72;

    private readonly Button _button;
    private readonly FontIcon _icon = new() { FontSize = 14, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _label = new() { TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
    private readonly Flyout _flyout = new() { Placement = FlyoutPlacementMode.BottomEdgeAlignedLeft };
    private readonly GridView _grid = new() { SelectionMode = ListViewSelectionMode.Single };
    private readonly int _columns;
    private IReadOnlyList<(string Tag, string Label, string Glyph)> _choices = [];

    public GridPicker(double minWidth, int columns = 3)
    {
        _columns = columns;
        var content = new Grid { ColumnSpacing = 8 };
        content.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        content.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        content.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var chevron = new FontIcon { Glyph = "", FontSize = 12, VerticalAlignment = VerticalAlignment.Center };
        Grid.SetColumn(_label, 1);
        Grid.SetColumn(chevron, 2);
        content.Children.Add(_icon);
        content.Children.Add(_label);
        content.Children.Add(chevron);
        _button = new Button
        {
            Content = content,
            MinWidth = minWidth,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Padding = new Thickness(12, 5, 10, 6),
            Flyout = _flyout,
        };

        _flyout.Content = _grid;
        _flyout.FlyoutPresenterStyle = new Style(typeof(FlyoutPresenter))
        {
            Setters = { new Setter(Control.PaddingProperty, new Thickness(4)) },
        };
        _flyout.Opening += (_, _) => Fill();
        _flyout.Opened += (_, _) => (_grid.SelectedItem as GridViewItem ?? _grid.Items.FirstOrDefault() as GridViewItem)?.Focus(FocusState.Programmatic);
        _grid.KeyDown += (_, e) =>
        {
            if (e.Key is VirtualKey.Enter or VirtualKey.Space && (_grid.SelectedItem as GridViewItem)?.Tag is string tag) { Pick(tag); e.Handled = true; }
        };
    }

    public UIElement Root => _button;

    /// <summary>Shown while nothing is chosen. With it, <see cref="Set"/> leaves the picker empty instead of taking the first choice.</summary>
    public string? Placeholder { get; init; }

    public void Open() => _flyout.ShowAt(_button);

    /// <summary>Opens the tiles from another element (a command picker: its own button isn't shown).</summary>
    public void OpenAt(FrameworkElement anchor) => _flyout.ShowAt(anchor);

    /// <summary>A heading above the tiles (e.g. "Move PROJ-1 to").</summary>
    public string? Header { get; init; }

    /// <summary>A menu of actions, not a setting: picking any tile raises <see cref="Changed"/>, the highlighted one too.</summary>
    public bool Command { get; init; }

    /// <summary>The chosen tag.</summary>
    public string Selected { get; private set; } = "";

    /// <summary>Raised when the user picks a tile (not when <see cref="Set"/> is called).</summary>
    public event Action<string>? Changed;

    /// <summary>Fills the choices and selects <paramref name="selected"/> (if it isn't there: the placeholder, else the first choice).</summary>
    public void Set(IReadOnlyList<(string Tag, string Label, string Glyph)> choices, string selected)
    {
        _choices = choices;
        var match = choices.FirstOrDefault(c => c.Tag.Equals(selected, StringComparison.OrdinalIgnoreCase));
        Show(match.Tag is not null ? match : Placeholder is null && choices.Count > 0 ? choices[0] : null);
    }

    private void Show((string Tag, string Label, string Glyph)? c)
    {
        Selected = c?.Tag ?? "";
        _label.Text = c?.Label ?? Placeholder ?? "";
        _label.Foreground = Brush(c is null ? "TextFillColorSecondaryBrush" : "TextFillColorPrimaryBrush");
        _icon.Glyph = c?.Glyph ?? "";
        _icon.Visibility = c is null ? Visibility.Collapsed : Visibility.Visible;
    }

    private void Pick(string tag)
    {
        _flyout.Hide();
        if (tag == Selected && !Command) return;
        Show(_choices.First(c => c.Tag == tag));
        Changed?.Invoke(tag);
    }

    private void Fill()
    {
        if (Header is not null && _flyout.Content == _grid)
        {
            var title = Text(Header, "CaptionTextBlockStyle", "TextFillColorSecondaryBrush");
            title.Margin = new Thickness(6, 2, 6, 4);
            _flyout.Content = new StackPanel { Children = { title, _grid } };
        }
        _grid.Items.Clear();
        // Each tile takes its size plus a 2px margin all round; fix the grid's size so rows wrap at _columns
        // and nothing is left below the last row.
        var cols = Math.Min(_columns, Math.Max(1, _choices.Count));
        var rows = (_choices.Count + cols - 1) / cols;
        _grid.Padding = new Thickness(0);
        _grid.Width = cols * (TileWidth + 4) + 1;
        _grid.Height = Math.Max(1, rows) * (TileHeight + 4);
        foreach (var c in _choices)
        {
            var item = new GridViewItem
            {
                Tag = c.Tag,
                Width = TileWidth,
                Height = TileHeight,
                MinWidth = 0,
                MinHeight = 0,
                Margin = new Thickness(2),
                Padding = new Thickness(4),
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
                VerticalContentAlignment = VerticalAlignment.Center,
                Content = new StackPanel
                {
                    Spacing = 4,
                    Children =
                    {
                        new FontIcon { Glyph = c.Glyph, FontSize = 16, HorizontalAlignment = HorizontalAlignment.Center },
                        new TextBlock
                        {
                            Text = c.Label,
                            FontSize = 12,
                            TextAlignment = TextAlignment.Center,
                            TextWrapping = TextWrapping.Wrap, // two lines before trimming, so "Under Refinement" fits
                            MaxLines = 2,
                            TextTrimming = TextTrimming.CharacterEllipsis,
                            HorizontalAlignment = HorizontalAlignment.Stretch,
                        },
                    },
                },
            };
            item.Tapped += (_, _) => Pick(c.Tag);
            _grid.Items.Add(item);
            if (c.Tag == Selected) _grid.SelectedItem = item;
        }
    }
}
