using Crew.App.Services;
using Crew.Core.Settings;
using Crew.Core.Teams;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Shapes;
using static Crew.App.Views.WindowHelpers;

namespace Crew.App.Views;

/// <summary>
/// The Chats tab's right pane: who the chat is with (their face, clock state, Call, Video, Teams, and Issues: their open
/// issues in a popup at the button), the next meeting you're both in (with Join), what they have in progress, their open
/// pull requests, and the issues named in this chat; for a group, its members with their clock state,
/// Add and Rename. Its cards and rows are kept by key: a new message, a change to an issue or someone's clock changes
/// only what it touches.
/// </summary>
internal sealed class ChatDetails
{
    private readonly string _background;
    private readonly Grid _faceHolder = new() { Width = 64, Height = 64, HorizontalAlignment = HorizontalAlignment.Center };
    private PresenceFace? _face;
    private GroupFaces? _groupFaces;
    private readonly TextBlock _name;
    private readonly TextBlock _line;
    private readonly Ellipse _dot = Presence.Dot(8);
    private readonly StackPanel _lineRow;
    private readonly StackPanel _buttons = new() { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Center };
    private readonly Button _teams;
    private readonly Button _call;
    private readonly Button _video;
    private readonly Button _issues;
    private readonly StackPanel _nextBlock;
    private readonly Border _nextHolder = new();
    private MeetingRow? _nextRow;
    private readonly StackPanel _prsBlock;
    private readonly StackPanel _prs = new() { Spacing = 2 };
    private readonly Dictionary<string, Button> _prRows = [];
    private readonly StackPanel _filesBlock;
    private readonly TextBlock _filesHead = ChatSession.Caps("Shared files");
    private readonly StackPanel _files = new() { Spacing = 6 };
    private readonly Dictionary<string, FrameworkElement> _fileChips = [];
    private readonly Button _add;
    private readonly Button _rename;
    private readonly StackPanel _membersBlock;
    private readonly StackPanel _members = new() { Spacing = 4 };
    private readonly Dictionary<string, MemberRow> _memberRows = [];
    private readonly StackPanel _progressBlock;
    private readonly StackPanel _progress = new() { Spacing = 8 };
    private readonly StackPanel _inChatBlock;
    private readonly StackPanel _inChat = new() { Spacing = 8 };
    private readonly Dictionary<string, ChatIssueCard> _progressCards = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, ChatIssueCard> _inChatCards = new(StringComparer.OrdinalIgnoreCase);
    private readonly StackPanel _body;
    private ChatThread? _chat;
    private TeamMember? _member;
    private Flyout? _issuesFlyout;
    private readonly StackPanel _issuesList = new() { Spacing = 16 };
    private readonly StackPanel _issuesSkeleton = new() { Spacing = 10 };
    private readonly TextBlock _issuesTitle = new() { FontSize = 15, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly TextBlock _issuesNone = new() { FontSize = 12.5, Text = "No open issues" };
    private readonly Dictionary<string, ChatIssueCard> _issueCards = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, (StackPanel Root, TextBlock Head, StackPanel Cards)> _issueGroups = new(StringComparer.OrdinalIgnoreCase);
    private int _issuesRun;

    public ChatDetails(string background)
    {
        _background = background;
        var t = Theme.Current;
        _name = new TextBlock
        {
            FontSize = 16,
            FontWeight = FontWeights.SemiBold,
            Foreground = Theme.B(t.Text1),
            TextAlignment = TextAlignment.Center,
            TextWrapping = TextWrapping.Wrap,
            HorizontalAlignment = HorizontalAlignment.Center,
        };
        _line = new TextBlock { FontSize = 12, Foreground = Theme.B(t.Text2), VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
        _lineRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, HorizontalAlignment = HorizontalAlignment.Center, Children = { _dot, _line } };
        _call = IconButton(ChatGlyphs.Call, "Call");
        _call.Click += async (_, _) => await CallAsync(_call, video: false);
        _video = IconButton(ChatGlyphs.Video, "Video call");
        _video.Click += async (_, _) => await CallAsync(_video, video: true);
        _teams = CrewButton(Glyphs.OpenOutside, "Teams");
        _teams.Click += async (_, _) => await ChatSession.OpenInTeamsAsync(_teams, _chat?.WebUrl);
        Hint(_teams, "Open this chat in Teams");
        _issues = CrewButton(ChatGlyphs.Issues, "Issues");
        _issues.Click += (_, _) => _ = OpenIssuesAsync();
        Hint(_issues, "Their open issues");
        _add = CrewButton(ChatGlyphs.Add, "Add");
        _add.Click += (_, _) => OpenAdd();
        Hint(_add, "Add people to this chat");
        _rename = CrewButton(ChatGlyphs.Rename, "Rename");
        _rename.Click += (_, _) => OpenRename();
        // A person's four fit the pane's 268 px on one line (they ran over it, and Issues was cut off).
        foreach (var b in new[] { _call, _video }) { b.Width = b.Height = 32; b.Padding = new Thickness(0); }
        foreach (var b in new[] { _teams, _issues, _add, _rename }) { b.Height = 32; b.Padding = new Thickness(10, 0, 11, 0); }
        _buttons.Children.Add(_call);
        _buttons.Children.Add(_video);
        _buttons.Children.Add(_teams);
        _buttons.Children.Add(_issues);
        _buttons.Children.Add(_add);
        _buttons.Children.Add(_rename);
        _membersBlock = new StackPanel { Spacing = 10, Children = { ChatSession.Caps("Members"), _members } };
        _progressBlock = new StackPanel { Spacing = 10, Children = { ChatSession.Caps("In progress"), _progress } };
        _nextBlock = new StackPanel { Spacing = 10, Children = { ChatSession.Caps("Next together"), _nextHolder }, Visibility = Visibility.Collapsed };
        _prsBlock = new StackPanel { Spacing = 6, Children = { ChatSession.Caps("Open pull requests"), _prs }, Visibility = Visibility.Collapsed };
        _filesBlock = new StackPanel { Spacing = 10, Children = { _filesHead, _files }, Visibility = Visibility.Collapsed };
        _buttons.Spacing = 6;
        _inChatBlock = new StackPanel { Spacing = 10, Children = { ChatSession.Caps("In this chat"), _inChat } };
        var top = new StackPanel { Spacing = 8, Children = { _faceHolder, _name, _lineRow } };
        _body = new StackPanel { Spacing = 20, Padding = new Thickness(16, 20, 16, 20), Children = { top, _buttons, _membersBlock, _nextBlock, _progressBlock, _prsBlock, _inChatBlock, _filesBlock } };
        Root = new ScrollViewer
        {
            Content = _body,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
        };
    }

    public FrameworkElement Root { get; }

    /// <summary>The pane's body, for a part added after the buttons (a group's members).</summary>
    internal StackPanel Body => _body;

    /// <summary>The chat on show.</summary>
    public ChatThread? Chat => _chat;

    /// <summary>A chat (or the same one changed): the person or the group, and their issues.</summary>
    public void Show(ChatThread chat)
    {
        _chat = chat;
        FrameworkElement face;
        if (chat.Kind == ChatKind.Group)
        {
            _groupFaces ??= new GroupFaces(chat.Members, 64, _background);
            _groupFaces.Show(chat.Members);
            face = _groupFaces.Root;
            _member = null;
        }
        else
        {
            _face ??= new PresenceFace(chat.With?.Name, 64, _background);
            _face.Rename(chat.With?.Name);
            face = _face.Root;
            _member = chat.With is { } with ? ChatView.JiraOf(with, AppHost.Instance.Settings.Team, PeopleNames.EmailOf) : null;
        }
        if (_faceHolder.Children.Count != 1 || !ReferenceEquals(_faceHolder.Children[0], face))
        {
            _faceHolder.Children.Clear();
            _faceHolder.Children.Add(face);
        }
        if (_name.Text != chat.Title) _name.Text = chat.Title;
        var group = chat.Kind == ChatKind.Group;
        _issues.Visibility = _member is null ? Visibility.Collapsed : Visibility.Visible;
        _teams.Visibility = chat.WebUrl is { Length: > 0 } && !group ? Visibility.Visible : Visibility.Collapsed;
        _call.Visibility = _video.Visibility = !group && chat.With?.Email is { Length: > 0 } ? Visibility.Visible : Visibility.Collapsed;
        _add.Visibility = _rename.Visibility = _membersBlock.Visibility = group ? Visibility.Visible : Visibility.Collapsed;
        ShowPresence();
        ShowInProgress();
        ShowNext(DateTimeOffset.Now);
        ShowPrs();
    }

    /// <summary>Call or Video: Teams starts a call with the person.</summary>
    private async Task CallAsync(Button at, bool video)
    {
        if (_chat?.With?.Email is not { Length: > 0 } email) return;
        await ChatSession.OpenInTeamsAsync(at, ChatView.CallLink(email, video), "Teams has no address for them.");
    }

    /// <summary>
    /// The next meeting the person and the user are both in, from the meetings Crew has read (the next hours, this week):
    /// the calendar's own row, with Join. Hidden in a group or when there's none.
    /// </summary>
    public void ShowNext(DateTimeOffset now)
    {
        var email = _chat?.Kind == ChatKind.Group ? null : _chat?.With?.Email;
        var zone = TeamsCalendar.Zone;
        var known = TeamsCalendar.Instance.Upcoming
            .Concat(TeamsCalendar.Instance.Cached(CalendarRange.Week(CalendarRange.Today(now, zone), zone))?.Events ?? [])
            .Concat(TeamsCalendar.Instance.Cached(CalendarRange.Week(CalendarRange.Today(now, zone).AddDays(7), zone))?.Events ?? [])
            .DistinctBy(e => e.Id);
        var next = CalendarAgenda.NextWith(known, email, now);
        _nextBlock.Visibility = next is null ? Visibility.Collapsed : Visibility.Visible;
        if (next is null) return;
        if (_nextRow is null)
        {
            _nextRow = new MeetingRow(next, row => row.ShowDetails(!row.Open));
            _nextHolder.Child = _nextRow.Root;
        }
        else if (!_nextRow.Event.SameAs(next)) _nextRow.Update(next, now);
        else _nextRow.Tick(now);
    }

    /// <summary>
    /// Their open pull requests, from the lists the Pull Requests page keeps (no call to GitHub): the ones whose
    /// author's login holds their first and last names (<see cref="ChatView.IsLoginOf"/>). A row opens it beside the list.
    /// </summary>
    public void ShowPrs()
    {
        var name = _chat?.Kind == ChatKind.Group ? null : _chat?.With?.Name;
        var theirs = name is null ? [] : PullRequestsPage.KeptOpen().Where(p => ChatView.IsLoginOf(p.Pr.Author, name)).Take(5).ToList();
        var seq = new List<UIElement>(theirs.Count);
        foreach (var pr in theirs)
        {
            var key = pr.Repo.ToLowerInvariant() + "#" + pr.Pr.Number;
            if (!_prRows.TryGetValue(key, out var row)) _prRows[key] = row = PrRow(pr);
            ((TextBlock)((StackPanel)row.Content).Children[1]).Text = $"#{pr.Pr.Number} {pr.Pr.Title}";
            seq.Add(row);
        }
        ChatThreadView.Arrange(_prs, seq);
        _prsBlock.Visibility = theirs.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private static Button PrRow(Crew.Core.Git.PrDetails pr)
    {
        var t = Theme.Current;
        var row = new Button
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Left,
            Padding = new Thickness(6, 5, 6, 5),
            MinHeight = 0,
            CornerRadius = new CornerRadius(6),
            Content = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 8,
                Children =
                {
                    new FontIcon { Glyph = "\uE8AB", FontSize = 13, Foreground = Theme.B(Theme.TextOn(t.Success)) },
                    new TextBlock { FontSize = 12.5, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 230 },
                },
            },
        };
        Paint(row, Theme.B(t.Card, 0), Theme.B(t.Card2), Theme.B(t.Card2), Theme.B(t.Text1), Theme.B(t.Text1), Theme.B(t.Card, 0), Theme.B(t.Card, 0));
        row.Click += (_, _) => App.OpenPrInPanel(pr.Repo, pr.Pr.Number);
        Hint(row, "Open pull request");
        return row;
    }

