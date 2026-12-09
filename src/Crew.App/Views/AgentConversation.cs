using System.Globalization;
using Crew.App.Services;
using Crew.Core.Widgets;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using static Crew.App.Views.WindowHelpers;

namespace Crew.App.Views;

/// <summary>
/// A conversation with an agent, as every agent page shows it (the widget builder, Self heal, Idea!): your messages on
/// the right, the agent's answers under its name, and each Build as a card with the plan it made from the chat and how
/// it went. A day line comes between turns of different days. One element per turn, built the first time it shows and
/// changed in place after (an answer arriving, a plan, a build ending); a new turn builds only its own element.
/// </summary>
internal sealed class AgentConversation
{
    private readonly StackPanel _list = new() { Spacing = 14 };
    private readonly List<(ChatTurn Turn, Action<ChatTurn> Update)> _shown = [];
    private readonly FrameworkElement _thinking;
    private readonly TextBlock _empty;
    private bool _bottomPending;

    public ScrollViewer Root { get; }

    /// <param name="empty">Said while there are no turns yet.</param>
    public AgentConversation(string empty)
    {
        var p = Theme.Current;
        _empty = new TextBlock { Text = empty, FontSize = 13, Foreground = Theme.B(p.Text3), TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center, Margin = new Thickness(0, 24, 0, 0) };
        // The agent's answer on its way: its name over a skeleton.
        _thinking = new StackPanel { Spacing = 8, Visibility = Visibility.Collapsed, Children = { Label("CLAUDE", p.Text3), SkeletonLines(2) } };
        var column = new StackPanel { Spacing = 14, Padding = new Thickness(2, 4, 2, 12), Children = { _empty, _list, _thinking } };
        Root = new ScrollViewer { HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = column };
        // Content added while the panel wasn't laid out (hidden, or just moved) scrolls down once it is.
        Root.SizeChanged += (_, _) => { if (_bottomPending) ScrollToEnd(); };
    }

    /// <summary>
    /// Shows these turns: new ones are added at the end, changed ones change in place. <paramref name="thinking"/>: an
    /// answer is on its way. A list shorter than the one shown (another conversation) starts over.
    /// </summary>
    public void Show(IReadOnlyList<ChatTurn> turns, bool thinking = false)
    {
        if (turns.Count < _shown.Count)
        {
            _list.Children.Clear();
            _shown.Clear();
        }
        var added = false;
        for (var i = 0; i < turns.Count; i++)
        {
            var turn = turns[i];
            if (i < _shown.Count)
            {
                if (Same(_shown[i].Turn, turn)) continue;
                _shown[i].Update(turn);
                _shown[i] = (turn, _shown[i].Update);
                continue;
            }
            var previous = i > 0 ? turns[i - 1].At : (DateTimeOffset?)null;
            if (previous is null || previous.Value.LocalDateTime.Date != turn.At.LocalDateTime.Date) _list.Children.Add(Day(turn.At));
            var (element, update) = Build(turn);
            update(turn);
            _list.Children.Add(element);
            _shown.Add((turn, update));
            added = true;
        }
        var wasThinking = _thinking.Visibility == Visibility.Visible;
        _thinking.Visibility = thinking ? Visibility.Visible : Visibility.Collapsed;
        _empty.Visibility = turns.Count == 0 && !thinking ? Visibility.Visible : Visibility.Collapsed;
        if (added || thinking && !wasThinking) ScrollToEnd();
    }

    private void ScrollToEnd()
    {
        _bottomPending = Root.ActualHeight <= 0;
        if (_bottomPending) return;
        Root.UpdateLayout();
        Root.ChangeView(null, Root.ScrollableHeight, null, disableAnimation: true);
    }

    private static bool Same(ChatTurn a, ChatTurn b) =>
        a.Role == b.Role && a.Text == b.Text && a.Error == b.Error && a.Done == b.Done && a.By == b.By &&
        (a.Plan is null ? b.Plan is null : b.Plan is not null && a.Plan.SequenceEqual(b.Plan));

    /// <summary>
    /// A turn of the page's own (any role but user, claude or build, e.g. the Git tab's change cards): the page gives
    /// its element, built once and changed by the page itself.
    /// </summary>
    public Func<ChatTurn, FrameworkElement?>? Custom { get; set; }

    private (FrameworkElement, Action<ChatTurn>) Build(ChatTurn turn) => turn.Role switch
    {
        ChatTurn.User => You(),
        ChatTurn.Build => BuildCard(),
        ChatTurn.Claude => Agent(),
        _ when Custom?.Invoke(turn) is { } own => (own, _ => { }),
        _ => Agent(),
    };

    // ---- turns

