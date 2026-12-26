using Crew.App.Services;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.Foundation;
using Windows.System;
using static Crew.App.Views.WindowHelpers;

namespace Crew.App.Views;

/// <summary>
/// Crew's one confirm for an action started in a popup, a flyout or a row (drop a stash, roll back files, delete a
/// thread): no dialog over the window. <see cref="InPlaceAsync"/>: the row or bar that started it swaps, at its own
/// height, for the question, Cancel and the action in the critical colour (under the pointer, where the row's button was:
/// a second click there does it, but not the second half of a double-click), so nothing around it moves. <see cref="AtAsync"/>: from a menu, which closes on its
/// click, the same question in a small light flyout at the row, with what it acts on folded by <see cref="ShowMore"/>
/// when long. Esc, Cancel or a click anywhere else answers no. Only a confirm for something started from a whole page,
/// with nothing open over it, stays a dialog (<see cref="WindowHelpers.ConfirmAsync"/>).
/// </summary>
internal static class InlineConfirm
{
    /// <summary>A click this soon after the one that asked is the same double-click, not an answer.</summary>
    private const int DoubleClickMs = 250;

    /// <summary>The lines of a list shown before Show more.</summary>
    private const int Folded = 5;

    /// <summary>
    /// Asks in place of <paramref name="host"/>'s content (a row, a header): true when <paramref name="yes"/> was
    /// clicked. The content comes back as it was either way, and when the popup it's in closes.
    /// </summary>
    public static Task<bool> InPlaceAsync(Border host, string question, string yes, string glyph = "\uE74D")
    {
        var done = new TaskCompletionSource<bool>();
        if (host.Child is Grid { Tag: InlineTag }) { done.SetResult(false); return done.Task; } // asking already
        var was = host.Child;
        var height = (was as FrameworkElement)?.ActualHeight ?? 0;
        var p = Theme.Current;
        var text = new TextBlock
        {
            Text = question,
            FontSize = 13,
            FontWeight = FontWeights.SemiBold,
            Foreground = Theme.B(p.Text1),
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center,
        };
        Hint(text, question);
        var (go, cancel) = Buttons(yes, glyph, small: true);
        var bar = new Grid { Tag = InlineTag, ColumnSpacing = 6, MinHeight = 28 };
        if (height > 0) bar.Height = height;
        // The content's own padding kept, so the question starts where its text did.
        bar.Padding = was switch { Grid g => g.Padding, StackPanel sp => sp.Padding, Border b => b.Padding, _ => default };
        bar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        bar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        bar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(cancel, 1);
        Grid.SetColumn(go, 2);
        bar.Children.Add(text);
        bar.Children.Add(cancel);
        bar.Children.Add(go);

        UIElement? top = null;
        PointerEventHandler? outside = null;
        var ended = false;
        void End(bool answer)
        {
            if (ended) return;
            ended = true;
            if (top is not null && outside is not null) top.RemoveHandler(UIElement.PointerPressedEvent, outside);
            if (ReferenceEquals(host.Child, bar)) host.Child = was;
            done.TrySetResult(answer);
        }
        var asked = Environment.TickCount64;
        go.Click += (_, _) => { if (Environment.TickCount64 - asked > DoubleClickMs) End(true); };
        cancel.Click += (_, _) => End(false);
        bar.PreviewKeyDown += (_, e) =>
        {
            if (e.Key != VirtualKey.Escape) return;
            e.Handled = true; // the question goes, not the popup it's in
            End(false);
        };
        bar.Loaded += (_, _) =>
        {
            // A click anywhere but the question answers no: watched at the top of the tree it's in (the window, or the
            // popup's content), clicks taken by other controls too.
            top = Top(bar);
            outside = (_, e) => { if (!Within(e.OriginalSource as DependencyObject, bar)) End(false); };
            top?.AddHandler(UIElement.PointerPressedEvent, outside, handledEventsToo: true);
            go.Focus(FocusState.Programmatic);
        };
        bar.Unloaded += (_, _) => End(false); // the popup closed, or the row went
        host.Child = bar;
        return done.Task;
    }

