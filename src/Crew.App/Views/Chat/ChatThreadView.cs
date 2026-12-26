using System.Diagnostics;
using Crew.App.Services;
using Crew.Core.Jira;
using Crew.Core.Teams;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Shapes;
using static Crew.App.Views.WindowHelpers;

namespace Crew.App.Views;

/// <summary>A message not sent yet: its words and what is attached; <paramref name="Send"/>: goes as soon as its chat opens.</summary>
internal sealed record ChatDraft(string Text, IReadOnlyList<UploadFile> Files, bool Send = false);

/// <summary>
/// A conversation, the same in the title bar's dropdown and the Chats tab: the header (the person and their clock
/// state, or the group and who's online), the messages (one element each, kept by id: a new message adds its own, an
/// edit changes its own), and the box (Enter sends, Shift+Enter a new line, @ mentions a member, # puts in an issue).
/// A chat shows at once from what this PC kept, then takes what changed; the last few opened stay drawn.
/// Reads Teams only when opened, scrolled back, after a send while nothing checks for messages, and through the
/// engine's events.
/// </summary>
internal sealed class ChatThreadView
{
    private readonly string _background;
    private readonly Grid _root = new();
    private readonly Grid _faceHolder = new() { Width = 34, Height = 34, VerticalAlignment = VerticalAlignment.Center };
    private PresenceFace? _face;
    private GroupFaces? _groupFaces;
    private readonly TextBlock _title;
    private readonly TextBlock _subtitle;
    private readonly Ellipse _dot = Presence.Dot();
    private readonly StackPanel _actions = new() { Orientation = Orientation.Horizontal, Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
    private readonly Button _back;
    private readonly ScrollViewer _scroll;
    private readonly Button _call;
    private readonly StackPanel _skeleton;
    private readonly TextBlock _empty;
    private readonly Dictionary<string, ChatDraft> _drafts = [];
    private readonly Grid _listHost = new();
    private readonly List<Sheet> _sheets = []; // the last used at the end
    private Sheet _sheet = new("", false);
    private string _sheetsFor = "";
    private readonly ChatComposer _composer = new();
    private readonly Grid _header;
    private readonly Border _rule;
    private bool _loadingEarlier;
    private bool _marking;
    private int _openRun;
    private double _bubbleMax = 260;
    private double _lastOffset;
    private readonly Button _meet;
    private bool _starting;
    private readonly ChatLiveBar _liveBar = new();

    /// <summary>How many chats stay drawn, to come back to at once.</summary>
    private const int SheetsKept = 6;

    /// <summary>A chat as drawn: its messages' elements, and where the user was in it.</summary>
    private sealed class Sheet(string chatId, bool group)
    {
        public string ChatId { get; } = chatId;
        public bool Group { get; } = group;
        // The conversation the column's whole width, as the box under it and the header over it (bubbles keep their own most).
        public readonly StackPanel List = new() { Spacing = 2, Padding = new Thickness(4, 4, 4, 10) };
        public readonly Dictionary<string, ChatMessageView> Views = [];
        public readonly Dictionary<DateTime, TextBlock> Days = [];
        public readonly List<ChatPost> Posts = [];
        /// <summary>Teams' own events in the chat (a call, someone added), oldest first: quiet lines between the messages.</summary>
        public readonly List<ChatEvent> Events = [];
        public readonly Dictionary<string, TextBlock> EventLines = [];
        public readonly Dictionary<string, ChatMeetingCard> Meetings = [];
        /// <summary>The user's messages on their way, or not sent, by their passing ids.</summary>
        public readonly Dictionary<string, Outgoing> Out = [];
        public DateTimeOffset? Earlier;
        /// <summary>Something was read for it, from this PC or Teams.</summary>
        public bool Read;
        public double Offset;
        public bool AtEnd = true;
    }

    /// <summary>A message being sent: what is in it, and the files already in OneDrive (a retry doesn't send them again).</summary>
    private sealed record Outgoing(ChatThread Chat, Sheet Sheet, ChatPost Post, string Text, IReadOnlyList<UploadFile> Files, ChatPost? ReplyTo = null)
    {
        public readonly Dictionary<UploadFile, SharedFile> Shared = new(ReferenceEqualityComparer.Instance);
    }

    private readonly ChatMessageMenu _messageMenu;

    /// <summary>How the id of a message still going out starts.</summary>
    internal const string Passing = "\u0003sending:";

    /// <param name="background">The colour it sits on (the dropdown's card, the tab's page).</param>
    public ChatThreadView(string background)
    {
        _background = background;
        var t = Theme.Current;

        // Header: back (the dropdown), the face(s), the name with its state line, then the actions.
        _back = ChatSession.HeaderButton(ChatGlyphs.Back, "Back");
        _back.Width = _back.Height = 28;
        _back.Click += (_, _) => Back?.Invoke();
        _back.Visibility = Visibility.Collapsed;
        _title = new TextBlock { FontSize = 14, FontWeight = FontWeights.SemiBold, Foreground = Theme.B(t.Text1), TextTrimming = TextTrimming.CharacterEllipsis };
        _subtitle = new TextBlock { FontSize = 11.5, Foreground = Theme.B(t.Text2), TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
        var state = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Children = { _dot, _subtitle } };
        var names = new StackPanel { Spacing = 1, VerticalAlignment = VerticalAlignment.Center, Children = { _title, state } };
        var teams = ChatSession.HeaderButton(Glyphs.OpenOutside, "Open in Teams");
        teams.Click += async (_, _) => await ChatSession.OpenInTeamsAsync(teams, Chat?.WebUrl);
        _meet = ChatSession.HeaderButton(ChatGlyphs.Video, "Start meeting");
        _meet.Click += async (_, _) => await StartMeetingAsync();
        // Call (one-to-one): Teams rings them, as the details pane's Call.
        _call = ChatSession.HeaderButton(ChatGlyphs.Call, "Call");
        _call.Click += async (_, _) =>
        {
            if (Chat?.With?.Email is { Length: > 0 } email) await ChatSession.OpenInTeamsAsync(_call, ChatView.CallLink(email, false), "Teams has no address for them.");
        };
        _actions.Children.Add(_meet);
        _actions.Children.Add(_call);
        _actions.Children.Add(teams);
        Special = MeetingCard;
        var header = _header = new Grid { ColumnSpacing = 12, Padding = new Thickness(0, 0, 0, 12) };
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(_faceHolder, 1);
        Grid.SetColumn(names, 2);
        Grid.SetColumn(_actions, 3);
        header.Children.Add(_back);
        header.Children.Add(_faceHolder);
        header.Children.Add(names);
        header.Children.Add(_actions);
        var rule = _rule = new Border { Height = 1, Background = Theme.B(t.Border) };

        // Messages.
        _skeleton = new StackPanel { Spacing = 14, Padding = new Thickness(4, 12, 4, 0), Visibility = Visibility.Collapsed };
        for (var i = 0; i < 4; i++)
        {
            var mine = i % 2 == 1;
            var bone = Bone(mine ? 150 : 200, i == 2 ? 52 : 34, 14);
            bone.HorizontalAlignment = mine ? HorizontalAlignment.Right : HorizontalAlignment.Left;
            _skeleton.Children.Add(bone);
        }
        _empty = new TextBlock
        {
            Text = "No messages yet",
            FontSize = 12.5,
            Foreground = Theme.B(t.Text3),
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 24, 0, 0),
            Visibility = Visibility.Collapsed,
        };
        _scroll = new ScrollViewer
        {
            Content = new StackPanel { Children = { _skeleton, _empty, _listHost } },
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Padding = new Thickness(0, 0, 6, 0),
        };
        // Scrolled up to the top by the user (not the first placing at the end): the messages before.
        _scroll.ViewChanged += (_, e) =>
        {
            if (e.IsIntermediate) return;
            var up = _scroll.VerticalOffset < _lastOffset;
            _lastOffset = _scroll.VerticalOffset;
            if (up && _scroll.VerticalOffset < 80) _ = EarlierAsync();
        };
        _scroll.SizeChanged += (_, e) => SetBubbleWidth(e.NewSize.Width);

        // The box: # (an issue), the message, Send (the shared composer, as New chat's).
        _composer.Members = () => Chat?.Members ?? [];
        _composer.Send = SendAsync;
        _messageMenu = new ChatMessageMenu(() => Chat, () => _sheet.Posts, Reply, DraftReplyAsync);
        var composer = _composer.Root;

        _root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        _root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        Grid.SetRow(rule, 1);
        Grid.SetRow(_scroll, 3);
        Grid.SetRow(composer, 4);
        _root.Children.Add(header);
        _root.Children.Add(rule);
        _root.Children.Add(_scroll);
        _root.Children.Add(composer);
        // Files dropped anywhere on the conversation go in its box.
        var drop = DropArea.Zone("Drop to add");
        Grid.SetRow(drop, 3);
        Grid.SetRowSpan(drop, 2);
        _root.Children.Add(drop);
        DropArea.Accept(_root, drop, _composer.Attach, why => Toast(_root, why, error: true), ChatLimits.FileBytes);
    }

