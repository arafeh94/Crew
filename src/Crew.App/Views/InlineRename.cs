using Crew.App.Services;
using Crew.Core.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.System;
using static Crew.App.Views.WindowHelpers;

namespace Crew.App.Views;

/// <summary>
/// Renaming in place, as in VS Code's and PyCharm's trees: the name a row shows turns into a text box in the same spot,
/// in the same font and size, with the name picked (a file's without its extension, <see cref="InPlaceName.Pick"/>).
/// Enter or a click away keeps the new name, Esc puts the old one back; an empty or unchanged name changes nothing. A
/// name that won't do, or a rename that failed, says why in one toast: after Enter the box stays open with the text, to
/// fix it; after a click away (the focus gone elsewhere) the old name comes back, and the focus stays where it went.
/// The one rename for anything shown in a list or tree (the Git tab's Files, Pull Requests' saved filters);
/// Files' New file and New folder make the item first, then name it here. <see cref="NameBox"/> asks for a name where
/// there's no row yet (New branch, Save view).
/// </summary>
internal sealed class InlineRename
{
    /// <summary>How far the box reaches left of the name (its border and padding): its text starts where the name's did.</summary>
    private const double Inset = 5;
    /// <summary>How far it reaches above and below: the row keeps its height.</summary>
    private const double Rise = 3;

    private readonly TextBlock _label;
    private readonly Panel _host;
    private readonly TextBox _box;
    private readonly string _was;
    private readonly bool _keepExtension;
    private readonly Func<string, Task<bool>> _commit;
    private readonly Func<string, string?>? _problem;
    private readonly Control? _focusAfter;
    private readonly SolidColorBrush _edge;
    private readonly double _opacity;
    private readonly PointerEventHandler _pressedAnywhere;
    private UIElement? _window;
    private Microsoft.UI.Dispatching.DispatcherQueueTimer? _focusing;
    private bool _busy, _over, _focused;

    /// <summary>The box closed: renamed, left as it was, or cancelled.</summary>
    public event Action? Ended;

    /// <summary>
    /// Turns <paramref name="label"/> (a row's name, in a panel) into the box. <paramref name="commit"/> gets the new name
    /// (trimmed, not empty, not the old one, and fine by <paramref name="problem"/>) and renames: true when it's done,
    /// false when it couldn't (it said why). <paramref name="keepExtension"/>: a file's name, picked up to its
    /// extension. <paramref name="focusAfter"/> takes the focus back from the box (Enter, Esc). <paramref name="name"/>:
    /// the name to edit when the label shows more (a folder row "src/app" folded into one: app). Null when the label isn't
    /// in a panel.
    /// </summary>
    public static InlineRename? Start(TextBlock label, Func<string, Task<bool>> commit, bool keepExtension = false,
        Func<string, string?>? problem = null, Control? focusAfter = null, string? name = null) =>
        label.Parent is Panel host ? new InlineRename(label, host, name ?? label.Text, commit, keepExtension, problem, focusAfter) : null;