    /// <summary>The user's message: a bubble on the right; attached files by name under the words.</summary>
    private static (FrameworkElement, Action<ChatTurn>) You()
    {
        var p = Theme.Current;
        var words = new TextBlock { FontSize = 14, Foreground = Theme.B(p.Text1), TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true };
        var files = new TextBlock { FontSize = 12, Foreground = Theme.B(p.Text3), TextTrimming = TextTrimming.CharacterEllipsis };
        var filesRow = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            Children = { new FontIcon { Glyph = "\uE723", FontSize = 12, Foreground = Theme.B(p.Text3) }, files },
        };
        var bubble = new Border
        {
            Background = Theme.B(p.Card2),
            CornerRadius = new CornerRadius(12, 12, 4, 12),
            Padding = new Thickness(12, 8, 12, 9),
            HorizontalAlignment = HorizontalAlignment.Right,
            MaxWidth = 520,
            Margin = new Thickness(48, 0, 0, 0),
            Child = new StackPanel { Spacing = 6, Children = { words, filesRow } },
        };
        return (bubble, turn =>
        {
            var (text, names) = AttachedFiles.Split(turn.Text);
            words.Text = text;
            words.Visibility = text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
            files.Text = string.Join(", ", names);
            filesRow.Visibility = names.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        });
    }

    /// <summary>The agent's answer: who answered (the Relay provider and model, when known), then what it said (or why it couldn't answer).</summary>
    private static (FrameworkElement, Action<ChatTurn>) Agent()
    {
        var p = Theme.Current;
        var text = new TextBlock { FontSize = 14, LineHeight = 21, TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true };
        var who = Label("CLAUDE", p.Text3);
        return (new StackPanel { Spacing = 6, Children = { who, text } }, turn =>
        {
            who.Text = turn.By is { Length: > 0 } by ? by.ToUpperInvariant() : "CLAUDE";
            text.Text = turn.Error is { } error ? "Couldn't answer: " + error : turn.Text;
            text.Foreground = Theme.B(turn.Error is null ? p.Text1 : Theme.TextOn(p.Critical));
        });
    }

    /// <summary>
    /// A press of Build: a Build chip on your side, then a card with the plan made from the chat (a skeleton while it is
    /// made) and how the build went: building, built with what the agent said, or why it didn't.
    /// </summary>
    private static (FrameworkElement, Action<ChatTurn>) BuildCard()
    {
        var p = Theme.Current;
        var chip = new Border
        {
            Background = Theme.Soft(p.Accent),
            CornerRadius = new CornerRadius(12),
            Padding = new Thickness(10, 4, 12, 5),
            HorizontalAlignment = HorizontalAlignment.Right,
            Child = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 6,
                Children =
                {
                    new FontIcon { Glyph = "\uE945", FontSize = 12, Foreground = Theme.B(p.AccentText) },
                    new TextBlock { Text = "Build", FontSize = 13, FontWeight = FontWeights.SemiBold, Foreground = Theme.B(p.AccentText) },
                },
            },
        };
        var making = SkeletonLines(3);
        var steps = new TextBlock { FontSize = 14, LineHeight = 22, Foreground = Theme.B(p.Text1), TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true };
        var statusIcon = new FontIcon { FontSize = 13, VerticalAlignment = VerticalAlignment.Center };
        var statusText = new TextBlock { FontSize = 13, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center };
        var answer = new TextBlock { FontSize = 14, LineHeight = 21, Foreground = Theme.B(p.Text1), TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true };
        var card = new Border
        {
            Background = Theme.B(p.Card2),
            BorderBrush = Theme.B(p.Border),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(14, 12, 14, 14),
            Child = new StackPanel
            {
                Spacing = 10,
                Children =
                {
                    Label("PLAN FROM THE CHAT", p.AccentText),
                    making,
                    steps,
                    new Border { Height = 1, Background = Theme.B(p.Border) },
                    new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { statusIcon, statusText } },
                    answer,
                },
            },
        };
        return (new StackPanel { Spacing = 8, Children = { chip, card } }, turn =>
        {
            making.Visibility = turn.Plan is null ? Visibility.Visible : Visibility.Collapsed;
            steps.Visibility = turn.Plan is null ? Visibility.Collapsed : Visibility.Visible;
            steps.Text = turn.Plan is { Count: > 0 } plan
                ? string.Join("\n", plan.Select((s, i) => $"{i + 1}   {s}"))
                : "Built from the conversation.";
            steps.Foreground = Theme.B(turn.Plan is { Count: > 0 } ? p.Text1 : p.Text2);

            var (glyph, word, color) = !turn.Done ? ("\uE895", turn.Plan is null ? "Making the plan" : "Building", p.Text2)
                : turn.Error is null ? ("\uE73E", "Built", p.AccentText)
                : turn.Error == WidgetChat.StoppedText ? ("\uE71A", "Stopped", p.Text2)
                : ("\uE783", "Didn't build", Theme.TextOn(p.Critical));
            statusIcon.Glyph = glyph;
            statusIcon.Foreground = statusText.Foreground = Theme.B(color);
            statusText.Text = word;
            answer.Text = turn.Error is { } error && error != WidgetChat.StoppedText ? error : turn.Text;
            answer.Visibility = answer.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        });
    }

    // ---- parts

    private static TextBlock Label(string text, string color) => new()
    {
        Text = text,
        FontSize = 10,
        FontWeight = FontWeights.SemiBold,
        CharacterSpacing = 100,
        Foreground = Theme.B(color),
    };

    /// <summary>The day line over the first turn of a day: Today, Yesterday, or the date.</summary>
    private static TextBlock Day(DateTimeOffset at)
    {
        var day = at.LocalDateTime.Date;
        var text = day == DateTime.Today ? "Today"
            : day == DateTime.Today.AddDays(-1) ? "Yesterday"
            : day.ToString(day.Year == DateTime.Today.Year ? "ddd d MMM" : "d MMM yyyy", CultureInfo.CurrentCulture);
        return new TextBlock { Text = text, FontSize = 11, Foreground = Theme.B(Theme.Current.Text3), HorizontalAlignment = HorizontalAlignment.Center };
    }
}