    /// <summary>The clock changed: the state line and the dot.</summary>
    public void ShowPresence()
    {
        if (_chat is not { } chat) return;
        string line;
        if (chat.Kind == ChatKind.Group)
        {
            line = ChatView.HeadCount(chat, TeamsClock.Instance.Team, ChatSession.MeOnline);
            Presence.PaintDot(_dot, null);
        }
        else
        {
            var clock = ChatSession.Clock(chat.With?.UserId);
            _face?.Show(clock);
            Presence.PaintDot(_dot, clock?.State);
            line = ChatView.PresenceLine(clock);
        }
        if (_line.Text != line) _line.Text = line;
        _lineRow.Visibility = line.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        if (chat.Kind == ChatKind.Group) ShowMembers(chat);
    }

    /// <summary>
    /// The group's members (the user first, then in, on a break, out), each row kept by user id: a clock change
    /// changes its dot and line.
    /// </summary>
    private void ShowMembers(ChatThread chat)
    {
        var team = TeamsClock.Instance.Team;
        var seq = new List<UIElement>(chat.Members.Count + 1);
        var me = TeamsClock.Instance.MyName is { Length: > 0 } my ? my : "You";
        seq.Add(Row(MeId, me + " (you)", MyClock(me), message: false).Root);
        foreach (var m in ChatView.MembersOrder(chat.Members, team))
            seq.Add(Row(m.UserId, m.Name, ChatView.ClockOf(m.UserId, team), message: true).Root);
        ChatThreadView.Arrange(_members, seq);
    }

