using Crew.Core.Issues;
using Crew.Core.Settings;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Windows.System;
using static Crew.App.Views.WindowHelpers;

namespace Crew.App.Views;

/// <summary>
/// People, Discord channel and branch suggestions under a multi-line TextBox while an @word is being typed. Up/Down move, Enter or Tab
/// inserts the @handle, Esc closes. The popup never takes focus, so typing carries on in the box.
/// </summary>
public static class MentionPopup
{
    private static readonly char[] Space = [' ', '\t', '\n', '\r'];

    public static void Attach(TextBox box, Func<IReadOnlyList<TeamMember>> team, Func<IReadOnlyList<DiscordChannel>> channels, Func<IReadOnlyList<string>>? branches = null) =>
        Attach(box, partial =>
        {
            var shown = Handles.Suggest(partial, team()).Where(s => !s.IsType).Take(8).ToList();
            shown.AddRange(channels().Where(c => c.Handle.StartsWith(partial, StringComparison.OrdinalIgnoreCase))
                .Select(c => new MentionSuggestion(c.Handle, $"@{c.Handle} · Invite to the {c.Name}", true)));
            shown.AddRange(BranchSuggestions(partial, branches?.Invoke() ?? []));
            return shown;
        });

    /// <summary>The same popup over any suggestions: <paramref name="suggest"/> gets what follows the @.</summary>
    public static void Attach(TextBox box, Func<string, IReadOnlyList<MentionSuggestion>> suggest)
    {
        var list = new ListView { SelectionMode = ListViewSelectionMode.Single, MaxHeight = 260, MinWidth = 240 };
        var flyout = new Flyout
        {
            Placement = FlyoutPlacementMode.BottomEdgeAlignedLeft,
            Content = list,
            FlyoutPresenterStyle = new Style(typeof(FlyoutPresenter))
            {
                BasedOn = WindowHelpers.FlyoutBase(),
                Setters = { new Setter(Control.PaddingProperty, new Thickness(4)), new Setter(FrameworkElement.MinWidthProperty, 0) },
            },
        };
        List<MentionSuggestion> shown = [];
        var open = false;
        flyout.Closed += (_, _) => open = false;

        (int Start, int End, string Token)? Token()
        {
            var text = box.Text;
            var caret = Math.Clamp(box.SelectionStart, 0, text.Length);
            if (caret == 0 || char.IsWhiteSpace(text[caret - 1])) return null;
            var start = text.LastIndexOfAny(Space, caret - 1) + 1;
            var end = text.IndexOfAny(Space, caret);
            if (end < 0) end = text.Length;
            var token = text[start..caret];
            return token.StartsWith('@') ? (start, end, token) : null;
        }

        void Close()
        {
            if (open) flyout.Hide();
            open = false;
        }

        void Insert(MentionSuggestion s)
        {
            if (Token() is not { } at) { Close(); return; }
            var text = box.Text;
            var after = text[at.End..];
            var insert = "@" + s.Handle + (after.StartsWith(' ') ? "" : " ");
            box.Text = text[..at.Start] + insert + after;
            box.SelectionStart = at.Start + insert.Length + (after.StartsWith(' ') ? 1 : 0);
            Close();
            box.Focus(FocusState.Programmatic);
        }

        void Update()
        {
            if (box.FocusState == FocusState.Unfocused || Token() is not { } at) { Close(); return; }
            shown = suggest(at.Token[1..]).ToList();
            if (shown.Count == 0) { Close(); return; }
            list.Items.Clear();
            foreach (var s in shown)
            {
                var item = new ListViewItem { Padding = new Thickness(10, 6, 10, 6), MinHeight = 0, Content = SuggestionView(s) };
                item.Tapped += (_, e) => { Insert(s); e.Handled = true; };
                list.Items.Add(item);
            }
            list.SelectedIndex = 0;
            if (!open)
            {
                flyout.ShowAt(box, new FlyoutShowOptions { ShowMode = FlyoutShowMode.Transient, Placement = FlyoutPlacementMode.BottomEdgeAlignedLeft });
                open = true;
            }
        }

        box.TextChanged += (_, _) => Update();
        box.PreviewKeyDown += (_, e) =>
        {
            if (e.Handled || !open || shown.Count == 0) return; // e.g. Ctrl+Enter already sent the comment
            switch (e.Key)
            {
                case VirtualKey.Down:
                    list.SelectedIndex = (list.SelectedIndex + 1) % shown.Count;
                    list.ScrollIntoView(list.SelectedItem);
                    e.Handled = true;
                    break;
                case VirtualKey.Up:
                    list.SelectedIndex = (list.SelectedIndex - 1 + shown.Count) % shown.Count;
                    list.ScrollIntoView(list.SelectedItem);
                    e.Handled = true;
                    break;
                case VirtualKey.Enter or VirtualKey.Tab:
                    Insert(shown[Math.Max(0, list.SelectedIndex)]);
                    e.Handled = true;
                    break;
                case VirtualKey.Escape:
                    Close();
                    e.Handled = true;
                    break;
            }
        };
    }

    /// <summary>The base branches (Settings → Projects) starting with what was typed: "@dev · dev branch".</summary>
    public static IEnumerable<MentionSuggestion> BranchSuggestions(string partial, IReadOnlyList<string> branches) =>
        branches.Where(b => b.StartsWith(partial, StringComparison.OrdinalIgnoreCase))
            .Select(b => new MentionSuggestion(b, $"@{b} · {b} branch", true));

    private static UIElement SuggestionView(MentionSuggestion s)
    {
        // Label is "@handle · Display Name": show the name, with the handle quieter after it. A bare handle shows once.
        var parts = s.Label.Split(" · ", 2);
        if (parts.Length == 1) return new TextBlock { Text = "@" + s.Handle };
        return new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            Children =
            {
                new TextBlock { Text = parts.Length > 1 ? parts[1] : s.Label },
                new TextBlock { Text = "@" + s.Handle, Foreground = Brush("TextFillColorTertiaryBrush") },
            },
        };
    }
}
