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
/// repository in one click; right-click changes or removes it; dragged onto another square, the two change places. Saved in Settings (GitShortcuts). Each square is built
/// once and changed in place.
/// </summary>
internal sealed partial class GitPage
{
    private readonly Slot[] _slots = new Slot[QuickSwitch.GridSize];
    private readonly RepoDropdown _slotPicker = new() { Empty = "Every project has a shortcut." };
    private int _slotEditing = -1;
    // A square is being dragged, or was a moment ago: letting it go isn't a click on it.
    private bool _slotDragging;
    private long _slotDropped = -1000;

    // Each square owns its brushes (painted once): a change of repository changes their colours in place.
    private sealed record Slot(Button Button, Rectangle Dashes, FontIcon Plus, Grid Filled, TextBlock Letters, Border Link,
        SolidColorBrush Bg, SolidColorBrush BgHover, SolidColorBrush Edge, SolidColorBrush EdgeHover);

    private FrameworkElement ShortcutsRow()
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, VerticalAlignment = VerticalAlignment.Center };
        for (var i = 0; i < _slots.Length; i++)
        {
            var slot = _slots[i] = BuildSlot(i);
            row.Children.Add(DragCell(row, i));
        }
        _slotPicker.Add += App.AddProject;
        _slotPicker.Link += () => _ = LinkIntoSlotAsync(_slotEditing);
        _slotPicker.Picked += path =>
        {
            var slots = Shortcuts().ToArray();
            slots[_slotEditing] = path;
            _host.SaveGitShortcuts(slots);
            ShowShortcuts();
        };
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

    /// <summary>
    /// A square in a cell of its own, so it can be dragged (as the sidebar's pinned tabs): past a few pixels it follows the
    /// pointer, and the square under it moves to where it came from; dropped, the two have changed places. Without a drag
    /// it's a click.
    /// </summary>
    private Grid DragCell(StackPanel row, int i)
    {
        var shift = new TranslateTransform();
        var cell = new Grid { Children = { _slots[i].Button }, RenderTransform = shift };
        double? startX = null;
        var dragging = false;
        double Step() => cell.ActualWidth + row.Spacing;
        int Target() => Math.Clamp(i + (int)Math.Round(shift.X / Step()), 0, _slots.Length - 1);

        void Move(double by)
        {
            if (!dragging)
            {
                dragging = _slotDragging = true;
                Canvas.SetZIndex(cell, 1);
            }
            shift.X = Math.Clamp(by, -i * Step(), (_slots.Length - 1 - i) * Step());
            var to = Target();
            for (var j = 0; j < row.Children.Count; j++)
                if (j != i && row.Children[j].RenderTransform is TranslateTransform other) other.X = j == to ? (i - j) * Step() : 0;
        }

        void Finish(bool drop)
        {
            startX = null;
            if (!dragging) return;
            dragging = _slotDragging = false;
            _slotDropped = Environment.TickCount64;
            var to = Target();
            Canvas.SetZIndex(cell, 0);
            foreach (var c in row.Children)
                if (c.RenderTransform is TranslateTransform moved) moved.X = 0;
            if (!drop || to == i) return;
            var slots = Shortcuts().ToArray();
            (slots[i], slots[to]) = (slots[to], slots[i]);
            _host.SaveGitShortcuts(slots);
            ShowShortcuts();
        }

        // The button takes these as its own, so they're heard after it.
        void On(RoutedEvent what, Action<Microsoft.UI.Xaml.Input.PointerRoutedEventArgs> then) =>
            cell.AddHandler(what, new Microsoft.UI.Xaml.Input.PointerEventHandler((_, e) => then(e)), handledEventsToo: true);
        On(UIElement.PointerPressedEvent, e =>
        {
            if (Shortcuts()[i].Length > 0 && e.GetCurrentPoint(cell).Properties.IsLeftButtonPressed) startX = e.GetCurrentPoint(row).Position.X;
        });
        On(UIElement.PointerMovedEvent, e =>
        {
            if (startX is not { } x0) return;
            var by = e.GetCurrentPoint(row).Position.X - x0;
            if (!dragging)
            {
                if (Math.Abs(by) < 6) return;
                cell.CapturePointer(e.Pointer); // from the button: no click when it's let go
            }
            Move(by);
        });
        On(UIElement.PointerReleasedEvent, e =>
        {
            var held = dragging;
            Finish(drop: true);
            if (held) cell.ReleasePointerCapture(e.Pointer);
        });
        // Let go, the button gives the pointer up before the release is heard here, so this is the drop. The same event as
        // the drag starts is only the button handing the pointer to the cell.
        On(UIElement.PointerCaptureLostEvent, _ =>
        {
            if (cell.PointerCaptures is { Count: > 0 }) return;
            Finish(drop: true);
        });
        cell.PointerCanceled += (_, _) => Finish(drop: false);
#if CREW_TEST
        ResizeGrip.Drags.AddOrUpdate(_slots[i].Button, by => { Move(by); Finish(drop: true); });
#endif
        return cell;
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
        // A linked project's square: a small link in its corner.
        var link2 = new Border
        {
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Bottom,
            Margin = new Thickness(0, 0, 2, 2),
            Visibility = Visibility.Collapsed,
            IsHitTestVisible = false,
            Child = new FontIcon { Glyph = "\uE71B", FontSize = 8, Foreground = Theme.B(p.Text1) },
        };
        var button = new Button
        {
            Width = 36,
            Height = 36,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            VerticalContentAlignment = VerticalAlignment.Stretch,
            Padding = new Thickness(0),
            CornerRadius = new CornerRadius(8),
            BorderThickness = new Thickness(1),
            Content = new Grid { Children = { dashes, plus, filled, link2 } },
        };
        SolidColorBrush bg = new(), bgHover = new(), edge = new(), edgeHover = new();
        Paint(button, bg, bgHover, bgHover, Theme.B(p.Text1), Theme.B(p.Text1), edge, edgeHover);
        button.Click += (_, _) =>
        {
            if (_slotDragging || Environment.TickCount64 - _slotDropped < 300) return;
            var path = Shortcuts()[i];
            if (path.Length == 0) PickSlot(i, button);
            else if (!Shown(path)) _ = OpenTagAsync(path);
        };
        button.RightTapped += (_, e) =>
        {
            if (Shortcuts()[i].Length == 0) return;
            e.Handled = true;
            var menu = new MenuFlyout();
            if (LinkOf(Shortcuts()[i]) is { } link)
            {
                menu.Items.Add(MenuItem("Run all", "\uE768", () => _ = OpenAndRunAsync(link)));
                menu.Items.Add(MenuItem("Stop all", "\uE71A", () => _ = StopRunsAsync(link.Repos), enabled: link.Repos.Any(r => RunningOf(r) is not null)));
                menu.Items.Add(new MenuFlyoutSeparator());
                var one = new MenuFlyoutSubItem { Text = "Open one repo", Icon = new FontIcon { Glyph = "\uE8A7" } };
                foreach (var r in link.Repos) one.Items.Add(MenuItem(Name(r), () => _ = OpenAloneAsync(r)));
                menu.Items.Add(one);
                menu.Items.Add(MenuItem("Edit link", "\uE71B", () => _ = LinkDialogAsync(link)));
                menu.Items.Add(new MenuFlyoutSeparator());
            }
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
        return new Slot(button, dashes, plus, filled, letters, link2, bg, bgHover, edge, edgeHover);
    }

    private IReadOnlyList<string> Shortcuts() => QuickSwitch.Slots(_host.Settings.GitShortcuts, [.. _host.Settings.GitRepos(), .. Links().Select(l => l.Tag)]);

    /// <summary>The square of what's open: the linked project, or the repository on its own.</summary>
    private bool Shown(string slot) => _link is { } l ? slot == l.Tag : string.Equals(slot, _repo, StringComparison.OrdinalIgnoreCase);


    /// <summary>Link repos from a square: the new linked project fills it and opens; squares of its repositories stay.</summary>
    private async Task LinkIntoSlotAsync(int slot)
    {
        if (await LinkDialogAsync(null) is not { } link) return;
        var slots = Shortcuts().ToArray();
        slots[slot] = link.Tag;
        _host.SaveGitShortcuts(slots);
        ShowShortcuts();
        await OpenLinkAsync(link);
    }

    /// <summary>Lists the repositories not in a square yet at slot <paramref name="i"/>; the one picked fills it.</summary>
    private void PickSlot(int i, FrameworkElement at)
    {
        _slotEditing = i;
        var taken = Shortcuts().Where((s, j) => j != i && s.Length > 0);
        _slotPicker.Set(RepoChoices(Shortcuts()[i], taken), CanLink);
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
                s.Link.Visibility = Visibility.Collapsed;
                s.Bg.Color = Theme.B(p.Card, 0).Color;
                s.BgHover.Color = Theme.B(p.Card2).Color;
                s.Edge.Color = s.EdgeHover.Color = Theme.B(p.Card, 0).Color;
                s.Plus.Foreground = Theme.B(p.Text3);
                Hint(s.Button, "Add shortcut");
                Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(s.Button, "Add shortcut");
                continue;
            }
            var link = LinkOf(path);
            var name = link?.Name ?? Name(path);
            var tint = Theme.Project(name);
            var on = Shown(path);
            s.Letters.Text = QuickSwitch.Initials(name);
            s.Letters.Foreground = Theme.B(Theme.TextOn(tint));
            s.Bg.Color = Theme.Soft(tint).Color;
            s.BgHover.Color = Theme.B(tint, p.Dark ? (byte)0x48 : (byte)0x36).Color; // a step stronger than Soft on hover
            s.Edge.Color = on ? Theme.B(Theme.TextOn(tint)).Color : Theme.B(p.Card, 0).Color;
            s.EdgeHover.Color = Theme.B(Theme.TextOn(tint)).Color;
            s.Link.Visibility = link is null ? Visibility.Collapsed : Visibility.Visible;
            Hint(s.Button, name);
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(s.Button, name);
        }
    }
}