    public FrameworkElement Root => _root;

    /// <summary>The chat on screen (null before the first).</summary>
    public ChatThread? Chat { get; private set; }

    /// <summary>On screen now (its host shows it): new messages from others then mark it read, as the user sees them.</summary>
    public bool Showing { get; set; }

    /// <summary>The dropdown's back to the list; null hides Back.</summary>
    public Action? Back
    {
        get => _back.Tag as Action;
        set
        {
            _back.Tag = value;
            _back.Visibility = value is null ? Visibility.Collapsed : Visibility.Visible;
        }
    }

    /// <summary>
    /// A host's own header button (Open in a tab, Details), after the view's own; with <paramref name="showFor"/>, only
    /// for the chats it says (Members: groups).
    /// </summary>
    public void AddAction(Button b, Func<ChatThread, bool>? showFor = null)
    {
        _actions.Children.Add(b);
        if (showFor is not null) _shownFor.Add((b, showFor));
    }

    private readonly List<(Button Button, Func<ChatThread, bool> For)> _shownFor = [];

    /// <summary>A header button of the view's own, before the others (Start meeting).</summary>
    public void AddFirstAction(Button b) => _actions.Children.Insert(0, b);

    /// <summary>The place for a bar under the header (the meeting going on).</summary>
    public void SetBar(FrameworkElement? bar)
    {
        var old = _root.Children.OfType<FrameworkElement>().FirstOrDefault(e => Grid.GetRow(e) == 2);
        if (ReferenceEquals(old, bar)) return;
        if (old is not null) _root.Children.Remove(old);
        if (bar is null) return;
        Grid.SetRow(bar, 2);
        _root.Children.Add(bar);
    }

