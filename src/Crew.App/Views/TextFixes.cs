using Crew.App.Services;
using Crew.Core.Text;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.Foundation;
using Windows.System;
using Windows.UI.Core;

namespace Crew.App.Views;

/// <summary>
/// Alt+Enter in any of Crew's text boxes: what can be done at the caret, in a menu under it, as in PyCharm. For a word
/// people write (not code: <see cref="Words.IsProse"/>), Windows' spelling fixes and Add to dictionary. The diff
/// view's comment boxes and the Git tab's Files offer the same from the page (MonacoDiffView.AnswerFixes), with imports
/// for code.
/// </summary>
public static class TextFixes
{
    /// <summary>Watches a window's keys: its content, and the layer dialogs and popups show in when it can be reached.</summary>
    public static void Attach(FrameworkElement content)
    {
        content.AddHandler(UIElement.PreviewKeyDownEvent, new KeyEventHandler(OnKey), false);
        content.Loaded += (_, _) =>
        {
            // The window's top element holds the content and the popup layer: dialogs' boxes too.
            DependencyObject top = content;
            while (VisualTreeHelper.GetParent(top) is { } up) top = up;
            if (top != content && top is UIElement root) root.AddHandler(UIElement.PreviewKeyDownEvent, new KeyEventHandler(OnKey), false);
        };
    }

    private static void OnKey(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key != VirtualKey.Enter || !InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Menu).HasFlag(CoreVirtualKeyStates.Down)) return;
        if (sender is not UIElement { XamlRoot: { } root } || FocusManager.GetFocusedElement(root) is not TextBox box) return;
        e.Handled = true; // here first: the box doesn't take it as Enter
        _ = ShowAsync(box);
    }

    /// <summary>The menu for the box's caret.</summary>
    public static async Task ShowAsync(TextBox box)
    {
        var (text, caret) = (box.Text, box.SelectionStart);
        var menu = new MenuFlyout();
        if (Words.At(text, caret) is { } span && Words.IsProse(text, span))
        {
            var word = span.Of(text);
            var fixes = await Spelling.SuggestAsync(word);
            if (box.Text != text || box.FocusState == FocusState.Unfocused) return; // typed on, or left, meanwhile
            if (fixes is not null)
            {
                foreach (var fix in fixes)
                    menu.Items.Add(Item(fix, "\uE8AC", () =>
                    {
                        box.Select(span.Start, span.Length);
                        box.SelectedText = fix; // through the box, so Ctrl+Z takes it back
                        box.Select(span.Start + fix.Length, 0);
                    }));
                if (fixes.Count > 0) menu.Items.Add(new MenuFlyoutSeparator());
                menu.Items.Add(Item($"Add \u201C{word}\u201D to dictionary", "\uE82D", () => _ = Spelling.AddAsync(word)));
            }
        }
        if (menu.Items.Count == 0) menu.Items.Add(new MenuFlyoutItem { Text = "Nothing to fix here", IsEnabled = false });
        menu.ShowAt(box, new FlyoutShowOptions { Position = Under(box, text, caret), ShowMode = FlyoutShowMode.Standard });
    }

    private static MenuFlyoutItem Item(string text, string glyph, Action run)
    {
        var item = new MenuFlyoutItem { Text = text, Icon = new FontIcon { Glyph = glyph } };
        item.Click += (_, _) => run();
        return item;
    }

    /// <summary>Just under the caret, in the box's coordinates.</summary>
    internal static Point Under(TextBox box, string text, int caret)
    {
        if (text.Length == 0) return new Point(8, box.ActualHeight);
        try
        {
            var atEnd = caret >= text.Length;
            var rect = box.GetRectFromCharacterIndex(atEnd ? text.Length - 1 : caret, atEnd);
            return new Point(rect.X, rect.Bottom + 2);
        }
        catch (ArgumentException) { return new Point(8, box.ActualHeight); }
    }
}