    private const string MeId = "me"; // the user's row (Graph's ids are GUIDs)

    private MemberRow Row(string userId, string name, TeamClock? clock, bool message)
    {
        if (!_memberRows.TryGetValue(userId, out var row))
            _memberRows[userId] = row = new MemberRow(name, message ? new ChatPerson(userId, name) : null, _background);
        row.Show(name, clock);
        return row;
    }

    /// <summary>The user on the clock, as a teammate's state (null while Crew doesn't know it).</summary>
    private static TeamClock? MyClock(string name)
    {
        var clock = TeamsClock.Instance;
        if (clock.Card is { } c)
            return new TeamClock(MeId, name, c.OnBreak ? ClockState.Break : ClockState.In, c.OnBreak ? c.BreakSince ?? c.ClockedInAt : c.ClockedInAt, c.Place);
        return clock.Known ? new TeamClock(MeId, name, ClockState.Out, DateTimeOffset.MinValue) : null;
    }

    /// <summary>Add: the shared people picker, several at once, then Add; each found in Teams and added.</summary>
    private void OpenAdd()
    {
        if (_chat is not { Kind: ChatKind.Group } chat) return;
        var s = AppHost.Instance.Settings;
        // The team, without the user and those already in the chat.
        var inChat = chat.Members.Select(m => ChatView.JiraOf(m, s.Team, PeopleNames.EmailOf)?.AccountId).OfType<string>().ToHashSet();
        var team = s.Team.Where(m => m.AccountId != s.MyAccountId && !inChat.Contains(m.AccountId)).ToList();
        var picker = new PeoplePicker(pickGroups: false) { Multiple = true, Placeholder = "Add people" };
        picker.SetMany([], team, []);
        if (picker.Root is FrameworkElement pickerRoot) pickerRoot.HorizontalAlignment = HorizontalAlignment.Stretch;
        var go = CrewButton(ChatGlyphs.Add, "Add", primary: true);
        go.IsEnabled = false;
        go.HorizontalAlignment = HorizontalAlignment.Right;
        picker.PickedChanged += picked => go.IsEnabled = picked.Count > 0;
        var flyout = new Flyout
        {
            Content = new StackPanel
            {
                Spacing = 12,
                Width = 280,
                Children =
                {
                    new TextBlock { Text = "Add people", FontSize = 15, FontWeight = FontWeights.SemiBold, Foreground = Theme.B(Theme.Current.Text1) },
                    picker.Root,
                    go,
                },
            },
        };
        go.Click += async (_, _) =>
        {
            var people = picker.Picked.Select(id => team.FirstOrDefault(m => m.AccountId == id)).OfType<TeamMember>().ToList();
            flyout.Hide();
            await AddAsync(chat.Id, people);
        };
        flyout.ShowAt(_add);
    }

