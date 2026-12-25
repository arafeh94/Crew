using Crew.App.Services;
using Crew.Core.Issues;
using Crew.Core.Teams;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using static Crew.App.Views.WindowHelpers;

namespace Crew.App.Views;

/// <summary>
/// What a message's right-click menu offers around Copy (<see cref="ChatCopyMenu"/>): Crew's own actions first (an issue
/// from it, a comment on one, a drafted reply, a reminder), then Teams' (reply, forward, save, pin, unread), then
/// Translate and Open in Teams. Nothing is posted by a menu click alone, except Pin and Mark as unread.
/// </summary>
/// <param name="chat">The chat on screen.</param>
/// <param name="posts">Its messages, oldest first.</param>
/// <param name="reply">Replies to a message: its quote over the box.</param>
/// <param name="draft">Puts a drafted reply to the message in the box.</param>
internal sealed class ChatMessageMenu(Func<ChatThread?> chat, Func<IReadOnlyList<ChatPost>> posts, Action<ChatPost> reply, Func<ChatPost, Task> draft)
{
    /// <summary>The reminders' owner in <see cref="WidgetHost.Reminders"/> (no widget's id has a colon).</summary>
    public const string Reminders = "crew:chat";
    private const int ChatsShown = 12, IssuesShown = 5, SavedShown = 12;
    private static readonly string[] Languages = ["English", "Arabic", "French"];

    /// <summary>Over Copy.</summary>
    public void Before(MenuFlyout menu, ChatPost post, FrameworkElement at)
    {
        var words = post.Text.Trim().Length > 0;
        menu.Items.Add(Caption("CREW"));
        menu.Items.Add(MenuItem("Create issue", "\uE710", () => App.NewIssue(ChatMessages.Carried(post)), enabled: words));
        menu.Items.Add(Comment(post, at, words));
        menu.Items.Add(MenuItem("Draft a reply", "\uE945", () => _ = draft(post), enabled: words && !post.Mine));
        menu.Items.Add(Remind(post, at));
        menu.Items.Add(new MenuFlyoutSeparator());
        menu.Items.Add(Caption("MESSAGE"));
        menu.Items.Add(MenuItem("Reply", "\uE97A", () => reply(post)));
        var forward = Sub("Forward", "\uE72D");
        foreach (var to in ChatView.Ordered(TeamsChat.Instance.Chats).Where(c => c.Id != post.ChatId).Take(ChatsShown))
            forward.Items.Add(MenuItem(to.Title, () => Forward(post, to, at)));
        forward.IsEnabled = words && forward.Items.Count > 0;
        menu.Items.Add(forward);
    }

    /// <summary>Under Copy.</summary>
    public void After(MenuFlyout menu, ChatPost post, FrameworkElement at)
    {
        var teams = TeamsChat.Instance;
        menu.Items.Add(MenuItem("Copy message link", "\uE71B", () => CopyText(ChatMessages.Link(post.ChatId, post.Id))));
        menu.Items.Add(MenuItem(teams.Saved.Has(post.ChatId, post.Id) ? "Unsave" : "Save", "\uE734", () => Save(post, at)));
        menu.Items.Add(MenuItem("Pin for everyone", ChatGlyphs.Pin, () => _ = RunAsync(at, () => teams.PinMessageAsync(post), "Pinned for everyone.")));
        // The list calls a chat unread by its last message: after one of the user's own there is nothing to show.
        menu.Items.Add(MenuItem("Mark as unread", "\uE715", () => _ = RunAsync(at, () => teams.MarkUnreadAsync(post), "Marked as unread."),
            enabled: !post.Mine && chat()?.Last is { Mine: false }));
        menu.Items.Add(new MenuFlyoutSeparator());
        var translate = Sub("Translate", "\uF2B7");
        foreach (var language in Languages) translate.Items.Add(MenuItem(language, () => Translate(post, language, at)));
        translate.IsEnabled = post.Text.Trim().Length > 0;
        menu.Items.Add(translate);
        menu.Items.Add(MenuItem("Open in Teams", Glyphs.OpenOutside, () => _ = ChatSession.OpenInTeamsAsync(at, ChatMessages.Link(post.ChatId, post.Id))));
        if (teams.Saved.All is { Count: > 0 } saved)
        {
            var list = Sub("Saved messages", "\uE728");
            foreach (var m in saved.Take(SavedShown))
                list.Items.Add(MenuItem($"{ChatView.FirstName(m.From)}: {Cut(m.Text)}", () => App.OpenChat(m.ChatId)));
            menu.Items.Add(list);
        }
    }