    private InlineRename(TextBlock label, Panel host, string name, Func<string, Task<bool>> commit, bool keepExtension, Func<string, string?>? problem, Control? focusAfter)
    {
        (_label, _host, _was, _commit, _keepExtension, _problem, _focusAfter) = (label, host, name, commit, keepExtension, problem, focusAfter);
        var p = Theme.Current;
        _edge = Theme.B(p.Accent);
        _box = new TextBox
        {
            Text = _was,
            FontSize = label.FontSize,
            FontFamily = label.FontFamily,
            FontWeight = label.FontWeight,
            CharacterSpacing = label.CharacterSpacing,
            MinWidth = 0,
            MinHeight = 0,
            BorderThickness = new Thickness(1),
            Padding = new Thickness(Inset - 1, Rise - 2, Inset - 1, Rise - 2),
            Margin = new Thickness(label.Margin.Left - Inset, label.Margin.Top - Rise, label.Margin.Right, label.Margin.Bottom - Rise),
            CornerRadius = new CornerRadius(4),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Center,
            IsSpellCheckEnabled = false,
            IsTextPredictionEnabled = false,
            // No Cut / Copy / Paste menu (the keys do it): opening it took the focus, and that kept the name.
            ContextFlyout = null,
            SelectionFlyout = null,
        };
        AutomationProperties.SetName(_box, "Name");
        _box.Tag = Mark;
        // The theme's colours in every state (WinUI's own focused look would draw over them), the border in the accent.
        var back = Theme.B(p.Card);
        var ink = Theme.B(p.Text1);
        foreach (var key in new[] { "TextControlBorderBrush", "TextControlBorderBrushPointerOver", "TextControlBorderBrushFocused" }) _box.Resources[key] = _edge;
        foreach (var key in new[] { "TextControlBackground", "TextControlBackgroundPointerOver", "TextControlBackgroundFocused" }) _box.Resources[key] = back;
        foreach (var key in new[] { "TextControlForeground", "TextControlForegroundPointerOver", "TextControlForegroundFocused" }) _box.Resources[key] = ink;
        _box.Resources["TextControlBorderThemeThicknessFocused"] = new Thickness(1);
        Grid.SetRow(_box, Grid.GetRow(label));
        Grid.SetColumn(_box, Grid.GetColumn(label));
        Grid.SetRowSpan(_box, Grid.GetRowSpan(label));
        Grid.SetColumnSpan(_box, Grid.GetColumnSpan(label));

        // The row under the box keeps its clicks, menu and drag to itself: a click in the box is the box's.
        _box.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler((_, e) => e.Handled = true), true);
        _box.AddHandler(UIElement.PointerReleasedEvent, new PointerEventHandler((_, e) => e.Handled = true), true);
        _box.AddHandler(UIElement.PointerMovedEvent, new PointerEventHandler((_, e) => e.Handled = true), true);
        _box.AddHandler(UIElement.TappedEvent, new TappedEventHandler((_, e) => e.Handled = true), true);
        _box.AddHandler(UIElement.DoubleTappedEvent, new DoubleTappedEventHandler((_, e) => e.Handled = true), true);
        _box.AddHandler(UIElement.RightTappedEvent, new RightTappedEventHandler((_, e) => e.Handled = true), true);
        _box.KeyDown += Key;
        _box.TextChanged += (_, _) => Paint();
        _box.Loaded += (_, _) => HideOwnClear(_box);
        _box.GotFocus += (_, _) =>
        {
            HideOwnClear(_box);
            if (_focused) return;
            _focused = true;
            // A click anywhere else ends it too, also on something that takes no focus (a row, the page).
            _window = _box.XamlRoot?.Content;
            _window?.AddHandler(UIElement.PointerPressedEvent, _pressedAnywhere, true);
        };
        // After the event that closes the box: taking the box (and with it a list's rows) off the page while WinUI still
        // routes a press or a key through them crashes inside WinUI.
        _box.LostFocus += (_, _) => { if (_focused) AfterPointerEvent(() => { if (_box.FocusState == FocusState.Unfocused) _ = Commit(byKey: false); }); };
        _pressedAnywhere = (_, e) => { if (!In(e.OriginalSource as DependencyObject)) AfterPointerEvent(() => _ = Commit(byKey: false)); };

