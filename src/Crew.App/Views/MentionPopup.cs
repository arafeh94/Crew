using Crew.App.Services;
using Crew.Core.Issues;
using Crew.Core.Settings;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Windows.System;
using static Crew.App.Views.WindowHelpers;

namespace Crew.App.Views;

/// <summary>
/// Crew's one "suggest while typing" popup under a TextBox: people, Discord channels and branches while an @word is
/// typed (comments, quick issues), tasks while a #word is typed (chats), and placeholders while a {word is typed
/// (Settings: commands, the report prompt).
/// Up/Down move, Enter or Tab inserts, Esc closes. The popup never takes focus, so typing carries on in the box.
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

    /// <summary>
    /// Placeholders: typing "{" lists them (narrowed by what follows), with a one-line description each; a pick
    /// inserts "{name}".
    /// </summary>
    public static void AttachPlaceholders(TextBox box, Func<IReadOnlyList<(string Name, string Description)>> placeholders) =>
        Attach(box, partial => placeholders()
            .Where(p => p.Name.StartsWith(partial, StringComparison.OrdinalIgnoreCase))
            .Select(p => new MentionSuggestion(p.Name, p.Description, false)).ToList(), '{');

    /// <summary>
    /// The same popup over any suggestions: <paramref name="suggest"/> gets what follows the trigger (@, #, { or /).
    /// Returns whether it's open now, for a box whose Enter does something else (an agent's box sends with it).
    /// "/" counts only at the very start of the box (a command, design S1). <paramref name="picked"/>: a pick it
    /// handles itself (a command run at once) returns true, and nothing is put in the box. A "#" pick keeps
    /// its "#" ("#PROJ-12" gets a card in chat). <paramref name="refresh"/> gets the popup's update, for suggestions that arrive later.
    /// </summary>
    public static Func<bool> Attach(TextBox box, Func<string, IReadOnlyList<MentionSuggestion>> suggest, char trigger = '@', Func<MentionSuggestion, bool>? picked = null,
        Action<Action>? refresh = null)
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
            if (trigger == '{')
            {
                // From the last "{" before the caret, while no "}" or space closes it.
                var open = caret == 0 ? -1 : text.LastIndexOf('{', caret - 1);
                if (open < 0 || text[open..caret].IndexOfAny(['}', ' ', '\t', '\n', '\r']) >= 0) return null;
                return (open, caret, text[open..caret]);
            }
            if (trigger == '/')
            {
                // "/name" at the start of the box, the caret still in it.
                if (caret == 0 || !text.StartsWith('/') || text[..caret].IndexOfAny(Space) >= 0) return null;
                var stop = text.IndexOfAny(Space);
                return (0, stop < 0 ? text.Length : stop, text[..caret]);
            }
            if (caret == 0 || char.IsWhiteSpace(text[caret - 1])) return null;
            var start = text.LastIndexOfAny(Space, caret - 1) + 1;
            var end = text.IndexOfAny(Space, caret);
            if (end < 0) end = text.Length;
            var token = text[start..caret];
            return token.StartsWith(trigger) ? (start, end, token) : null;
        }

        void Close()
        {
            if (open) flyout.Hide();
            open = false;
        }

        void Insert(MentionSuggestion s)
        {
            if (Token() is not { } at) { Close(); return; }
            if (picked?.Invoke(s) == true) { Close(); return; }
            var text = box.Text;
            if (trigger == '{')
            {
                var rest = text[at.End..];
                if (rest.StartsWith('}')) rest = rest[1..]; // typed inside "{}": no second brace
                var placeholder = "{" + s.Handle + "}";
                box.Text = text[..at.Start] + placeholder + rest;
                box.SelectionStart = at.Start + placeholder.Length;
                Close();
                box.Focus(FocusState.Programmatic);
                return;
            }
            var after = text[at.End..];
            var space = s.Continue || after.StartsWith(' ') ? "" : " ";
            var insert = trigger switch { '/' => "/", '#' => "#", _ => "@" } + s.Handle + space;
            box.Text = text[..at.Start] + insert + after;
            box.SelectionStart = at.Start + insert.Length + (!s.Continue && after.StartsWith(' ') ? 1 : 0);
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
                var item = new ListViewItem { Padding = new Thickness(10, 6, 10, 6), MinHeight = 0, Content = trigger switch { '{' => PlaceholderView(s), '/' => CommandView(s), _ => SuggestionView(s) } };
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
        refresh?.Invoke(() => { if (open || Token() is not null) Update(); });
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
        return () => open && shown.Count > 0;
    }

    /// <summary>The base branches (Settings → Projects) starting with what was typed: "@dev · dev branch".</summary>
    public static IEnumerable<MentionSuggestion> BranchSuggestions(string partial, IReadOnlyList<string> branches) =>
        branches.Where(b => b.StartsWith(partial, StringComparison.OrdinalIgnoreCase))
            .Select(b => new MentionSuggestion(b, $"@{b} · {b} branch", true));

    /// <summary>A thing of some kind (a file, a branch, an issue): its icon, its name, and a quieter word after it.</summary>
    private static UIElement KindView(MentionSuggestion s, string glyph)
    {
        var p = Crew.App.Services.Theme.Current;
        var row = new Grid { ColumnSpacing = 10, MinWidth = 300 };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var icon = new FontIcon { Glyph = glyph, FontSize = 13, Foreground = Crew.App.Services.Theme.B(p.Text2), VerticalAlignment = VerticalAlignment.Center };
        var name = new TextBlock { Text = s.Label, FontSize = 13, Foreground = Crew.App.Services.Theme.B(p.Text1), TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
        var detail = new TextBlock { Text = s.Detail ?? "", FontSize = 11.5, Foreground = Crew.App.Services.Theme.B(p.Text3), VerticalAlignment = VerticalAlignment.Center };
        Grid.SetColumn(name, 1);
        Grid.SetColumn(detail, 2);
        row.Children.Add(icon);
        row.Children.Add(name);
        row.Children.Add(detail);
        return row;
    }

    /// <summary>"{base}" with what it puts in, quieter, after it.</summary>
    private static UIElement PlaceholderView(MentionSuggestion s) => new StackPanel
    {
        Orientation = Orientation.Horizontal,
        Spacing = 10,
        Children =
        {
            new TextBlock { Text = "{" + s.Handle + "}", FontFamily = new Microsoft.UI.Xaml.Media.FontFamily("Cascadia Mono, Consolas") },
            new TextBlock { Text = s.Label, Foreground = Theme.B(Theme.Current.Text3) },
        },
    };

    /// <summary>A "/" command: its icon, "/name", and what it does, quieter.</summary>
    private static UIElement CommandView(MentionSuggestion s)
    {
        var p = Theme.Current;
        return new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 10,
            Children =
            {
                new FontIcon { Glyph = s.Glyph ?? "\uE756", FontSize = 13, Foreground = Theme.B(s.IsType ? p.Text2 : p.AccentText), VerticalAlignment = VerticalAlignment.Center },
                new TextBlock { Text = "/" + s.Handle, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, Foreground = Theme.B(p.Text1), FontFamily = new Microsoft.UI.Xaml.Media.FontFamily("Cascadia Mono, Consolas") },
                new TextBlock { Text = s.Label, Foreground = Theme.B(p.Text3), TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 360 },
            },
        };
    }

    private static UIElement SuggestionView(MentionSuggestion s)
    {
        if (s.Glyph is { } glyph) return KindView(s, glyph);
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
                new TextBlock { Text = "@" + s.Handle, Foreground = Theme.B(Theme.Current.Text3) },
            },
        };
    }
}