    /// <summary>A section's name: a line that can't be picked.</summary>
    private static MenuFlyoutItem Caption(string text) => new() { Text = text, FontSize = 11, IsEnabled = false, MinHeight = 0, Padding = new Thickness(11, 4, 11, 2) };

    private static MenuFlyoutSubItem Sub(string text, string glyph) => new() { Text = text, Icon = new FontIcon { Glyph = glyph } };

    private static string Cut(string text)
    {
        var line = text.ReplaceLineEndings(" ").Trim();
        return line.Length <= 48 ? line : line[..48].TrimEnd() + "…";
    }

    /// <summary>The issues to comment on: the ones the message names, then the chat's latest, then any (a search).</summary>
    private MenuFlyoutSubItem Comment(ChatPost post, FrameworkElement at, bool words)
    {
        var sub = Sub("Comment on issue", "\uE90A");
        var projects = AppHost.Instance.Settings.ProjectKeys;
        var here = ChatText.IssueKeys(post.Text, projects).ToList();
        var recent = posts().Reverse().SelectMany(p => ChatText.IssueKeys(p.Text, projects)).Distinct().Except(here).Take(IssuesShown).ToList();
        if (here.Count > 0) sub.Items.Add(Caption("In this message"));
        foreach (var key in here) sub.Items.Add(MenuItem(key, () => CommentOn(post, key, at)));
        if (here.Count > 0 && recent.Count > 0) sub.Items.Add(new MenuFlyoutSeparator());
        if (recent.Count > 0) sub.Items.Add(Caption("Recent"));
        foreach (var key in recent) sub.Items.Add(MenuItem(key, () => CommentOn(post, key, at)));
        if (sub.Items.Count > 0) sub.Items.Add(new MenuFlyoutSeparator());
        sub.Items.Add(MenuItem("Search issues", "\uE721", () => _ = SearchAsync(post, at)));
        sub.IsEnabled = words;
        return sub;
    }

    private async Task SearchAsync(ChatPost post, FrameworkElement at)
    {
        try
        {
            var open = AppHost.Instance.OpenIssues.Kept ?? await AppHost.Instance.OpenIssues.ListAsync();
            var picker = new SearchPicker("", "Search issues") { Command = true };
            picker.Set(open.Select(i => new SearchPicker.Choice(i.Key, $"{i.Key}  {i.Summary}", Note: i.Status,
                Icon: () => new FontIcon { Glyph = Glyphs.Type(i.Type ?? "task") })).ToList(), "");
            picker.Changed += key => CommentOn(post, key, at);
            picker.OpenAt(at);
        }
        catch (Exception ex) { Toast(at, "Couldn't read the issues: " + ex.Message, error: true); }
    }

    /// <summary>The issue's own comment box, with the message in it to change before it's sent.</summary>
    private static void CommentOn(ChatPost post, string key, FrameworkElement at) => Popup(at, close =>
    {
        var box = ActionControls.Build(new ActionSpec(SupportedActions.Comment, "Comment", null, ChatMessages.Carried(post), null, null), key, null,
            message => { close(); Toast(at, message); }, null, primary: true, bare: true);
        return new StackPanel { Spacing = 10, Children = { Text("Comment on " + key, "BodyStrongTextBlockStyle"), box } };
    });

    /// <summary>The message to another chat, once Send is clicked: it quotes who wrote it.</summary>
    private static void Forward(ChatPost post, ChatThread to, FrameworkElement at) => Popup(at, close =>
    {
        var note = new TextBox { PlaceholderText = "Add a note", TextWrapping = TextWrapping.Wrap, AcceptsReturn = true, MinHeight = 60 };
        var send = CrewButton(ChatGlyphs.Send, "Send", primary: true);
        send.HorizontalAlignment = HorizontalAlignment.Right;
        send.Click += async (_, _) =>
        {
            send.IsEnabled = false;
            var words = note.Text.ReplaceLineEndings("\n").Trim();
            if (await RunAsync(at, () => TeamsChat.Instance.SendAsync(to.Id, (words.Length > 0 ? words + "\n\n" : "") + ChatMessages.Carried(post)), $"Forwarded to {to.Title}.")) close();
            else send.IsEnabled = true;
        };
        return new StackPanel { Spacing = 10, Children = { Text("Forward to " + to.Title, "BodyStrongTextBlockStyle"), Preview(post.Text), note, send } };
    });