    /// <summary>Puts the caret in the box.</summary>
    public void FocusBox() => _composer.Focus();

    /// <summary>
    /// Inside New chat (the chat already there with the one person picked): no header of its own, New chat's is over
    /// it.
    /// </summary>
    public void HideHeader() => _header.Visibility = _rule.Visibility = Visibility.Collapsed;

    /// <summary>What to find in a chat's box when it opens next, or to send then (New chat's first message).</summary>
    public void SetDraft(string chatId, ChatDraft draft)
    {
        if (Chat?.Id == chatId && !draft.Send) PutDraft(draft);
        else _drafts[chatId] = draft;
    }

    /// <summary>The message menu's Reply: its quote over the box, the caret in it.</summary>
    private void Reply(ChatPost to)
    {
        _composer.ReplyTo = to;
        _composer.Focus();
    }

    /// <summary>The message menu's Draft a reply: the AI's words in the box, to change before Send. Words typed meanwhile stay.</summary>
    private async Task DraftReplyAsync(ChatPost to)
    {
        if (Chat is not { } chat) return;
        if (_composer.Text.Trim().Length > 0) { Toast(_root, "Send or clear what's in the box first."); return; }
        Reply(to);
        _composer.Placeholder = "Writing a reply…";
        var host = AppHost.Instance;
        var posts = _sheet.Posts.ToList();
        Crew.Core.Issues.WrittenComment done;
        try
        {
            done = await Task.Run(() => ChatWriter.ReplyAsync(host.Relay, to, posts, TeamsClock.Instance.MyName ?? "the user", host.Settings, CancellationToken.None, host.Health));
        }
        catch (Exception ex) { done = new(null, ex.Message); }
        if (Chat is { } now) _composer.Placeholder = ChatView.ComposeHint(now);
        if (done.Text is null) Toast(_root, "Couldn't write a reply: " + done.Error, error: true);
        else if (Chat?.Id == chat.Id && _composer.ReplyTo?.Id == to.Id && _composer.Text.Trim().Length == 0)
        {
            _composer.Text = done.Text;
            _composer.Focus();
        }
    }

    private void PutDraft(ChatDraft? draft)
    {
        _composer.ReplyTo = null; // another chat's box
        _composer.Text = draft?.Text ?? "";
        _composer.Files = draft?.Files ?? [];
    }

    /// <summary>The text in the box now.</summary>
    public string Draft => _composer.Text;

    /// <summary>What is attached in the box now.</summary>
    public IReadOnlyList<UploadFile> DraftFiles => _composer.Files;

    /// <summary>A message went into the chat from this view's box.</summary>
    public event Action<ChatThread>? Sent;

    /// <summary>A card drawn in place of a message's bubble (a meeting), or null; set before the first chat opens.</summary>
    public Func<ChatPost, FrameworkElement?>? Special { get; set; }

    /// <summary>Raised after the messages changed (opened, added, edited): views that list a chat's issues follow.</summary>
    public event Action? MessagesChanged;

    /// <summary>The messages on screen, oldest first.</summary>
    public IReadOnlyList<ChatPost> Posts => _sheet.Posts;

    /// <summary>
    /// Opens a chat: at once as it was last drawn, or as kept on this PC (a skeleton only when it never was read here),
    /// then brought up to date from Teams, only what changed; its draft back in the box, and read when it had something
    /// unread.
    /// </summary>
    public async Task OpenAsync(ChatThread chat)
    {
        var watch = Stopwatch.StartNew();
        var same = Chat?.Id == chat.Id;
        if (!same)
        {
            if (Chat is { } old) _drafts[old.Id] = new ChatDraft(_composer.Text, _composer.Files);
            Swap(SheetFor(chat));
            _composer.Reset();
        }
        var run = ++_openRun;
        Chat = chat;
        var sheet = _sheet;
        if (_drafts.Remove(chat.Id, out var draft) && draft.Send)
        {
            if (!same) PutDraft(null);
            _ = SendAsync(draft.Text, draft.Files);
        }
        else if (!same) PutDraft(draft);
        ShowHeader();

        // What this PC has, before asking Teams.
        var kept = await TeamsChat.Instance.KeptAsync(chat.Id, Oldest(sheet));
        if (run != _openRun) return;
        if (kept is not null) ShowPage(sheet, kept, toEnd: !same && !sheet.Read);
        _skeleton.Visibility = sheet.Read || sheet.Posts.Count > 0 ? Visibility.Collapsed : Visibility.Visible;
        if (_skeleton.Visibility == Visibility.Visible) _empty.Visibility = Visibility.Collapsed;
        ShowLive();
        var shownIn = watch.ElapsedMilliseconds;

        var page = await TeamsChat.Instance.OpenAsync(chat.Id, Oldest(sheet));
        if (run != _openRun) return;
        _skeleton.Visibility = Visibility.Collapsed;
        if (!page.Ok)
        {
            Toast(_root, page.Error ?? "Couldn't read this chat.", error: true);
            Layout(sheet);
            return;
        }
        ShowPage(sheet, page.Value!, toEnd: !same && !sheet.Read);
        Log.Write($"timing: chat opened ({sheet.Posts.Count} messages, {sheet.Events.Count} events): {(kept is null ? "nothing kept" : $"shown in {shownIn} ms")}, up to date in {watch.ElapsedMilliseconds} ms");
        ShowLive();
        ChatIssues.Ensure();
        if (TeamsChat.Instance.Chats.FirstOrDefault(c => c.Id == chat.Id) is { Unread: true }) MarkRead();
    }