    private async Task AddAsync(string chatId, IReadOnlyList<TeamMember> people)
    {
        var added = new List<string>();
        foreach (var m in people)
        {
            var name = PeopleNames.Of(m);
            var person = await TeamsChat.Instance.FindPersonAsync(m.AccountId, name, PeopleNames.EmailOf(m.AccountId));
            if (person is null)
            {
                Toast(_add, $"Couldn't find {name} in Teams.", error: true);
                continue;
            }
            var done = await TeamsChat.Instance.AddMemberAsync(chatId, person);
            if (!done.Ok)
            {
                Toast(_add, done.Error ?? $"Couldn't add {name}.", error: true);
                return;
            }
            added.Add(ChatView.FirstName(name));
        }
        if (added.Count > 0) Toast(_add, "Added " + string.Join(", ", added));
    }

    /// <summary>Rename: the shared name box, with Teams' rules for a chat name.</summary>
    private void OpenRename()
    {
        if (_chat is not { Kind: ChatKind.Group } chat) return;
        var box = new NameBox("Rename chat", "Chat name", "Rename", ChatClient.TopicError)
        {
            Done = async name =>
            {
                var done = await TeamsChat.Instance.RenameAsync(chat.Id, name);
                if (!done.Ok) Toast(_rename, done.Error ?? "Couldn't rename the chat.", error: true);
            },
        };
        box.ShowAt(_rename, chat.Topic ?? "");
    }