    private MenuFlyoutSubItem Remind(ChatPost post, FrameworkElement at)
    {
        var sub = Sub("Remind me", "\uE823");
        foreach (var (label, when) in ChatMessages.Times(DateTimeOffset.Now)) sub.Items.Add(MenuItem(label, () => SetReminder(post, when, at)));
        sub.Items.Add(new MenuFlyoutSeparator());
        sub.Items.Add(MenuItem("Pick a time", () => Popup(at, close =>
        {
            var soon = DateTime.Now.AddHours(1);
            var day = new CalendarDatePicker { Date = soon.Date, MinDate = DateTime.Today };
            var time = new TimePicker { Time = new TimeSpan(soon.Hour, 0, 0), ClockIdentifier = "24HourClock" };
            var set = CrewButton("\uE823", "Remind me", primary: true);
            set.HorizontalAlignment = HorizontalAlignment.Right;
            set.Click += (_, _) =>
            {
                var local = (day.Date?.Date ?? DateTime.Today) + time.Time;
                var when = new DateTimeOffset(local, TimeZoneInfo.Local.GetUtcOffset(local));
                if (when <= DateTimeOffset.Now) { Toast(at, "That time has passed.", error: true); return; }
                close();
                SetReminder(post, when, at);
            };
            return new StackPanel { Spacing = 10, Children = { Text("Remind me", "BodyStrongTextBlockStyle"), day, time, set } };
        })));
        return sub;
    }

    private static void SetReminder(ChatPost post, DateTimeOffset when, FrameworkElement at)
    {
        try
        {
            WidgetHost.Instance.Reminders.Set(Reminders, post.ChatId + "|" + post.Id, when, "Reminder: " + post.FromName, post.Text.Trim().Length > 0 ? post.Text : "[file]");
            Toast(at, $"Crew will remind you {ChatMessages.When(when, DateTimeOffset.Now)}.");
        }
        catch (Exception ex) { Toast(at, "Couldn't set the reminder: " + ex.Message, error: true); }
    }

    private static void Save(ChatPost post, FrameworkElement at)
    {
        try
        {
            var on = TeamsChat.Instance.Saved.Toggle(new SavedMessage(post.ChatId, post.Id, post.FromName, post.Text.Trim().Length > 0 ? post.Text : "[file]", post.At));
            Toast(at, on ? "Saved in Crew." : "Taken out of your saved messages.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Toast(at, "Couldn't save it: " + ex.Message, error: true); }
    }

    private static void Translate(ChatPost post, string language, FrameworkElement at) => Popup(at, close =>
    {
        var text = new TextBlock { TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true, FontSize = 13, Foreground = Theme.B(Theme.Current.Text1) };
        var copy = CrewButton("\uE8C8", "Copy");
        copy.HorizontalAlignment = HorizontalAlignment.Right;
        copy.Visibility = Visibility.Collapsed;
        copy.Click += (_, _) => CopyText(text.Text);
        var body = new StackPanel { Spacing = 10, Children = { Text(language, "BodyStrongTextBlockStyle"), Bone(320, 14, 7) } };
        async Task Go()
        {
            var host = AppHost.Instance;
            WrittenComment done;
            try { done = await Task.Run(() => ChatWriter.TranslateAsync(host.Relay, post.Text, language, host.Settings, CancellationToken.None, host.Health)); }
            catch (Exception ex) { done = new WrittenComment(null, ex.Message); }
            text.Text = done.Text ?? "Couldn't translate it: " + done.Error;
            body.Children[1] = new ScrollViewer { Content = text, MaxHeight = 320 };
            if (done.Text is not null) copy.Visibility = Visibility.Visible;
        }
        body.Children.Add(copy);
        _ = Go();
        return body;
    });

    private static TextBlock Preview(string words)
    {
        var t = Text(words.Trim(), "CaptionTextBlockStyle", Theme.B(Theme.Current.Text2));
        t.TextWrapping = TextWrapping.Wrap;
        t.MaxLines = 4;
        t.TextTrimming = TextTrimming.CharacterEllipsis;
        return t;
    }

    private static void Popup(FrameworkElement at, Func<Action, UIElement> content)
    {
        var flyout = new Flyout { FlyoutPresenterStyle = ActionControls.WideFlyout() };
        flyout.Content = new Border { Width = 400, Child = content(flyout.Hide) };
        flyout.ShowAt(at);
    }

    private static async Task<bool> RunAsync<T>(FrameworkElement at, Func<Task<ChatResult<T>>> work, string done)
    {
        try
        {
            var r = await work();
            Toast(at, r.Ok ? done : r.Error ?? "Teams refused it.", error: !r.Ok);
            return r.Ok;
        }
        catch (Exception ex)
        {
            Toast(at, ex.Message, error: true);
            return false;
        }
    }
}