        _opacity = label.Opacity;
        label.Opacity = 0; // keeps its place: the row doesn't change height or width
        host.Children.Insert(host.Children.IndexOf(label) + 1, _box);
        FocusSoon();
    }

    /// <summary>Closes the box and leaves the name as it was (its row's file is gone, another rename started).</summary>
    public void Cancel() => Close();

    /// <summary>Marks a rename box (its <see cref="FrameworkElement.Tag"/>), for <see cref="IsBox"/>.</summary>
    private static readonly object Mark = new();

    /// <summary>
    /// A key or pointer event comes from a rename box, or from inside one: a page's own keys (Ctrl+N's New file) leave a
    /// name being typed alone.
    /// </summary>
    public static bool IsBox(object? source)
    {
        for (var d = source as DependencyObject; d is not null; d = VisualTreeHelper.GetParent(d))
            if (d is TextBox { Tag: var tag } && ReferenceEquals(tag, Mark)) return true;
        return false;
    }

    private void Key(object sender, KeyRoutedEventArgs e)
    {
        switch (e.Key)
        {
            case VirtualKey.Enter: AfterPointerEvent(() => _ = Commit(byKey: true)); break;
            case VirtualKey.Escape: AfterPointerEvent(() => { if (!_busy) Close(); }); break;
            case VirtualKey.Tab: return; // on to the next control: a click away
        }
        e.Handled = true; // the row, its list and the page don't act on the keys of a name being typed
    }

    /// <summary>The border says while typing that a name won't do (the toast says why at Enter).</summary>
    private void Paint()
    {
        var name = _box.Text.Trim();
        var bad = name.Length > 0 && name != _was && _problem?.Invoke(name) is not null;
        _edge.Color = Theme.B(bad ? Theme.Current.Critical : Theme.Current.Accent).Color;
    }

    /// <param name="byKey">Enter: a name that won't do keeps the box open. Else a click away (it also moves the focus,
    /// which comes here a second time and finds the box closed: one toast): the old name comes back.</param>
    private async Task Commit(bool byKey)
    {
        if (_over || _busy) return;
        if (InPlaceName.Typed(_was, _box.Text) is not { } name) { Close(); return; }
        if (_problem?.Invoke(name) is { } why)
        {
            Toast(_label, why, error: true);
            if (!byKey) Close();
            return;
        }
        _busy = true;
        bool done;
        try { done = await _commit(name); }
        finally { _busy = false; }
        if (_over) return; // closed meanwhile: its row went
        if (!done)
        {
            // The commit said why. Kept open only for Enter with the focus still in the box (not clicked away meanwhile).
            if (!byKey || _box.FocusState == FocusState.Unfocused) Close();
            return;
        }
        // Shown at once (a folded folder row keeps the folders before it); the list's next read gives the row its new path.
        _label.Text = _label.Text.EndsWith(_was, StringComparison.Ordinal) ? _label.Text[..^_was.Length] + name : name;
        Close();
    }

    private void Close()
    {
        if (_over) return;
        _over = true;
        _focusing?.Stop();
        _window?.RemoveHandler(UIElement.PointerPressedEvent, _pressedAnywhere);
        // Taking a focused element away sends the focus anywhere: back to the list (after Enter, Esc, or a click on
        // something that takes no focus).
        if (_box.FocusState != FocusState.Unfocused) _focusAfter?.Focus(FocusState.Programmatic);
        _host.Children.Remove(_box);
        _label.Opacity = _opacity;
        Ended?.Invoke();
    }

    /// <summary>
    /// Focuses the box with the name's part picked, once it's on the page and the menu that started the rename has closed
    /// (a closing menu gives the focus back to where it was, which would close the box at once).
    /// </summary>
    private void FocusSoon()
    {
        _focusing?.Stop();
        var tries = 0;
        var timer = _focusing = _box.DispatcherQueue.CreateTimer();
        timer.Interval = TimeSpan.FromMilliseconds(30);
        timer.IsRepeating = true;
        timer.Tick += (t, _) =>
        {
            if (_over || t != _focusing) { t.Stop(); return; }
            tries++;
            if (!_box.IsLoaded || (tries < 10 && RedrawHold.DropdownOpen(_box.XamlRoot)))
            {
                if (tries > 60) { t.Stop(); Close(); } // never came on the page
                return;
            }
            t.Stop();
            if (!_box.Focus(FocusState.Programmatic)) { Close(); return; }
            var (start, length) = InPlaceName.Pick(_box.Text, _keepExtension);
            _box.Select(start, Math.Min(length, _box.Text.Length - start));
        };
        timer.Start();
    }

    private bool In(DependencyObject? d)
    {
        for (; d is not null; d = VisualTreeHelper.GetParent(d))
            if (ReferenceEquals(d, _box)) return true;
        return false;
    }
}