    /// <summary>The oldest message drawn, so what is read again reaches back to it.</summary>
    private static DateTimeOffset? Oldest(Sheet sheet) => sheet.Posts.FirstOrDefault(p => !IsPassing(p)) is { } p ? p.At : null;

    private static bool IsPassing(ChatPost p) => p.Id.StartsWith(Passing, StringComparison.Ordinal);

    /// <summary>The chat's sheet, as left or new; the ones not opened for longest go (never one with a message not sent).</summary>
    private Sheet SheetFor(ChatThread chat)
    {
        var account = AppHost.Instance.Settings.TeamsAccount;
        if (_sheetsFor != account) _sheets.Clear(); // another account's chats
        _sheetsFor = account;
        var sheet = _sheets.FirstOrDefault(s => s.ChatId == chat.Id) ?? new Sheet(chat.Id, chat.Kind == ChatKind.Group);
        _sheets.Remove(sheet);
        _sheets.Add(sheet);
        while (_sheets.Count > SheetsKept && _sheets.FirstOrDefault(s => s != sheet && s.Out.Count == 0) is { } gone) _sheets.Remove(gone);
        return sheet;
    }

    /// <summary>Puts a chat's sheet on screen, where the user left it.</summary>
    private void Swap(Sheet sheet)
    {
        _sheet.Offset = _scroll.VerticalOffset;
        _sheet.AtEnd = AtEnd();
        SetBar(null);
        _sheet = sheet;
        _lastOffset = 0;
        _empty.Visibility = _skeleton.Visibility = Visibility.Collapsed;
        foreach (var view in sheet.Views.Values) view.SetMaxWidth(_bubbleMax);
        _listHost.Children.Clear();
        _listHost.Children.Add(sheet.List);
        if (sheet.Posts.Count > 0) MessagesChanged?.Invoke();
        if (sheet.AtEnd) ScrollToEnd();
        else
        {
            _scroll.UpdateLayout();
            _scroll.ChangeView(null, sheet.Offset, null, true);
        }
    }

    /// <summary>
    /// A page as the chat should show it: new and changed messages placed, and those gone from it taken off (deleted, or
    /// from before a gap), except ones newer than it and the user's own on their way.
    /// </summary>
    private void ShowPage(Sheet sheet, MessagePage page, bool toEnd)
    {
        var ids = page.Messages.Select(m => m.Id).ToHashSet(StringComparer.Ordinal);
        var newest = page.Messages.Count > 0 ? page.Messages.Max(m => m.At) : DateTimeOffset.MinValue;
        foreach (var gone in sheet.Posts.Where(p => !ids.Contains(p.Id) && !IsPassing(p) && p.At <= newest).ToList())
        {
            sheet.Posts.Remove(gone);
            sheet.Views.Remove(gone.Id);
        }
        sheet.Earlier = page.Earlier;
        if (page.Earlier is { } from) sheet.Events.RemoveAll(e => e.At < from);
        AddEvents(sheet, page.Events);
        sheet.Read = true;
        Take(sheet, page.Messages, toEnd);
    }

    /// <summary>The host stopped showing it: Teams stops following the chat (its messages stay, for coming back).</summary>
    public void Leave()
    {
        Showing = false;
        if (Chat is { } chat && TeamsChat.Instance.OpenChatId == chat.Id) TeamsChat.Instance.Close();
    }

    /// <summary>The chat list changed: this chat's name, members or live call, in place.</summary>
    public void Update(ChatThread chat)
    {
        if (Chat?.Id != chat.Id) return;
        Chat = chat;
        ShowHeader();
        ShowLive();
    }