    /// <summary>A member: their face with its clock dot, their name and state, and Message (not the user's own row).</summary>
    private sealed class MemberRow
    {
        private readonly PresenceFace _face;
        private readonly TextBlock _name;
        private readonly TextBlock _line;

        public Grid Root { get; } = new() { ColumnSpacing = 10, Padding = new Thickness(0, 4, 0, 4) };

        public MemberRow(string name, ChatPerson? person, string background)
        {
            var t = Theme.Current;
            _face = new PresenceFace(name, 30, background);
            _face.Root.VerticalAlignment = VerticalAlignment.Center;
            _name = new TextBlock { FontSize = 13, Foreground = Theme.B(t.Text1), TextTrimming = TextTrimming.CharacterEllipsis };
            _line = new TextBlock { FontSize = 11.5, Foreground = Theme.B(t.Text2), TextTrimming = TextTrimming.CharacterEllipsis };
            var text = new StackPanel { Spacing = 1, VerticalAlignment = VerticalAlignment.Center, Children = { _name, _line } };
            Root.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            Root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            Root.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            Grid.SetColumn(text, 1);
            Root.Children.Add(_face.Root);
            Root.Children.Add(text);
            if (person is not null)
            {
                var message = ChatWith.Button("Message " + name, 28);
                message.Click += (_, _) => _ = ChatWith.PersonAsync(message, person);
                Grid.SetColumn(message, 2);
                Root.Children.Add(message);
            }
        }