    /// <summary>
    /// Asks in a small light flyout at <paramref name="at"/> (at <paramref name="where"/> in it, the right-click's
    /// place): the question, a line on what happens (<paramref name="note"/>), what it acts on (<paramref name="items"/>,
    /// past five folded by Show more), anything else the caller needs (<paramref name="extra"/>: a box to tick), then
    /// the action and Cancel. True when <paramref name="yes"/> was clicked. Enter answers yes, unless
    /// <paramref name="focusYes"/> is false (Cancel has the focus: deleting branches whose commits would be lost). The
    /// action is in the critical colour; <paramref name="danger"/> false: the accent's, for one that loses nothing (Merge).
    /// </summary>
    public static Task<bool> AtAsync(FrameworkElement at, string question, string yes, string? note = null, IReadOnlyList<string>? items = null,
        UIElement? extra = null, Point? where = null, string glyph = "\uE74D", bool focusYes = true, bool danger = true)
    {
        var done = new TaskCompletionSource<bool>();
        var p = Theme.Current;
        var panel = new StackPanel { Spacing = 8, Width = 340 };
        panel.Children.Add(new TextBlock { Text = question, FontSize = 14, FontWeight = FontWeights.SemiBold, Foreground = Theme.B(p.Text1), TextWrapping = TextWrapping.Wrap });
        if (note is { Length: > 0 }) panel.Children.Add(new TextBlock { Text = note, FontSize = 12.5, Foreground = Theme.B(p.Text2), TextWrapping = TextWrapping.Wrap });
        if (items is { Count: > 0 }) panel.Children.Add(List(items));
        if (extra is not null) panel.Children.Add(extra);
        var (go, cancel) = Buttons(yes, glyph, small: false, danger);
        panel.Children.Add(new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 4, 0, 0),
            Children = { go, cancel },
        });
        var flyout = new Flyout
        {
            Content = panel,
            Placement = FlyoutPlacementMode.BottomEdgeAlignedLeft,
            FlyoutPresenterStyle = new Style(typeof(FlyoutPresenter))
            {
                BasedOn = FlyoutBase(),
                Setters = { new Setter(Control.PaddingProperty, new Thickness(16, 14, 16, 14)) },
            },
        };
        go.Click += (_, _) =>
        {
            done.TrySetResult(true);
            flyout.Hide();
        };
        cancel.Click += (_, _) => flyout.Hide();
        flyout.Opened += (_, _) => (focusYes ? go : cancel).Focus(FocusState.Programmatic);
        flyout.Closed += (_, _) => done.TrySetResult(false); // Esc, or a click elsewhere
        try
        {
            if (where is { } point) flyout.ShowAt(at, new FlyoutShowOptions { Position = point, Placement = FlyoutPlacementMode.BottomEdgeAlignedLeft });
            else flyout.ShowAt(at);
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or System.Runtime.InteropServices.COMException)
        {
            // The row it was asked at went from the screen meanwhile: nothing is done.
            Log.Write("inline confirm: " + ex.Message);
            done.TrySetResult(false);
        }
        return done.Task;
    }

    private const string InlineTag = "crew-inline-confirm";

    /// <summary>The action (critical colour, or the accent's) and Cancel; small: a row's height.</summary>
    private static (Button Go, Button Cancel) Buttons(string yes, string glyph, bool small, bool danger = true)
    {
        var go = danger ? CrewButton(glyph, yes, danger: true) : CrewButton(glyph, yes, primary: true);
        var cancel = CrewButton("\uE711", "Cancel", text: true);
        foreach (var b in new[] { go, cancel })
        {
            b.VerticalAlignment = VerticalAlignment.Center;
            if (!small) continue;
            b.MinHeight = 0;
            b.Height = 28;
            b.Padding = new Thickness(10, 0, 10, 0);
        }
        return (go, cancel);
    }

    /// <summary>What it acts on, one line each, past <see cref="Folded"/> folded under Show more.</summary>
    private static StackPanel List(IReadOnlyList<string> items)
    {
        var p = Theme.Current;
        var lines = new StackPanel { Spacing = 2 };
        foreach (var item in items)
        {
            var line = new TextBlock { Text = item, FontSize = 12.5, Foreground = Theme.B(p.Text2), TextTrimming = TextTrimming.CharacterEllipsis };
            Hint(line, item);
            lines.Children.Add(line);
        }
        var box = new StackPanel { Spacing = 2, Children = { lines } };
        if (items.Count <= Folded + 1) return box; // one more line costs less than a button
        void Fold(bool open)
        {
            for (var i = Folded; i < lines.Children.Count; i++) lines.Children[i].Visibility = open ? Visibility.Visible : Visibility.Collapsed;
        }
        var more = new ShowMore(lines) { Long = true };
        more.Toggled += Fold;
        Fold(false);
        box.Children.Add(more.Button);
        return box;
    }

    private static UIElement? Top(DependencyObject from)
    {
        UIElement? top = null;
        for (var n = from; n is not null; n = VisualTreeHelper.GetParent(n))
            if (n is UIElement e) top = e;
        return top;
    }

    private static bool Within(DependencyObject? node, DependencyObject ancestor)
    {
        for (var n = node; n is not null; n = VisualTreeHelper.GetParent(n))
            if (ReferenceEquals(n, ancestor)) return true;
        return false;
    }
}
