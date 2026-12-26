using Crew.Core.Teams;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Documents;
using Microsoft.UI.Xaml.Input;
using Windows.Foundation;
using static Crew.App.Views.WindowHelpers;

namespace Crew.App.Views;

/// <summary>
/// A message's right-click menu, over its words and the bubble around them: Copy (what is selected, else the whole
/// message), Copy link (the link under the pointer, else the message's only one) and Select all. In place of WinUI's
/// own, which has no Copy until something is selected. The rest of the menu is <see cref="ChatMessageMenu"/>'s.
/// </summary>
internal sealed class ChatCopyMenu
{
    private Point? _at; // where the right button went down, in the window; null from the keyboard

    public MenuFlyout Menu { get; } = new();

    /// <summary>The message's web links, each with the text it is in.</summary>
    public List<(TextBlock Text, Hyperlink Link, string Url)> Links { get; } = [];

    /// <param name="more">What a sent message offers besides copying; null for none.</param>
    public ChatCopyMenu(Border bubble, Func<ChatPost> post, ChatMessageMenu? more = null)
    {
        bubble.ContextFlyout = Menu;
        // Handled ones too: a text that can be selected takes the press for itself.
        bubble.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler((_, e) =>
        {
            var point = e.GetCurrentPoint(null);
            _at = point.Properties.IsRightButtonPressed ? point.Position : null;
        }), handledEventsToo: true);
        Menu.Opening += (_, _) => Fill(post(), more, bubble);
        Menu.Closed += (_, _) => _at = null;
    }

    private void Fill(ChatPost post, ChatMessageMenu? more, Border bubble)
    {
        Menu.Items.Clear();
        if (post.Deleted || post.Id.StartsWith(ChatThreadView.Passing, StringComparison.Ordinal)) more = null; // not in Teams (yet)
        more?.Before(Menu, post, bubble);
        var text = Menu.Target as TextBlock;
        var selected = text?.SelectedText ?? "";
        var words = selected.Length > 0 ? selected : post.Deleted ? "" : post.Copy ?? post.Text;
        Menu.Items.Add(MenuItem("Copy", "\uE8C8", () => CopyText(words), selected.Length > 0 ? "Ctrl+C" : null, enabled: words.Length > 0));
        if (LinkHere() is { } url) Menu.Items.Add(MenuItem("Copy link", "\uE71B", () => CopyText(url)));
        if (text is not null)
            Menu.Items.Add(MenuItem("Select all", "\uE8B3", () =>
            {
                text.Focus(FocusState.Programmatic); // the selection shows only in the text with the focus
                text.SelectAll();
            }, "Ctrl+A"));
        more?.After(Menu, post, bubble);
    }

    private string? LinkHere()
    {
        if (_at is { } at)
            foreach (var (text, link, url) in Links)
                if (Over(text, link, text.TransformToVisual(null).Inverse.TransformPoint(at))) return url;
        return Links.Select(l => l.Url).Distinct().Take(2).ToList() is [var only] ? only : null;
    }

    /// <summary>Whether a point of the text is on the link, which can run over several lines.</summary>
    private static bool Over(TextBlock text, Hyperlink link, Point at)
    {
        var from = link.ContentStart.GetCharacterRect(LogicalDirection.Forward);
        var to = link.ContentEnd.GetCharacterRect(LogicalDirection.Backward);
        if (at.X < 0 || at.X > text.ActualWidth || at.Y < from.Top || at.Y > to.Bottom) return false;
        return (at.Y > from.Bottom || at.X >= from.Left) && (at.Y < to.Top || at.X <= to.Right);
    }
}
