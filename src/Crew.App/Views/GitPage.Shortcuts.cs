using Crew.App.Services;
using Crew.Core.Git;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using static Crew.App.Views.WindowHelpers;

namespace Crew.App.Views;

/// <summary>
/// The repository shortcuts: four squares at the start of the top bar, before the repository block. An empty one is dashed with a +: a click lists
/// the repositories, and the one picked fills it (its colour and initials; a long hover names it). A filled one opens its
/// repository in one click; right-click changes or removes it. Saved in Settings (GitShortcuts). Each square is built
/// once and changed in place.
/// </summary>
internal sealed partial class GitPage
{
    private readonly Slot[] _slots = new Slot[QuickSwitch.GridSize];
    private readonly SearchPicker _slotPicker = new("\uE8B7", "Repositories") { GroupInLabel = false, FixedWidth = 420, MoreGlyph = "\uE710", MoreCloses = true };
    private int _slotEditing = -1;

    // Each square owns its brushes (painted once): a change of repository changes their colours in place.
    private sealed record Slot(Button Button, Rectangle Dashes, FontIcon Plus, Grid Filled, TextBlock Letters,
        SolidColorBrush Bg, SolidColorBrush BgHover, SolidColorBrush Edge, SolidColorBrush EdgeHover);

    private FrameworkElement ShortcutsRow()
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, VerticalAlignment = VerticalAlignment.Center };
        for (var i = 0; i < _slots.Length; i++)
        {
            var slot = _slots[i] = BuildSlot(i);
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
        // A block of the bar like the others: its own divider on the right.
        return new Border
        {
            Padding = new Thickness(14, 0, 14, 0),
            BorderBrush = Theme.B(Theme.Current.Border),
            BorderThickness = new Thickness(0, 0, 1, 0),
            Child = row,
        };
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
        var filled = new Grid { VerticalAlignment = VerticalAlignment.Center, Children = { letters } };
        var button = new Button
        {
            Width = 36,
            Height = 36,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            VerticalContentAlignment = VerticalAlignment.Stretch,
            Padding = new Thickness(0),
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
        return new Slot(button, dashes, plus, filled, letters, bg, bgHover, edge, edgeHover);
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
    /// the open one outlined.</summary>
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
            s.Bg.Color = Theme.Soft(tint).Color;
            s.BgHover.Color = Theme.B(tint, p.Dark ? (byte)0x48 : (byte)0x36).Color; // a step stronger than Soft on hover
            s.Edge.Color = on ? Theme.B(Theme.TextOn(tint)).Color : Theme.B(p.Card, 0).Color;
            s.EdgeHover.Color = Theme.B(Theme.TextOn(tint)).Color;
            Hint(s.Button, name);
        }
    }
}