    /// <summary>The engine's news for this chat: messages added, edited or removed, the call going on.</summary>
    public void Apply(ConversationChange change)
    {
        if (change.Added.Count + change.Edited.Count > 0) Take(_sheet, change.Added.Concat(change.Edited), toEnd: false);
        foreach (var id in change.Removed)
        {
            var i = _sheet.Posts.FindIndex(p => p.Id == id);
            if (i < 0) continue;
            _sheet.Posts[i] = _sheet.Posts[i] with { Deleted = true, Text = "", Markup = null, Files = [], Pictures = null };
            if (_sheet.Views.TryGetValue(id, out var view)) view.Show(_sheet.Posts[i]);
        }
        if (Showing && change.Added.Any(p => !p.Mine)) MarkRead(force: true);
        if (change.LiveChanged) ShowLive();
    }

    /// <summary>
    /// The call going on in the chat (Teams' events, as the engine follows the open chat; else the list's): the green
    /// bar, and "In progress" on the meeting card posted for it.
    /// </summary>
    private void ShowLive()
    {
        if (Chat is not { } chat) return;
        var live = TeamsChat.Instance.OpenChatId == chat.Id ? TeamsChat.Instance.OpenLive : chat.LiveMeeting;
        var post = ChatView.LiveMeetingPost(_sheet.Posts, live);
        foreach (var (id, card) in _sheet.Meetings) card.SetLive(id == post?.Id);
        if (live is null)
        {
            SetBar(null);
            return;
        }
        var myId = _sheet.Posts.FirstOrDefault(p => p.Mine)?.FromId ?? (live.ByName == TeamsClock.Instance.MyName ? live.ById : null);
        _liveBar.Show(live, ChatView.JoinTarget(_sheet.Posts, chat, live), myId);
        SetBar(_liveBar.Root);
    }

    /// <summary>A meeting post's card (kept by id), in place of its bubble.</summary>
    private FrameworkElement? MeetingCard(ChatPost post)
    {
        if (post.Meeting is null) return null;
        var meetings = (_sheets.FirstOrDefault(s => s.ChatId == post.ChatId) ?? _sheet).Meetings;
        if (meetings.TryGetValue(post.Id, out var card)) card.Show(post);
        else meetings[post.Id] = card = new ChatMeetingCard(post, _background);
        return card.Root;
    }

    /// <summary>
    /// Start meeting: Teams makes a meeting and Crew posts it in the chat, then it opens in Teams. The first time,
    /// Microsoft asks the user to allow meetings.
    /// </summary>
    private async Task StartMeetingAsync()
    {
        if (_starting || Chat is not { } chat) return;
        _starting = true;
        _meet.IsEnabled = false;
        try
        {
            var started = await TeamsChat.Instance.StartMeetingAsync(chat.Id);
            if (!started.Ok)
            {
                Toast(_meet, started.Error ?? "Couldn't start the meeting.", error: true);
                return;
            }
            var meeting = started.Value!;
            if (meeting.Posted is { } post && Chat?.Id == chat.Id) Take(_sheet, [post], toEnd: true);
            if (meeting.Posted is null) Toast(_meet, "Meeting started, but it couldn't be posted here.", error: true);
            await ChatSession.OpenInTeamsAsync(_meet, meeting.JoinUrl, "Teams gave no join link.");
        }
        finally
        {
            _starting = false;
            _meet.IsEnabled = true;
        }
    }

    /// <summary>The clock changed: the header's state line and the faces' dots.</summary>
    public void ShowPresence()
    {
        if (Chat is not { } chat) return;
        if (chat.Kind == ChatKind.OneOnOne)
        {
            var clock = ChatSession.Clock(chat.With?.UserId);
            _face?.Show(clock);
            Presence.PaintDot(_dot, clock?.State);
        }
        else Presence.PaintDot(_dot, null);
        var line = ChatView.Subtitle(chat, TeamsClock.Instance.Team);
        // A teammate's group (Settings → Team) after their state: "In since 9:02 · Backend".
        if (chat.With is { } with && ChatView.JiraOf(with, AppHost.Instance.Settings.Team, PeopleNames.EmailOf)?.Group is { Length: > 0 } group)
            line = line.Length > 0 ? line + " · " + group : group;
        if (_subtitle.Text != line) _subtitle.Text = line;
        _subtitle.Visibility = line.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        foreach (var view in _sheet.Views.Values) view.ShowPresence();
    }

    private void ShowHeader()
    {
        if (Chat is not { } chat) return;
        FrameworkElement face;
        if (chat.Kind == ChatKind.Group)
        {
            _groupFaces ??= new GroupFaces(chat.Members, 34, _background);
            _groupFaces.Show(chat.Members);
            face = _groupFaces.Root;
        }
        else
        {
            _face ??= new PresenceFace(chat.With?.Name, 34, _background);
            _face.Rename(chat.With?.Name);
            face = _face.Root;
        }
        if (_faceHolder.Children.Count != 1 || !ReferenceEquals(_faceHolder.Children[0], face))
        {
            _faceHolder.Children.Clear();
            _faceHolder.Children.Add(face);
        }
        if (_title.Text != chat.Title) _title.Text = chat.Title;
        _call.Visibility = chat.With?.Email is { Length: > 0 } ? Visibility.Visible : Visibility.Collapsed;
        _composer.Placeholder = ChatView.ComposeHint(chat);
        foreach (var (button, showFor) in _shownFor) button.Visibility = showFor(chat) ? Visibility.Visible : Visibility.Collapsed;
        ShowPresence();
    }

