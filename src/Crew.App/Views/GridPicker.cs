using Crew.App.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Windows.System;
using static Crew.App.Views.WindowHelpers;

namespace Crew.App.Views;

/// <summary>
/// A dropdown whose choices show as a grid of icon tiles. The button shows the chosen choice's icon and label.
/// <see cref="Multiple"/>: tiles toggle and the button lists them. <see cref="Add"/>: a + tile last that runs an action.
/// </summary>
public sealed class GridPicker : IPicker
{
    private const double TileWidth = 96, TileHeight = 72;

    private readonly Button _button;
    private readonly FontIcon _icon = new() { FontSize = 13, VerticalAlignment = VerticalAlignment.Center };
    private readonly Grid _iconHost = new() { VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _label = new() { TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
    private readonly Flyout _flyout = new() { Placement = FlyoutPlacementMode.BottomEdgeAlignedLeft };
    private readonly GridView _grid = new() { SelectionMode = ListViewSelectionMode.Single };
    private readonly int _columns;
    private IReadOnlyList<(string Tag, string Label, string Glyph)> _choices = [];
    private readonly List<string> _picked = [];
    private bool _filling;
    private const string AddTag = "\u0001add";

    public GridPicker(int columns = 3)
    {
        _columns = columns;
        _iconHost.Children.Add(_icon);
        _button = PickerButton(_iconHost, _label);
        _button.Flyout = _flyout;

        _flyout.Content = _grid;
        _flyout.FlyoutPresenterStyle = new Style(typeof(FlyoutPresenter))
        {
            BasedOn = WindowHelpers.FlyoutBase(),
            Setters = { new Setter(Control.PaddingProperty, new Thickness(4)) },
        };
        _flyout.Opening += (_, _) => Fill();
        _flyout.Opened += (_, _) =>
        {
            var grid = _firstSection ?? _grid;
            (grid.SelectedItem as GridViewItem ?? grid.Items.FirstOrDefault() as GridViewItem)?.Focus(FocusState.Programmatic);
        };
        _grid.KeyDown += (_, e) =>
        {
            if (e.Key is not (VirtualKey.Enter or VirtualKey.Space) || (e.OriginalSource as GridViewItem ?? _grid.SelectedItem as GridViewItem)?.Tag is not string tag) return;
            if (tag == AddTag) { RunAdd(); e.Handled = true; }
            else if (!Multiple) { Pick(tag); e.Handled = true; }
        };
        _grid.SelectionChanged += (_, _) =>
        {
            if (_filling || !Multiple) return;
            foreach (var item in _grid.SelectedItems.OfType<GridViewItem>().Where(i => i.Tag as string == AddTag).ToList()) _grid.SelectedItems.Remove(item);
            var on = _grid.SelectedItems.OfType<GridViewItem>().Select(i => i.Tag as string).OfType<string>().ToHashSet();
            _picked.Clear();
            _picked.AddRange(_choices.Select(c => c.Tag).Where(on.Contains));
            ShowMany();
            PickedChanged?.Invoke(_picked);
        };
    }

    public UIElement Root => _button;

    /// <summary>Shown while nothing is chosen. With it, <see cref="Set"/> leaves the picker empty instead of taking the first choice.</summary>
    public string? Placeholder { get; init; }

    /// <summary>The icon beside the <see cref="Placeholder"/> (Home's views: Custom has a funnel).</summary>
    public string? PlaceholderGlyph { get; init; }

    /// <summary>The button shows only the chosen choice's icon (a view's icon); its label is its accessible name.</summary>
    public bool IconOnly { get; init; }

    public void Open() => _flyout.ShowAt(_button);

    /// <summary>Opens the tiles from another element (a command picker: its own button isn't shown).</summary>
    public void OpenAt(FrameworkElement anchor) => _flyout.ShowAt(anchor);

    /// <summary>A heading above the tiles (e.g. "Move PROJ-1 to").</summary>
    public string? Header { get; init; }

    /// <summary>A menu of actions, not a setting: picking any tile raises <see cref="Changed"/>, the highlighted one too.</summary>
    public bool Command { get; init; }

    /// <summary>
    /// Sections over the choices, in order (a status menu's "Next", "Stop"…): each takes the next
    /// <c>Count</c> choices, under its <c>Title</c> (none for an empty title). Choices past the last section go at the end.
    /// Only for one-pick pickers.
    /// </summary>
    public IReadOnlyList<(string Title, int Count)>? Sections { get; init; }

    private GridView? _firstSection;

    /// <summary>
    /// A pin in each tile's top-right corner (the widget launcher): whether a tag is pinned, or null for a tile without
    /// one. Clicking the pin raises <see cref="PinChanged"/> and leaves the tiles open; clicking the rest of the tile
    /// picks it as usual.
    /// </summary>
    public Func<string, bool?>? PinnedOf { get; init; }

    /// <summary>A tile's pin was clicked: the tag and whether it is now pinned.</summary>
    public event Action<string, bool>? PinChanged;

    /// <summary>
    /// The icon of choices that have no glyph (a path icon such as <see cref="WindowHelpers.BranchIcon"/>), on each
    /// tile and on the button once one is chosen.
    /// </summary>
    public Func<IconElement>? Icon { get; init; }

    /// <summary>A choice's icon at <paramref name="size"/>: its glyph, else <see cref="Icon"/>.</summary>
    private IconElement IconOf(string glyph, double size)
    {
        if (glyph.Length > 0 || Icon is null) return new FontIcon { Glyph = glyph, FontSize = size };
        var icon = Icon();
        if (icon is PathIcon) { icon.Width = size; icon.Height = size; }
        return icon;
    }

    /// <summary>
    /// Icon only (the board's sort): the button is this glyph with the chosen choice's glyph as a small badge in its
    /// corner, and no label; each tile shows its own the same way. A new pick only changes the badge.
    /// </summary>
    public string? Badged { get; init; }

    /// <summary>A <see cref="Badged"/> that draws <see cref="WindowHelpers.SortIcon"/> (no font glyph is a sort icon).</summary>
    public const string SortArt = "sort:";

    /// <summary><paramref name="glyph"/> with <paramref name="badge"/> in a small circle at its bottom right.</summary>
    internal static FrameworkElement Badge(string glyph, string badge, double size)
    {
        var p = Crew.App.Services.Theme.Current;
        var host = new Grid { Width = size + 7, Height = size + 5 };
        FrameworkElement icon = glyph == SortArt ? WindowHelpers.SortIcon() : new FontIcon { Glyph = glyph, FontSize = size };
        icon.HorizontalAlignment = HorizontalAlignment.Left;
        icon.VerticalAlignment = VerticalAlignment.Top;
        host.Children.Add(icon);
        // In the palette's neutrals, like the icon it sits on: a raised-card circle with a muted ring, the glyph in the
        // text colour. No accent: Glance's orange read as red at this size, a colour the palette doesn't have.
        var d = Math.Round(size * 0.85);
        host.Children.Add(new Border
        {
            Width = d,
            Height = d,
            CornerRadius = new CornerRadius(d),
            Background = Crew.App.Services.Theme.B(p.Card2),
            BorderBrush = Crew.App.Services.Theme.B(p.Text3),
            BorderThickness = new Thickness(1),
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Bottom,
            Child = new FontIcon { Glyph = badge, FontSize = Math.Round(size * 0.5), Foreground = Crew.App.Services.Theme.B(p.Text1), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center },
        });
        return host;
    }

    /// <summary>The chosen tag.</summary>
    public string Selected { get; private set; } = "";

    /// <summary>Tiles toggle (the tiles stay open); the button lists the chosen ones. Fill with <see cref="SetMany"/>.</summary>
    public bool Multiple { get; init; }

    /// <summary>The chosen tags in <see cref="Multiple"/> mode, in the choices' order.</summary>
    public IReadOnlyList<string> Picked => _picked;

    /// <summary>A tile was toggled in <see cref="Multiple"/> mode: the chosen tags now.</summary>
    public event Action<IReadOnlyList<string>>? PickedChanged;

    /// <summary>A + tile after the choices (e.g. "New filter"): closes the tiles and runs the action; never chosen.</summary>
    public (string Label, Action Run)? Add { get; set; }

    /// <summary><see cref="Multiple"/> mode: fills the choices and chooses <paramref name="picked"/> (those that are there).</summary>
    public void SetMany(IReadOnlyList<(string Tag, string Label, string Glyph)> choices, IEnumerable<string> picked)
    {
        _choices = choices;
        var on = picked.ToHashSet(StringComparer.OrdinalIgnoreCase);
        _picked.Clear();
        _picked.AddRange(choices.Select(c => c.Tag).Where(on.Contains));
        ShowMany();
    }

    /// <summary>The button in <see cref="Multiple"/> mode: the first choice's icon and every chosen label.</summary>
    private void ShowMany()
    {
        var chosen = _picked.Select(t => _choices.First(c => c.Tag == t)).ToList();
        _label.Text = chosen.Count == 0 ? Placeholder ?? "" : string.Join(", ", chosen.Select(c => c.Label));
        _label.Foreground = Brush(chosen.Count == 0 ? "TextFillColorSecondaryBrush" : "TextFillColorPrimaryBrush");
        _iconHost.Children.Clear();
        _iconHost.Children.Add(_icon);
        _icon.Glyph = chosen.FirstOrDefault().Glyph ?? "";
        _iconHost.Visibility = chosen.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
    }

    private void RunAdd()
    {
        _flyout.Hide();
        Add?.Run();
    }

    /// <summary>Raised when the user picks a tile (not when <see cref="Set"/> is called).</summary>
    public event Action<string>? Changed;

    /// <summary>Fills the choices and selects <paramref name="selected"/> (if it isn't there: the placeholder, else the first choice).</summary>
    public void Set(IReadOnlyList<(string Tag, string Label, string Glyph)> choices, string selected)
    {
        _choices = choices;
        var match = choices.FirstOrDefault(c => c.Tag.Equals(selected, StringComparison.OrdinalIgnoreCase));
        // A menu of actions (Command) highlights nothing until a tile is picked; a setting shows its first choice.
        Show(match.Tag is not null ? match : Placeholder is null && !Command && choices.Count > 0 ? choices[0] : null);
    }

    private void Show((string Tag, string Label, string Glyph)? c)
    {
        Selected = c?.Tag ?? "";
        _label.Text = c?.Label ?? Placeholder ?? "";
        _label.Foreground = Brush(c is null ? "TextFillColorSecondaryBrush" : "TextFillColorPrimaryBrush");
        _iconHost.Children.Clear();
        _iconHost.Children.Add(c is { Glyph: "" } && Icon is not null ? IconOf("", 13) : _icon);
        _icon.Glyph = c?.Glyph ?? PlaceholderGlyph ?? "";
        if (PlaceholderGlyph is not null) _icon.Foreground = _label.Foreground;
        _iconHost.Visibility = c is null && PlaceholderGlyph is null ? Visibility.Collapsed : Visibility.Visible;
        if (IconOnly)
        {
            _label.Visibility = Visibility.Collapsed;
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(_button, c?.Label ?? Placeholder ?? "");
        }
        if (Badged is { } badged)
        {
            _label.Visibility = Visibility.Collapsed;
            _iconHost.Children.Clear();
            _iconHost.Children.Add(Badge(badged, c?.Glyph ?? "", 15));
            _iconHost.Visibility = Visibility.Visible;
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(_button, c?.Label ?? Placeholder ?? "");
        }
    }

    private static T WithCentre<T>(T icon) where T : FrameworkElement
    {
        icon.HorizontalAlignment = HorizontalAlignment.Center;
        return icon;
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
        if (!Multiple && Sections is { } sections && sections.Any(x => x.Title.Length > 0)) { FillSections(sections); return; }
        if (Header is not null && _flyout.Content == _grid)
        {
            var title = Text(Header, "CaptionTextBlockStyle", "TextFillColorSecondaryBrush");
            title.Margin = new Thickness(6, 2, 6, 4);
            _flyout.Content = new StackPanel { Children = { title, _grid } };
        }
        _filling = true;
        _grid.SelectionMode = Multiple ? ListViewSelectionMode.Multiple : ListViewSelectionMode.Single;
        _grid.Items.Clear();
        List<(string Tag, string Label, string Glyph)> tiles = [.. _choices];
        if (Add is { } add) tiles.Add((AddTag, add.Label, "\uE710"));
        // Each tile takes its size plus a 2px margin all round; fix the grid's size so rows wrap at _columns
        // and nothing is left below the last row.
        var cols = Math.Min(_columns, Math.Max(1, tiles.Count));
        var rows = (tiles.Count + cols - 1) / cols;
        _grid.Padding = new Thickness(0);
        _grid.Width = cols * (TileWidth + 4) + 1;
        _grid.Height = Math.Max(1, rows) * (TileHeight + 4);
        foreach (var c in tiles)
        {
            var item = Tile(c);
            _grid.Items.Add(item);
            // SelectedItems.Add throws (E_UNEXPECTED) in single mode: there the one chosen tile is SelectedItem.
            if (Multiple) { if (_picked.Contains(c.Tag)) _grid.SelectedItems.Add(item); }
            else if (c.Tag == Selected) _grid.SelectedItem = item;
        }
        _filling = false;
    }

    /// <summary>
    /// The tiles in <see cref="Sections"/>: a small heading over each titled section, and each section its own block of
    /// tiles (the same tiles, sized the same way).
    /// </summary>
    private void FillSections(IReadOnlyList<(string Title, int Count)> sections)
    {
        var panel = new StackPanel { Spacing = 2 };
        if (Header is not null)
        {
            var title = Text(Header, "CaptionTextBlockStyle", "TextFillColorSecondaryBrush");
            title.Margin = new Thickness(6, 2, 6, 4);
            panel.Children.Add(title);
        }
        var parts = new List<(string Title, List<(string Tag, string Label, string Glyph)> Tiles)>();
        var at = 0;
        foreach (var (name, count) in sections)
        {
            parts.Add((name, _choices.Skip(at).Take(Math.Max(0, count)).ToList()));
            at += Math.Max(0, count);
        }
        if (at < _choices.Count) parts.Add(("", _choices.Skip(at).ToList()));
        _firstSection = null;
        foreach (var (name, tiles) in parts.Where(p => p.Tiles.Count > 0))
        {
            if (name.Length > 0)
                panel.Children.Add(new TextBlock
                {
                    Text = name.ToUpperInvariant(),
                    FontSize = 11,
                    FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                    CharacterSpacing = 60,
                    Foreground = Theme.B(Theme.Current.Text3),
                    Margin = new Thickness(6, panel.Children.Count == 0 ? 2 : 8, 6, 2),
                });
            var cols = Math.Min(_columns, Math.Max(1, tiles.Count));
            var grid = new GridView
            {
                SelectionMode = ListViewSelectionMode.Single,
                Padding = new Thickness(0),
                Width = _columns * (TileWidth + 4) + 1, // every section as wide as a full row, so the tiles line up
                Height = (tiles.Count + cols - 1) / cols * (TileHeight + 4),
            };
            grid.KeyDown += (_, e) =>
            {
                if (e.Key is VirtualKey.Enter or VirtualKey.Space && (e.OriginalSource as GridViewItem ?? grid.SelectedItem as GridViewItem)?.Tag is string tag)
                {
                    Pick(tag);
                    e.Handled = true;
                }
            };
            foreach (var c in tiles) grid.Items.Add(Tile(c));
            _firstSection ??= grid;
            panel.Children.Add(grid);
        }
        _flyout.Content = panel;
    }

    /// <summary>One tile: the icon over its label (a pin in the corner where pins are on).</summary>
    private GridViewItem Tile((string Tag, string Label, string Glyph) c)
    {
        var tile = new StackPanel
        {
            Spacing = 4,
            VerticalAlignment = VerticalAlignment.Center,
            Children =
            {
                Badged is { } badged && c.Tag != AddTag ? WithCentre(Badge(badged, c.Glyph, 16)) : WithCentre(IconOf(c.Glyph, 16)),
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
        };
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
            VerticalContentAlignment = VerticalAlignment.Stretch, // the tile centres itself; a pin sits in the corner
            Content = PinnedOf?.Invoke(c.Tag) is { } pinned ? WithPin(tile, c.Tag, pinned) : tile,
        };
        if (c.Tag == AddTag) item.Tapped += (_, _) => RunAdd();
        else if (!Multiple) item.Tapped += (_, _) => Pick(c.Tag); // several: the grid toggles the tile itself
        return item;
    }

    /// <summary>The tile with its pin over the top-right corner: filled in the accent when pinned, an outline when not.</summary>
    private Grid WithPin(UIElement tile, string tag, bool pinned)
    {
        var icon = new FontIcon { FontSize = 10 };
        var pin = new Button
        {
            Content = icon,
            Width = 20,
            Height = 20,
            Padding = new Thickness(0),
            Margin = new Thickness(0, -2, -2, 0),
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Top,
            Background = Theme.B(Theme.Current.Page, 0),
            BorderThickness = new Thickness(0),
        };
        void Show()
        {
            icon.Glyph = pinned ? "\uE841" : "\uE718";
            icon.Foreground = Theme.B(pinned ? Theme.Current.Accent : Theme.Current.Text3);
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(pin, pinned ? "Unpin" : "Pin");
        }
        Show();
        pin.Tapped += (_, e) => e.Handled = true; // not a pick of the tile
        pin.Click += (_, _) =>
        {
            pinned = !pinned;
            Show();
            PinChanged?.Invoke(tag, pinned);
        };
        return new Grid { Children = { tile, pin } };
    }
}
