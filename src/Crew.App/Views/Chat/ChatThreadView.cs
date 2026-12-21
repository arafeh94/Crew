using System.Diagnostics;
using Crew.App.Services;
using Crew.Core.Teams;
using Microsoft.UI.Input;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Shapes;
using Windows.System;
using Windows.UI.Core;
using static Crew.App.Views.WindowHelpers;

namespace Crew.App.Views;

/// <summary>
/// A conversation, the same in the title bar's dropdown and the Chats tab: the header (the person and their clock
/// state, or the group and who's online), the messages (one element each, kept by id: a new message adds its own, an
/// edit changes its own), and the box (Enter sends, Shift+Enter a new line, @ mentions a member, # puts in an issue).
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
    private readonly StackPanel _list = new() { Spacing = 2, Padding = new Thickness(4, 4, 4, 10) };
    private readonly StackPanel _skeleton;
    private readonly TextBlock _empty;
    private readonly Dictionary<string, ChatMessageView> _views = [];
    private readonly Dictionary<DateTime, TextBlock> _days = [];
    private readonly List<ChatPost> _posts = [];
    private readonly Dictionary<string, string> _drafts = [];
    private readonly TextBox _box;
    private readonly Button _send;
    private readonly Button _hash;
    private readonly SearchPicker _issuePicker = new("", "Search issues…") { Command = true };
    private int? _hashAt;
    private DateTimeOffset? _earlier;
    private bool _loadingEarlier;
    private bool _sending;
    private bool _marking;
    private int _openRun;
    private double _bubbleMax = 260;
    private double _lastOffset;
    private readonly Button _meet;
    private bool _starting;
    private readonly ChatLiveBar _liveBar = new();
    private readonly Dictionary<string, ChatMeetingCard> _meetings = [];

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
        var teams = ChatSession.HeaderButton(ChatSession.TeamsMark(), "Open in Teams");
        teams.Click += async (_, _) => await ChatSession.OpenInTeamsAsync(teams, Chat?.WebUrl);
        _meet = ChatSession.HeaderButton(ChatGlyphs.Video, "Start meeting");
        _meet.Click += async (_, _) => await StartMeetingAsync();
        _actions.Children.Add(_meet);
        _actions.Children.Add(teams);
        Special = MeetingCard;
        var header = new Grid { ColumnSpacing = 10, Padding = new Thickness(0, 0, 0, 10) };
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
        var rule = new Border { Height = 1, Background = Theme.B(t.Border) };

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
            Content = new StackPanel { Children = { _skeleton, _empty, _list } },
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

        // The box: # (an issue), the message, Send.
        _box = ComposerKit.Prompt("Message…", 13, 18, 1, 6);
        _box.IsSpellCheckEnabled = true;
        var (ring, _) = ComposerKit.Frame(_box, _box, t.Card2, 18, new Thickness(8, 4, 8, 4), 2);
        _hash = ChatSession.HeaderButton(new TextBlock { Text = "#", FontSize = 16, FontWeight = FontWeights.SemiBold }, "Add an issue");
        _hash.VerticalAlignment = VerticalAlignment.Bottom;
        _hash.Margin = new Thickness(0, 0, 0, 4);
        _hash.Click += async (_, _) => { _hashAt = null; await OpenIssuesAsync(_hash); };
        _send = new Button
        {
            Content = new FontIcon { Glyph = ChatGlyphs.Send, FontSize = 14 },
            Width = 36,
            Height = 36,
            Padding = new Thickness(0),
            MinWidth = 0,
            MinHeight = 0,
            VerticalAlignment = VerticalAlignment.Bottom,
            Margin = new Thickness(0, 0, 0, 2),
            IsEnabled = false,
        };
        Style(_send, ButtonKind.Contained);
        _send.CornerRadius = new CornerRadius(18);
        _send.Translation = default; // flat beside the box: no raised shadow
        _send.Shadow = null;
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(_send, "Send");
        NameHint(_send);
        _send.Click += async (_, _) => await SendAsync();
        var composer = new Grid { ColumnSpacing = 6, Padding = new Thickness(0, 8, 0, 0) };
        composer.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        composer.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        composer.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(ring, 1);
        Grid.SetColumn(_send, 2);
        composer.Children.Add(_hash);
        composer.Children.Add(ring);
        composer.Children.Add(_send);

        MentionPopup.Attach(_box, Suggest); // first: its Enter picks a person before ours sends
        _box.PreviewKeyDown += (_, e) =>
        {
            if (e.Handled || e.Key != VirtualKey.Enter) return;
            if (InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Shift).HasFlag(CoreVirtualKeyStates.Down)) return;
            e.Handled = true;
            _ = SendAsync();
        };
        _box.TextChanged += (_, _) =>
        {
            _send.IsEnabled = !_sending && _box.Text.Trim().Length > 0;
            var caret = _box.SelectionStart;
            if (ChatView.HashTyped(_box.Text, caret))
            {
                _hashAt = caret - 1;
                _ = OpenIssuesAsync(_box);
            }
        };
        _issuePicker.Changed += key =>
        {
            var (text, caret) = ChatView.PutKey(_box.Text, _box.SelectionStart, key, _hashAt);
            _box.Text = text;
            _box.SelectionStart = Math.Min(caret, text.Length);
            _hashAt = null;
        };
        _issuePicker.Closed += () =>
        {
            _hashAt = null;
            _box.Focus(FocusState.Programmatic);
        };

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
    public void FocusBox() => _box.Focus(FocusState.Programmatic);

    /// <summary>A card drawn in place of a message's bubble (a meeting), or null; set before the first chat opens.</summary>
    public Func<ChatPost, FrameworkElement?>? Special { get; set; }

    /// <summary>Raised after the messages changed (opened, added, edited): views that list a chat's issues follow.</summary>
    public event Action? MessagesChanged;

    /// <summary>The messages on screen, oldest first.</summary>
    public IReadOnlyList<ChatPost> Posts => _posts;

    /// <summary>
    /// Opens a chat: its latest messages from Teams (the same chat again: only what's new is added), its draft back in
    /// the box, and read when it had something unread.
    /// </summary>
    public async Task OpenAsync(ChatThread chat)
    {
        var same = Chat?.Id == chat.Id;
        if (!same)
        {
            if (Chat is { } old) _drafts[old.Id] = _box.Text;
            Clear();
            _box.Text = _drafts.GetValueOrDefault(chat.Id, "");
        }
        var run = ++_openRun;
        Chat = chat;
        ShowHeader();
        if (_posts.Count == 0)
        {
            _skeleton.Visibility = Visibility.Visible;
            _empty.Visibility = Visibility.Collapsed;
        }
        var watch = Stopwatch.StartNew();
        var page = await TeamsChat.Instance.OpenAsync(chat.Id);
        if (run != _openRun) return;
        _skeleton.Visibility = Visibility.Collapsed;
        if (!page.Ok)
        {
            Toast(_root, page.Error ?? "Couldn't read this chat.", error: true);
            Layout();
            return;
        }
        if (!same || _posts.Count == 0) _earlier = page.Value!.Earlier;
        Take(page.Value!.Messages, toEnd: !same);
        Log.Write($"timing: chat opened ({_posts.Count} messages) in {watch.ElapsedMilliseconds} ms");
        ShowLive();
        ChatIssues.Ensure();
        if (TeamsChat.Instance.Chats.FirstOrDefault(c => c.Id == chat.Id) is { Unread: true }) MarkRead();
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
        if (change.Added.Count + change.Edited.Count > 0) Take(change.Added.Concat(change.Edited), toEnd: false);
        foreach (var id in change.Removed)
        {
            var i = _posts.FindIndex(p => p.Id == id);
            if (i < 0) continue;
            _posts[i] = _posts[i] with { Deleted = true, Text = "", Files = [] };
            if (_views.TryGetValue(id, out var view)) view.Show(_posts[i]);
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
        var post = ChatView.LiveMeetingPost(_posts, live);
        foreach (var (id, card) in _meetings) card.SetLive(id == post?.Id);
        if (live is null)
        {
            SetBar(null);
            return;
        }
        var myId = _posts.FirstOrDefault(p => p.Mine)?.FromId ?? (live.ByName == TeamsClock.Instance.MyName ? live.ById : null);
        _liveBar.Show(live, ChatView.JoinTarget(_posts, chat, live), myId);
        SetBar(_liveBar.Root);
    }

    /// <summary>A meeting post's card (kept by id), in place of its bubble.</summary>
    private FrameworkElement? MeetingCard(ChatPost post)
    {
        if (post.Meeting is null) return null;
        if (_meetings.TryGetValue(post.Id, out var card)) card.Show(post);
        else _meetings[post.Id] = card = new ChatMeetingCard(post, _background);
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
            if (meeting.Posted is { } post && Chat?.Id == chat.Id) Take([post], toEnd: true);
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
        if (_subtitle.Text != line) _subtitle.Text = line;
        _subtitle.Visibility = line.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        foreach (var view in _views.Values) view.ShowPresence();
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
        foreach (var (button, showFor) in _shownFor) button.Visibility = showFor(chat) ? Visibility.Visible : Visibility.Collapsed;
        ShowPresence();
    }

    private void Clear()
    {
        _openRun++;
        _views.Clear();
        _days.Clear();
        _posts.Clear();
        _meetings.Clear();
        SetBar(null);
        _list.Children.Clear();
        _earlier = null;
        _hashAt = null;
    }

    /// <summary>Messages read or heard: new ones placed, changed ones changed in place.</summary>
    private void Take(IEnumerable<ChatPost> posts, bool toEnd)
    {
        var atEnd = AtEnd();
        var added = false;
        foreach (var p in posts)
        {
            var i = _posts.FindIndex(x => x.Id == p.Id);
            if (i < 0)
            {
                _posts.Add(p);
                added = true;
                continue;
            }
            var was = _posts[i];
            if (was.Modified == p.Modified && was.Text == p.Text && was.Deleted == p.Deleted && was.Files.Count == p.Files.Count) continue;
            _posts[i] = p;
            if (_views.TryGetValue(p.Id, out var view)) view.Show(p);
        }
        if (added) _posts.Sort((a, b) => a.At.CompareTo(b.At));
        Layout();
        if (toEnd || (added && atEnd)) ScrollToEnd();
        if (_posts.Any(p => p.Meeting is not null)) ShowLive();
        MessagesChanged?.Invoke();
    }

    /// <summary>
    /// The messages in order with a day line before each day, each message told where it stands in its run. Builds
    /// only messages it hasn't; the panel's children change only where the order did (added at the end or the top).
    /// </summary>
    private void Layout()
    {
        var watch = Stopwatch.StartNew();
        var group = Chat?.Kind == ChatKind.Group;
        var now = DateTimeOffset.Now;
        var seq = new List<UIElement>(_posts.Count + 4);
        var built = 0;
        ChatPost? prev = null;
        for (var i = 0; i < _posts.Count; i++)
        {
            var p = _posts[i];
            if (ChatView.NewDay(prev?.At, p.At)) seq.Add(DayLine(p.At, now));
            if (!_views.TryGetValue(p.Id, out var view))
            {
                view = new ChatMessageView(p, group, _bubbleMax, _background, Special);
                _views[p.Id] = view;
                built++;
            }
            var next = i + 1 < _posts.Count ? _posts[i + 1] : null;
            view.SetRun(ChatView.StartsRun(prev, p), next is null || ChatView.StartsRun(p, next));
            seq.Add(view.Root);
            prev = p;
        }
        Arrange(_list, seq);
        _empty.Visibility = _posts.Count == 0 && _skeleton.Visibility != Visibility.Visible ? Visibility.Visible : Visibility.Collapsed;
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

    private TextBlock DayLine(DateTimeOffset at, DateTimeOffset now)
    {
        var day = at.ToLocalTime().Date;
        var text = ChatView.Day(at, now);
        if (_days.TryGetValue(day, out var line))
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
        _days[day] = line;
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
        var max = Math.Max(180, Math.Floor((width - 40) * 0.78));
        if (Math.Abs(max - _bubbleMax) < 1) return;
        _bubbleMax = max;
        foreach (var view in _views.Values) view.SetMaxWidth(max);
    }

    /// <summary>Scrolled to the top: the page of messages before, the view kept where it was.</summary>
    private async Task EarlierAsync()
    {
        if (_loadingEarlier || _earlier is not { } before || Chat is not { } chat) return;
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
            _earlier = page.Value!.Earlier;
            var height = _scroll.ExtentHeight;
            var offset = _scroll.VerticalOffset;
            Take(page.Value.Messages, toEnd: false);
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

    private async Task SendAsync()
    {
        var text = _box.Text.Trim();
        if (text.Length == 0 || _sending || Chat is not { } chat) return;
        _sending = true;
        _send.IsEnabled = false;
        try
        {
            var sent = await TeamsChat.Instance.SendAsync(chat.Id, text, ChatView.Mentioned(text, chat.Members));
            if (!sent.Ok)
            {
                Toast(_root, sent.Error ?? "Couldn't send.", error: true);
                return;
            }
            if (Chat?.Id != chat.Id) return;
            _box.Text = "";
            _drafts.Remove(chat.Id);
            Take([sent.Value!], toEnd: true);
            // Nothing checks for messages (the checker is off): read the chat again for replies that came meanwhile.
            if (!TeamsChat.Instance.Checking) await OpenAsync(chat);
        }
        finally
        {
            _sending = false;
            _send.IsEnabled = _box.Text.Trim().Length > 0;
        }
    }

    /// <summary>@ in the box: the chat's members, by the word that mentions them.</summary>
    private IReadOnlyList<Crew.Core.Issues.MentionSuggestion> Suggest(string partial)
    {
        if (Chat is not { } chat) return [];
        var words = ChatView.MentionNames(chat.Members);
        return chat.Members
            .Where(m => partial.Length == 0
                || words[m.UserId].StartsWith(partial, StringComparison.OrdinalIgnoreCase)
                || m.Name.Split(' ', StringSplitOptions.RemoveEmptyEntries).Any(w => w.StartsWith(partial, StringComparison.OrdinalIgnoreCase)))
            .Take(8)
            .Select(m => new Crew.Core.Issues.MentionSuggestion(words[m.UserId], words[m.UserId] == m.Name ? m.Name : $"@{words[m.UserId]} · {m.Name}", false))
            .ToList();
    }

    /// <summary># typed (or the # button): the projects' open issues to search; the pick goes in the box.</summary>
    private async Task OpenIssuesAsync(FrameworkElement anchor)
    {
        IReadOnlyList<Crew.Core.Jira.JiraIssue> open;
        try { open = AppHost.Instance.OpenIssues.Kept ?? await AppHost.Instance.OpenIssues.ListAsync(); }
        catch (Exception ex)
        {
            Toast(_root, "Couldn't read the issues: " + ex.Message, error: true);
            return;
        }
        if (open.Count == 0)
        {
            Toast(_root, "No open issues in your projects.");
            return;
        }
        _issuePicker.Set(open.Select(i => new SearchPicker.Choice(i.Key, $"{i.Key}  {i.Summary}", Note: i.Status,
            Icon: () => new FontIcon { Glyph = Glyphs.Type(i.Type ?? "task") })).ToList(), "");
        _issuePicker.OpenAt(anchor);
    }
}