    /// <summary>Messages read or heard: new ones placed, changed ones changed in place.</summary>
    private void Take(Sheet sheet, IEnumerable<ChatPost> posts, bool toEnd)
    {
        var onScreen = ReferenceEquals(sheet, _sheet);
        var atEnd = onScreen && AtEnd();
        var added = false;
        foreach (var p in posts)
        {
            var i = sheet.Posts.FindIndex(x => x.Id == p.Id);
            if (i < 0)
            {
                sheet.Posts.Add(p);
                added = true;
                continue;
            }
            var was = sheet.Posts[i];
            if (was.Modified == p.Modified && was.Text == p.Text && was.Deleted == p.Deleted && was.Files.Count == p.Files.Count
                && was.Markup == p.Markup && (was.Pictures?.Count ?? 0) == (p.Pictures?.Count ?? 0)) continue;
            sheet.Posts[i] = p;
            if (sheet.Views.TryGetValue(p.Id, out var view)) view.Show(p);
        }
        if (added) sheet.Posts.Sort((a, b) => a.At.CompareTo(b.At));
        Layout(sheet);
        if (!onScreen) return; // a chat the user left: it is only drawn up to date
        if (toEnd || (added && atEnd)) ScrollToEnd();
        if (sheet.Posts.Any(p => p.Meeting is not null)) ShowLive();
        MessagesChanged?.Invoke();
    }

    /// <summary>
    /// The messages in order with a day line before each day, each message told where it stands in its run. Builds
    /// only messages it hasn't; the panel's children change only where the order did (added at the end or the top).
    /// </summary>
    private void Layout(Sheet sheet)
    {
        var watch = Stopwatch.StartNew();
        var now = DateTimeOffset.Now;
        var seq = new List<UIElement>(sheet.Posts.Count + sheet.Events.Count + 4);
        var built = 0;
        ChatPost? prev = null;
        DateTimeOffset? shown = null; // the last thing placed, message or event: a day line comes before a new day
        var e = 0;
        void EventsUntil(DateTimeOffset? before)
        {
            for (; e < sheet.Events.Count && (before is null || sheet.Events[e].At <= before); e++)
            {
                var ev = sheet.Events[e];
                if (ChatView.NewDay(shown, ev.At)) seq.Add(DayLine(sheet, ev.At, now));
                seq.Add(EventLine(sheet, ev));
                shown = ev.At;
            }
        }
        for (var i = 0; i < sheet.Posts.Count; i++)
        {
            var p = sheet.Posts[i];
            EventsUntil(p.At);
            if (ChatView.NewDay(shown, p.At)) seq.Add(DayLine(sheet, p.At, now));
            shown = p.At;
            if (!sheet.Views.TryGetValue(p.Id, out var view))
            {
                view = new ChatMessageView(p, sheet.Group, _bubbleMax, _background, Special, _messageMenu);
                sheet.Views[p.Id] = view;
                built++;
            }
            var next = i + 1 < sheet.Posts.Count ? sheet.Posts[i + 1] : null;
            view.SetRun(ChatView.StartsRun(prev, p), next is null || ChatView.StartsRun(p, next));
            seq.Add(view.Root);
            prev = p;
        }
        EventsUntil(null);
        Arrange(sheet.List, seq);
        if (ReferenceEquals(sheet, _sheet))
            _empty.Visibility = sheet.Read && sheet.Posts.Count == 0 && sheet.Events.Count == 0 && _skeleton.Visibility != Visibility.Visible ? Visibility.Visible : Visibility.Collapsed;
        if (built > 3) Log.Write($"timing: chat drew {built} messages in {watch.ElapsedMilliseconds} ms");
    }

    /// <summary>A panel's children as <paramref name="seq"/>, touching only what differs (the tail, the head, else all).</summary>
    internal static void Arrange(Panel panel, IReadOnlyList<UIElement> seq)
    {
        var kids = panel.Children;
        if (kids.SequenceEqual(seq)) return;
        if (kids.Count < seq.Count && kids.SequenceEqual(seq.Take(kids.Count)))
        {
            for (var i = kids.Count; i < seq.Count; i++) kids.Add(seq[i]);
            return;
        }
        if (kids.Count < seq.Count && kids.SequenceEqual(seq.Skip(seq.Count - kids.Count)))
        {
            for (var i = seq.Count - kids.Count - 1; i >= 0; i--) kids.Insert(0, seq[i]);
            return;
        }
        kids.Clear();
        foreach (var e in seq) kids.Add(e);
    }

    /// <summary>Events read with a page: added in time order, once each (a page read again brings the same ones).</summary>
    private void AddEvents(Sheet sheet, IReadOnlyList<ChatEvent>? events)
    {
        if (events is null || events.Count == 0) return;
        var known = sheet.Events.Select(x => x.Id).ToHashSet(StringComparer.Ordinal);
        var added = false;
        foreach (var ev in events)
            if (known.Add(ev.Id)) { sheet.Events.Add(ev); added = true; }
        if (added) sheet.Events.Sort((a, b) => a.At.CompareTo(b.At));
    }

