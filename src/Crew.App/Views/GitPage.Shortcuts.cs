using Crew.App.Services;
using Crew.Core.Git;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using static Crew.App.Views.WindowHelpers;

namespace Crew.App.Views;

/// <summary>
/// The repository shortcuts: four squares under the repository block. An empty one is dashed with a +: a click lists
/// the repositories, and the one picked fills it (its colour, its initials, its name). A filled one opens its
/// repository in one click; right-click changes or removes it. Saved in Settings (GitShortcuts). Each square is built
/// once and changed in place.
/// </summary>
internal sealed partial class GitPage
{
    private readonly Slot[] _slots = new Slot[QuickSwitch.GridSize];
    private readonly SearchPicker _slotPicker = new("\uE8B7", "Repositories") { GroupInLabel = false, FixedWidth = 420, MoreGlyph = "\uE710", MoreCloses = true };
    private int _slotEditing = -1;

    // Each square owns its brushes (painted once): a change of repository changes their colours in place.
    private sealed record Slot(Button Button, Rectangle Dashes, FontIcon Plus, Grid Filled, TextBlock Letters, TextBlock Label,
        SolidColorBrush Bg, SolidColorBrush BgHover, SolidColorBrush Edge, SolidColorBrush EdgeHover);

    private FrameworkElement ShortcutsRow()
    {
        var row = new Grid { ColumnSpacing = 8, Margin = new Thickness(12, 12, 12, 0), Height = 48 };
        for (var i = 0; i < _slots.Length; i++)
        {
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            var slot = _slots[i] = BuildSlot(i);
            Grid.SetColumn(slot.Button, i);
            row.Children.Add(slot.Button);
        }
        _slotPicker.More = ("Add project", App.AddProject);
        _slotPicker.Changed += path =>
        {
            if (_slotEditing < 0) return;
            var slots = Shortcuts().ToArray();
            slots[_slotEditing] = path;
            _host.SaveGitShortcuts(slots);
            ShowShortcuts();
        };
        _slotPicker.Closed += () => _slotEditing = -1;
        ShowShortcuts();
        return row;
    }

    private Slot BuildSlot(int i)
    {
        var p = Theme.Current;
        var dashes = new Rectangle
        {
            RadiusX = 8,
            RadiusY = 8,
            StrokeThickness = 1,
            StrokeDashArray = [4, 3],
            Stroke = Theme.B(p.Border),
            IsHitTestVisible = false,
        };
        var plus = new FontIcon { Glyph = "\uE710", FontSize = 12, Foreground = Theme.B(p.Text3), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        var letters = new TextBlock { FontSize = 13, FontWeight = Microsoft.UI.Text.FontWeights.Bold, HorizontalAlignment = HorizontalAlignment.Center };
        var label = new TextBlock { FontSize = 10, HorizontalAlignment = HorizontalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, MaxLines = 1 };
        var filled = new Grid { RowSpacing = 0, VerticalAlignment = VerticalAlignment.Center, Children = { new StackPanel { Spacing = 0, Children = { letters, label } } } };
        var button = new Button
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            VerticalContentAlignment = VerticalAlignment.Stretch,
            Padding = new Thickness(4, 2, 4, 2),
            CornerRadius = new CornerRadius(8),
            BorderThickness = new Thickness(1),
            Content = new Grid { Children = { dashes, plus, filled } },
        };
        SolidColorBrush bg = new(), bgHover = new(), edge = new(), edgeHover = new();
        Paint(button, bg, bgHover, bgHover, Theme.B(p.Text1), Theme.B(p.Text1), edge, edgeHover);
        button.Click += (_, _) =>
        {
            var path = Shortcuts()[i];
            if (path.Length == 0) PickSlot(i, button);
            else if (!string.Equals(path, _repo, StringComparison.OrdinalIgnoreCase)) _ = OpenRepoLoggedAsync(path);
        };
        button.RightTapped += (_, e) =>
        {
            if (Shortcuts()[i].Length == 0) return;
            e.Handled = true;
            var menu = new MenuFlyout();
            menu.Items.Add(MenuItem("Change", "\uE70F", () => PickSlot(i, button)));
            menu.Items.Add(MenuItem("Remove", "\uE711", () =>
            {
                var slots = Shortcuts().ToArray();
                slots[i] = "";
                _host.SaveGitShortcuts(slots);
                ShowShortcuts();
            }));
            menu.ShowAt(button, e.GetPosition(button));
        };
        return new Slot(button, dashes, plus, filled, letters, label, bg, bgHover, edge, edgeHover);
    }

    private IReadOnlyList<string> Shortcuts() => QuickSwitch.Slots(_host.Settings.GitShortcuts, _host.Settings.GitRepos());

    /// <summary>Lists the repositories not in a square yet at slot <paramref name="i"/>; the one picked fills it.</summary>
    private void PickSlot(int i, FrameworkElement at)
    {
        _slotEditing = i;
        var taken = Shortcuts().Where((s, j) => j != i && s.Length > 0);
        _slotPicker.Set(RepoChoices(leaveOut: taken), Shortcuts()[i]);
        _slotPicker.OpenAt(at);
    }

    /// <summary>Each square as its slot is now: dashed with a + when empty; else its repository's colour, initials and
    /// name, the open one outlined.</summary>
    private void ShowShortcuts()
    {
        if (_slots[0] is null) return;
        var p = Theme.Current;
        var slots = Shortcuts();
        for (var i = 0; i < _slots.Length; i++)
        {
            var s = _slots[i];
            var path = slots[i];
            var empty = path.Length == 0;
            s.Dashes.Visibility = s.Plus.Visibility = empty ? Visibility.Visible : Visibility.Collapsed;
            s.Filled.Visibility = empty ? Visibility.Collapsed : Visibility.Visible;
            if (empty)
            {
                s.Bg.Color = Theme.B(p.Card, 0).Color;
                s.BgHover.Color = Theme.B(p.Card2).Color;
                s.Edge.Color = s.EdgeHover.Color = Theme.B(p.Card, 0).Color;
                s.Plus.Foreground = Theme.B(p.Text3);
                Hint(s.Button, "Add shortcut");
                continue;
            }
            var name = Name(path);
            var tint = Theme.Project(name);
            var on = string.Equals(path, _repo, StringComparison.OrdinalIgnoreCase);
            s.Letters.Text = QuickSwitch.Initials(name);
            s.Letters.Foreground = Theme.B(Theme.TextOn(tint));
            s.Label.Text = name;
            s.Label.Foreground = Theme.B(on ? p.Text1 : p.Text2);
            s.Bg.Color = Theme.Soft(tint).Color;
            s.BgHover.Color = Theme.B(tint, p.Dark ? (byte)0x48 : (byte)0x36).Color; // a step stronger than Soft on hover
            s.Edge.Color = on ? Theme.B(Theme.TextOn(tint)).Color : Theme.B(p.Card, 0).Color;
            s.EdgeHover.Color = Theme.B(Theme.TextOn(tint)).Color;
            Hint(s.Button, name);
        }
    }
}