        public void Show(string name, TeamClock? clock)
        {
            if (_name.Text != name) _name.Text = name;
            _face.Show(clock);
            var line = ChatView.PresenceLine(clock);
            if (_line.Text != line) _line.Text = line;
            _line.Visibility = line.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        }
    }

    /// <summary>The person's issues in progress (the projects' open issues assigned to them): shown when there are any.</summary>
    public void ShowInProgress()
    {
        var keys = _member is { } m
            ? ChatIssues.Open.Where(i => i.Assignee?.AccountId == m.AccountId && i.StatusCategory == "indeterminate")
                .OrderByDescending(i => i.Updated).Take(6).Select(i => i.Key).ToList()
            : [];
        ShowCards(_progress, _progressCards, keys, who: false); // all theirs: the pane is about them
        _progressBlock.Visibility = keys.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>The issues the chat's messages name, newest message first, and the files sent in it.</summary>
    public void ShowKeys(IReadOnlyList<ChatPost> posts)
    {
        ShowFiles(posts);
        var keys = ChatView.KeysIn(posts, AppHost.Instance.Settings.ProjectKeys).Take(8).ToList();
        ShowCards(_inChat, _inChatCards, keys);
        _inChatBlock.Visibility = keys.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>Shared files: the files sent in the messages read so far, newest first, each chip kept by its link.</summary>
    private void ShowFiles(IReadOnlyList<ChatPost> posts)
    {
        var files = posts.Where(p => !p.Deleted).OrderByDescending(p => p.At).SelectMany(p => p.Files)
            .DistinctBy(f => f.Url).ToList();
        var seq = new List<UIElement>(Math.Min(files.Count, 6));
        foreach (var file in files.Take(6))
        {
            if (!_fileChips.TryGetValue(file.Url, out var chip)) _fileChips[file.Url] = chip = ChatFileChip.Make(file, HorizontalAlignment.Stretch);
            seq.Add(chip);
        }
        ChatThreadView.Arrange(_files, seq);
        var head = $"SHARED FILES · {files.Count}";
        if (_filesHead.Text != head) _filesHead.Text = head;
        _filesBlock.Visibility = files.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private static void ShowCards(StackPanel panel, Dictionary<string, ChatIssueCard> kept, IReadOnlyList<string> keys, bool who = true)
    {
        var seq = new List<UIElement>(keys.Count);
        foreach (var key in keys)
        {
            if (!kept.TryGetValue(key, out var card)) kept[key] = card = new ChatIssueCard(key, Theme.Current.Card, who);
            seq.Add(card.Root);
        }
        ChatThreadView.Arrange(panel, seq);
    }

    /// <summary>
    /// Issues: the person's open issues in a popup at the button, grouped by status as the board groups them
    /// (<see cref="ChatView.IssuesOf"/>), from the projects' open issues Crew keeps (read once if it hasn't yet:
    /// skeletons meanwhile). Esc or a click outside closes it; a card opens its issue in Crew and closes it. Its cards
    /// and groups are kept by key from one opening to the next.
    /// </summary>
    private async Task OpenIssuesAsync()
    {
        if (_member is not { } m) return;
        var t = Theme.Current;
        if (_issuesFlyout is null)
        {
            _issuesTitle.Foreground = Theme.B(t.Text1);
            _issuesNone.Foreground = Theme.B(t.Text3);
            for (var i = 0; i < 3; i++) _issuesSkeleton.Children.Add(Bone(348, 74, 10));
            var scroll = new ScrollViewer
            {
                Content = new StackPanel { Children = { _issuesSkeleton, _issuesNone, _issuesList } },
                MaxHeight = 520,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                Padding = new Thickness(0, 0, 10, 0),
            };
            _issuesFlyout = new Flyout
            {
                Placement = Microsoft.UI.Xaml.Controls.Primitives.FlyoutPlacementMode.Bottom,
                Content = new StackPanel { Width = 380, Spacing = 12, Children = { _issuesTitle, scroll } },
                FlyoutPresenterStyle = new Style(typeof(FlyoutPresenter))
                {
                    BasedOn = FlyoutBase(),
                    Setters = { new Setter(FrameworkElement.MaxWidthProperty, 420), new Setter(Control.PaddingProperty, new Thickness(14, 14, 4, 14)) },
                },
            };
        }
        var name = ChatView.FirstName(_chat?.With?.Name ?? PeopleNames.Of(m));
        _issuesTitle.Text = name.Length > 0 ? $"{name}'s issues" : "Issues";
        var run = ++_issuesRun;
        var kept = AppHost.Instance.OpenIssues.Kept;
        _issuesSkeleton.Visibility = kept is null ? Visibility.Visible : Visibility.Collapsed;
        _issuesList.Visibility = _issuesNone.Visibility = Visibility.Collapsed;
        if (kept is not null) ShowIssues(m.AccountId, kept);
        _issuesFlyout.ShowAt(_issues);
        if (kept is not null) return;
        IReadOnlyList<Crew.Core.Jira.JiraIssue> open;
        try { open = await AppHost.Instance.OpenIssues.ListAsync(); }
        catch (Exception ex)
        {
            if (run != _issuesRun) return;
            _issuesFlyout.Hide();
            Toast(_issues, "Couldn't read the issues: " + ex.Message, error: true);
            return;
        }
        if (run != _issuesRun || _member?.AccountId != m.AccountId) return;
        ShowIssues(m.AccountId, open);
    }

    /// <summary>The popup's groups and cards for the person, changing only what differs from last time.</summary>
    private void ShowIssues(string accountId, IReadOnlyList<Crew.Core.Jira.JiraIssue> open)
    {
        var watch = System.Diagnostics.Stopwatch.StartNew();
        var groups = ChatView.IssuesOf(open, accountId);
        var built = 0;
        var seq = new List<UIElement>(groups.Count);
        foreach (var g in groups)
        {
            if (!_issueGroups.TryGetValue(g.Key, out var group))
            {
                var head = ChatSession.Caps(g.Title);
                var cards = new StackPanel { Spacing = 8 };
                _issueGroups[g.Key] = group = (new StackPanel { Spacing = 8, Children = { head, cards } }, head, cards);
            }
            var title = $"{g.Title} · {g.Issues.Count}".ToUpperInvariant();
            if (group.Head.Text != title) group.Head.Text = title;
            var row = new List<UIElement>(g.Issues.Count);
            foreach (var i in g.Issues)
            {
                if (!_issueCards.TryGetValue(i.Key, out var card))
                {
                    _issueCards[i.Key] = card = new ChatIssueCard(i.Key, Theme.Current.Card2, who: false);
                    var key = i.Key;
                    card.Clicked += () =>
                    {
                        _issuesFlyout?.Hide();
                        IssueDialog.Show(_issues, key); // the list closed: at its button
                    };
                    built++;
                }
                row.Add(card.Root);
            }
            ChatThreadView.Arrange(group.Cards, row);
            seq.Add(group.Root);
        }
        ChatThreadView.Arrange(_issuesList, seq);
        _issuesSkeleton.Visibility = Visibility.Collapsed;
        _issuesList.Visibility = groups.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        _issuesNone.Visibility = groups.Count > 0 ? Visibility.Collapsed : Visibility.Visible;
        if (built > 3) Log.Write($"timing: chat details' issues drew {built} cards in {watch.ElapsedMilliseconds} ms");
    }
}