    /// <summary>An event's quiet line, centred like a day's ("Call · 12 min · 3:30 PM"), kept by its id.</summary>
    private TextBlock EventLine(Sheet sheet, ChatEvent ev)
    {
        if (sheet.EventLines.TryGetValue(ev.Id, out var line)) return line;
        line = new TextBlock
        {
            Text = $"{ev.Text} · {ev.At.ToLocalTime():t}",
            FontSize = 11.5,
            Foreground = Theme.B(Theme.Current.Text3),
            HorizontalAlignment = HorizontalAlignment.Center,
            TextAlignment = TextAlignment.Center,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(24, 6, 24, 6),
        };
        sheet.EventLines[ev.Id] = line;
        return line;
    }

    private TextBlock DayLine(Sheet sheet, DateTimeOffset at, DateTimeOffset now)
    {
        var day = at.ToLocalTime().Date;
        var text = ChatView.Day(at, now);
        if (sheet.Days.TryGetValue(day, out var line))
        {
            if (line.Text != text) line.Text = text;
            return line;
        }
        line = new TextBlock
        {
            Text = text,
            FontSize = 11,
            FontWeight = FontWeights.SemiBold,
            Foreground = Theme.B(Theme.Current.Text3),
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 12, 0, 2),
        };
        sheet.Days[day] = line;
        return line;
    }

    private bool AtEnd() => _scroll.ScrollableHeight - _scroll.VerticalOffset < 48;

    private void ScrollToEnd()
    {
        _scroll.UpdateLayout();
        _scroll.ChangeView(null, _scroll.ScrollableHeight, null, true);
    }

    private void SetBubbleWidth(double width)
    {
        var max = Math.Max(180, Math.Floor((Math.Min(width, ChatComposer.ChatThreadMax) - 40) * 0.78));
        if (Math.Abs(max - _bubbleMax) < 1) return;
        _bubbleMax = max;
        foreach (var view in _sheet.Views.Values) view.SetMaxWidth(max);
    }

    /// <summary>Scrolled to the top: the page of messages before, the view kept where it was.</summary>
    private async Task EarlierAsync()
    {
        if (_loadingEarlier || _sheet.Earlier is not { } before || Chat is not { } chat) return;
        var sheet = _sheet;
        _loadingEarlier = true;
        var run = _openRun;
        try
        {
            var page = await TeamsChat.Instance.EarlierAsync(chat.Id, before);
            if (run != _openRun) return;
            if (!page.Ok)
            {
                Toast(_root, page.Error ?? "Couldn't read earlier messages.", error: true);
                return;
            }
            sheet.Earlier = page.Value!.Earlier;
            var height = _scroll.ExtentHeight;
            var offset = _scroll.VerticalOffset;
            AddEvents(sheet, page.Value.Events);
            Take(sheet, page.Value.Messages, toEnd: false);
            _scroll.UpdateLayout();
            _scroll.ChangeView(null, offset + _scroll.ExtentHeight - height, null, true);
        }
        finally { _loadingEarlier = false; }
    }

    /// <summary>Marks the chat read in Teams: on screen, it's being read. One at a time.</summary>
    private async void MarkRead(bool force = false)
    {
        if (Chat is not { } chat || _marking || !Showing) return;
        if (!force && TeamsChat.Instance.Chats.FirstOrDefault(c => c.Id == chat.Id) is not { Unread: true }) return;
        _marking = true;
        try { await TeamsChat.Instance.MarkReadAsync(chat.Id); }
        finally { _marking = false; }
    }

    /// <summary>
    /// The composer's send, as Teams does it: the message shows in the chat at once, faded, while Teams takes it; its
    /// answer turns that same element into the message (no redraw). Words that couldn't go come back to the box (false);
    /// a message with pictures or files stays, with Retry.
    /// </summary>
    private async Task<bool> SendAsync(string text, IReadOnlyList<UploadFile> files)
    {
        if (Chat is not { } chat) return false;
        var sheet = _sheet;
        var replyTo = _composer.ReplyTo is { } quoted && quoted.ChatId == chat.Id ? quoted : null;
        _composer.ReplyTo = null;
        var now = DateTimeOffset.Now;
        var me = sheet.Posts.FirstOrDefault(p => p.Mine);
        var pictures = new List<ChatPicture>();
        foreach (var file in files.Where(ChatPictures.InMessage))
        {
            var (width, height) = await ChatPictures.SizeAsync(file);
            var picture = new ChatPicture(ChatPictureStrip.Local + Guid.NewGuid().ToString("N"), width, height);
            ChatPictures.Put(picture, file.Data);
            pictures.Add(picture);
        }
        var pending = new ChatPost(Passing + Guid.NewGuid().ToString("N"), chat.Id, me?.FromId ?? "", me?.FromName ?? TeamsClock.Instance.MyName ?? "",
            now, text, Mine: true, now, [.. files.Where(f => !ChatPictures.InMessage(f)).Select(f => new ChatFile(f.FileName, ""))], [],
            Markup: replyTo is null ? null : ChatMessages.WithQuote(ChatMessages.Quote(replyTo.FromName, replyTo.Text), text), Pictures: pictures.Count > 0 ? pictures : null);
        var outgoing = sheet.Out[pending.Id] = new Outgoing(chat, sheet, pending, text, files, replyTo);
        Take(sheet, [pending], toEnd: true);
        return await DeliverAsync(outgoing);
    }

    private async Task<bool> DeliverAsync(Outgoing o)
    {
        var (chat, sheet) = (o.Chat, o.Sheet);
        if (!sheet.Views.TryGetValue(o.Post.Id, out var view)) return true;
        view.SetGoing(ChatMessageView.Going.Sending);
        var sent = await GoAsync(o, view);
        if (!sent.Ok)
        {
            Toast(_root, sent.Error ?? "Couldn't send.", error: true);
            if (o.Files.Count > 0)
            {
                view.SetGoing(ChatMessageView.Going.Failed, () => _ = DeliverAsync(o), () => Drop(o));
                return true;
            }
            Drop(o);
            if (ReferenceEquals(sheet, _sheet))
            {
                _composer.ReplyTo ??= o.ReplyTo;
                return false;
            }
            // Another chat came meanwhile: the words wait in this one's box.
            if (_drafts.GetValueOrDefault(chat.Id) is not { Text.Length: > 0 }) _drafts[chat.Id] = new ChatDraft(o.Text, _drafts.GetValueOrDefault(chat.Id)?.Files ?? []);
            return true;
        }
        var real = sent.Value!;
        sheet.Out.Remove(o.Post.Id);
        sheet.Posts.RemoveAll(p => p.Id == o.Post.Id);
        sheet.Views.Remove(o.Post.Id);
        if (!sheet.Posts.Exists(p => p.Id == real.Id))
        {
            // The faded element becomes the message: same place, now solid.
            sheet.Posts.Add(real);
            sheet.Posts.Sort((a, b) => a.At.CompareTo(b.At));
            sheet.Views[real.Id] = view;
            view.Show(real);
            view.SetGoing(ChatMessageView.Going.Sent);
        }
        Take(sheet, [real], toEnd: true);
        Sent?.Invoke(chat);
        // Nothing checks for messages (the checker is off): read the chat again for replies that came meanwhile.
        if (!TeamsChat.Instance.Checking && Chat?.Id == chat.Id) _ = OpenAsync(Chat);
        return true;
    }

    private void Drop(Outgoing o)
    {
        o.Sheet.Out.Remove(o.Post.Id);
        o.Sheet.Posts.RemoveAll(p => p.Id == o.Post.Id);
        o.Sheet.Views.Remove(o.Post.Id);
        Layout(o.Sheet);
    }

    /// <summary>Its files into OneDrive (each showing how far it is), its pictures made to fit, then the message.</summary>
    private async Task<ChatResult<ChatPost>> GoAsync(Outgoing o, ChatMessageView view)
    {
        var mentions = ChatView.Mentioned(o.Text, o.Chat.Members);
        if (o.Files.Count == 0) return o.ReplyTo is { } to
            ? await TeamsChat.Instance.ReplyAsync(to, o.Text, mentions) : await TeamsChat.Instance.SendAsync(o.Chat.Id, o.Text, mentions);
        try
        {
            var pictures = await ChatPictures.PrepareAsync([.. o.Files.Where(ChatPictures.InMessage)]);
            var files = o.Files.Where(f => !ChatPictures.InMessage(f)).ToList();
            for (var i = 0; i < files.Count; i++) view.FileProgress(i, o.Shared.ContainsKey(files[i]) ? files[i].Data.Length : 0, files[i].Data.Length);
            for (var i = 0; i < files.Count; i++)
            {
                var (file, index) = (files[i], i);
                if (o.Shared.ContainsKey(file)) continue;
                var shared = await TeamsChat.Instance.ShareAsync(o.Chat, file,
                    done => _root.DispatcherQueue.TryEnqueue(() => { if (!o.Shared.ContainsKey(file)) view.FileProgress(index, done, file.Data.Length); }));
                if (!shared.Ok) return shared.As<ChatPost>();
                o.Shared[file] = shared.Value!;
                view.FileProgress(index, file.Data.Length, file.Data.Length);
            }
            List<SharedFile> attached = [.. files.Select(f => o.Shared[f])];
            var sent = o.ReplyTo is { } quoted
                ? await TeamsChat.Instance.ReplyAsync(quoted, o.Text, mentions, pictures: pictures, files: attached)
                : await TeamsChat.Instance.SendAsync(o.Chat.Id, o.Text, mentions, pictures: pictures, files: attached);
            // Its pictures are here already: Teams isn't asked for them.
            if (sent.Ok && sent.Value!.Pictures is { } kept && kept.Count == pictures.Count)
                for (var i = 0; i < kept.Count; i++) ChatPictures.Put(kept[i], pictures[i].Data);
            return sent;
        }
        catch (Exception ex) when (ex is IOException or ArgumentException or System.Runtime.InteropServices.COMException)
        {
            return new(null, ChatProblem.Failed, ex.Message);
        }
    }
}
