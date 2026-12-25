using Crew.App.Services;
using Crew.Core.Jira;
using Crew.Core.Teams;
using Microsoft.UI.Input;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.System;
using Windows.UI.Core;
using static Crew.App.Views.WindowHelpers;

namespace Crew.App.Views;

/// <summary>
/// The message box at the bottom of a conversation, the same wherever a message is written (a chat, New chat), as the
/// approved design: one rounded frame the column's width (an accent border while you type), the text (Enter sends,
/// Shift+Enter a new line, @ a member or a place in code, "@repo.branch.file:line", # a task, both suggested while
/// typing), what is attached over it, and under it its tools (Emoji, Attach, Link, Task, Pull request), how to send, and Send. What a send does is its host's
/// (<see cref="Send"/>): the box empties when the host says it went.
/// </summary>
internal sealed class ChatComposer
{
    private readonly TextBox _box;
    private readonly Button _send;
    private readonly Button _hash;
    private readonly Button _emoji;
    private readonly Button _pr;
    private readonly SearchPicker _issuePicker = new("", "Search issues") { Command = true };
    private readonly SearchPicker _prPicker = new("", "Search pull requests") { Command = true };
    private Flyout? _emojiFlyout;
    private readonly Button _attach, _link;
    private readonly AttachedFiles _files;
    private readonly Border _allow;
    private readonly Button _allowGo;
    private int? _hashAt;
    private bool _sending;

    public ChatComposer()
    {
        var t = Theme.Current;
        _box = ComposerKit.Prompt("Message", 13, 18, 1, 6);
        _box.IsSpellCheckEnabled = true;

        // The tools under the text: the shared small square buttons, each named on a long hover.
        _emoji = ToolButton(ChatGlyphs.Emoji, "Emoji", 14, 28);
        _emoji.Click += (_, _) => OpenEmoji();
        _attach = ToolButton(ChatGlyphs.Attach, "Attach", 14, 28);
        _attach.Click += async (_, _) => await _files!.PickAsync();
        _link = ToolButton(ChatGlyphs.Link, "Add a link", 14, 28);
        _link.Click += (_, _) => OpenLink();
        _hash = ToolButton(ChatGlyphs.Task, "Add a task", 14, 28);
        _hash.Click += async (_, _) => { _hashAt = null; await OpenIssuesAsync(_hash); };
        _pr = ToolButton(ChatGlyphs.PullRequest, "Add a pull request", 14, 28);
        _pr.Click += (_, _) => OpenPrs();
        var tools = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 2, VerticalAlignment = VerticalAlignment.Center, Children = { _emoji, _attach, _link, _hash, _pr } };
        var how = new TextBlock
        {
            Text = "Enter to send · Shift+Enter new line",
            FontSize = 11.5,
            Foreground = Theme.B(t.Text3),
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(10, 0, 8, 0),
        };

        _send = new Button
        {
            Content = new FontIcon { Glyph = ChatGlyphs.Send, FontSize = 14 },
            Width = 34,
            Height = 28,
            Padding = new Thickness(0),
            MinWidth = 0,
            MinHeight = 0,
            VerticalAlignment = VerticalAlignment.Center,
            IsEnabled = false,
        };
        // Accent, as the design's; nothing to send yet: the same accent, soft, so it never looks switched off.
        Paint(_send, Theme.B(t.Accent), Theme.B(t.AccentHover), Theme.B(t.AccentPressed), Theme.B(t.OnAccent), Theme.B(t.OnAccent),
            Theme.B(t.Page, 0), Theme.B(t.Page, 0), bgDisabled: Theme.Soft(t.Accent), fgDisabled: Theme.B(t.AccentText));
        _send.BorderThickness = new Thickness(0);
        _send.CornerRadius = new CornerRadius(7);
        _send.Translation = default; // flat in the box: no raised shadow
        _send.Shadow = null;
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(_send, "Send");
        NameHint(_send);
        _send.Click += async (_, _) => await SendAsync();

        var foot = new Grid { Margin = new Thickness(0, 4, 0, 0) };
        foot.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        foot.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        foot.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(how, 1);
        Grid.SetColumn(_send, 2);
        foot.Children.Add(tools);
        foot.Children.Add(how);
        foot.Children.Add(_send);
        var inside = new Grid();
        for (var i = 0; i < 3; i++) inside.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _files = new AttachedFiles(why => Toast(Root!, why, error: true), large: true) { Most = ChatLimits.FileBytes, Limit = ChatLimits.Files };
        _files.AcceptPaste(_box);
        _files.Changed += () => _ = FilesChangedAsync();
        _files.Root.Margin = new Thickness(0, 0, 0, 6);
        Grid.SetRow(_box, 1);
        Grid.SetRow(foot, 2);
        // Replying: who and what, over the text, with ✕ to send a plain message instead.
        var stop = ToolButton("\uE711", "Cancel reply", 10, 22);
        stop.Click += (_, _) => { ReplyTo = null; Focus(); };
        _replying.TextTrimming = TextTrimming.CharacterEllipsis;
        _replying.VerticalAlignment = VerticalAlignment.Center;
        var reply = new Grid { ColumnSpacing = 8 };
        reply.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        reply.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(stop, 1);
        reply.Children.Add(_replying);
        reply.Children.Add(stop);
        _replyBar = new Border
        {
            BorderBrush = Theme.B(t.Accent),
            BorderThickness = new Thickness(3, 0, 0, 0),
            Padding = new Thickness(10, 2, 0, 2),
            Margin = new Thickness(0, 0, 0, 6),
            Visibility = Visibility.Collapsed,
            Child = reply,
        };
        inside.Children.Add(new StackPanel { Children = { _replyBar, _files.Root } });
        inside.Children.Add(_box);
        inside.Children.Add(foot);
        // One frame the column's whole width: the text, then its tools; an accent border while you type in it.
        var (ring, frame) = ComposerKit.Frame(inside, _box, t.Card, 10, new Thickness(10, 8, 8, 8), 2);
        frame.Tapped += (_, e) => { if (e.OriginalSource is not Button) _box.Focus(FocusState.Pointer); }; // the frame is the box
        // Files wait for the user's one-time Allow (pictures don't need it): over the box while one is attached.
        _allowGo = CrewButton("\uE73E", "Allow", primary: true);
        _allowGo.VerticalAlignment = VerticalAlignment.Center;
        _allowGo.Click += async (_, _) => await AllowAsync();
        var words = new StackPanel
        {
            Spacing = 2,
            VerticalAlignment = VerticalAlignment.Center,
            Children =
            {
                new TextBlock { Text = "Allow Crew to send files", FontSize = 13, FontWeight = FontWeights.SemiBold, Foreground = Theme.B(t.Text1), TextWrapping = TextWrapping.Wrap },
                new TextBlock { Text = "Teams keeps chat files in your OneDrive. Crew shares each one with this chat only.", FontSize = 12, Foreground = Theme.B(t.Text2), TextWrapping = TextWrapping.Wrap },
            },
        };
        var ask = new Grid { ColumnSpacing = 12 };
        ask.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        ask.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(_allowGo, 1);
        ask.Children.Add(words);
        ask.Children.Add(_allowGo);
        _allow = new Border
        {
            Background = Theme.B(t.Card2),
            BorderBrush = Theme.B(t.Border),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(14, 10, 10, 10),
            Visibility = Visibility.Collapsed,
            Child = ask,
        };
        Root = new Border { Padding = new Thickness(0, 8, 0, 0), Child = new StackPanel { Spacing = 8, Children = { _allow, ring } } };

        // First: their Enter picks a person, a place in code or a task before ours sends.
        MentionPopup.Attach(_box, Suggest, refresh: update => _refreshAt = update);
        MentionPopup.Attach(_box, Tasks, '#', refresh: update => _refreshTasks = update);
        void Refresh() => _box.DispatcherQueue.TryEnqueue(() => _refreshAt?.Invoke());
        _box.Loaded += (_, _) => ChatCode.Read += Refresh;
        _box.Unloaded += (_, _) => ChatCode.Read -= Refresh;
        _box.PreviewKeyDown += (_, e) =>
        {
            if (e.Handled || e.Key != VirtualKey.Enter) return;
            if (InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Shift).HasFlag(CoreVirtualKeyStates.Down)) return;
            e.Handled = true;
            _ = SendAsync();
        };
        _box.TextChanged += (_, _) => ShowSend();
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
        _prPicker.Changed += url => Insert(url);
        _prPicker.Closed += () => _box.Focus(FocusState.Programmatic);
    }

    /// <summary>Puts <paramref name="text"/> in the box at the caret, a space either side where it would touch a word.</summary>
    private void Insert(string text)
    {
        var at = Math.Clamp(_box.SelectionStart, 0, _box.Text.Length);
        var before = at > 0 && !char.IsWhiteSpace(_box.Text[at - 1]) ? " " : "";
        var after = at < _box.Text.Length && !char.IsWhiteSpace(_box.Text[at]) ? " " : at == _box.Text.Length ? " " : "";
        _box.Text = _box.Text[..at] + before + text + after + _box.Text[at..];
        _box.SelectionStart = at + before.Length + text.Length + after.Length;
        _box.Focus(FocusState.Programmatic);
    }

    /// <summary>A file among what is attached (not a picture): it goes through OneDrive, once allowed.</summary>
    private bool NeedsFiles => _files.Files.Any(f => !ChatPictures.InMessage(f));

    private async Task FilesChangedAsync()
    {
        ShowSend();
        if (NeedsFiles) await TeamsChat.Instance.CheckFilesAllowedAsync();
        _allow.Visibility = NeedsFiles && TeamsChat.Instance.FilesAllowed != true ? Visibility.Visible : Visibility.Collapsed;
        ShowSend();
    }

    private async Task AllowAsync()
    {
        _allowGo.IsEnabled = false;
        try
        {
            if (await TeamsChat.Instance.AllowFilesAsync() is { } why) Toast(Root, why, error: true);
        }
        finally { _allowGo.IsEnabled = true; }
        await FilesChangedAsync();
        Focus();
    }

    /// <summary>What is attached now (a chat's draft going in or out).</summary>
    public IReadOnlyList<UploadFile> Files
    {
        get => _files.Files.ToList();
        set
        {
            _files.Clear();
            _files.Add(value);
        }
    }

    /// <summary>Attaches files (dropped on the conversation).</summary>
    public void Attach(IReadOnlyList<UploadFile> files)
    {
        _files.Add(files);
        Focus();
    }

    /// <summary>Link: the words and the address, put in the box as "[words](address)" (an address alone as it is).</summary>
    private void OpenLink()
    {
        var (start, length) = (_box.SelectionStart, _box.SelectionLength);
        var text = new TextBox { Text = _box.SelectedText.Trim(), Width = 300 };
        var address = new TextBox { Width = 300, PlaceholderText = "https://" };
        var add = CrewButton(ChatGlyphs.Add, "Add", primary: true);
        add.HorizontalAlignment = HorizontalAlignment.Right;
        var flyout = new Flyout
        {
            Placement = Microsoft.UI.Xaml.Controls.Primitives.FlyoutPlacementMode.TopEdgeAlignedLeft,
            Content = new StackPanel { Spacing = 12, Children = { Field("Text", text), Field("Address", address), add } },
        };
        if (FlyoutBase() is { } look) flyout.FlyoutPresenterStyle = look;
        void Go()
        {
            if (ChatText.WebAddress(address.Text) is not { } url)
            {
                Toast(add, "That isn't a web address.", error: true);
                return;
            }
            flyout.Hide();
            // In place of the words that were selected.
            _box.Text = _box.Text.Remove(Math.Min(start, _box.Text.Length), Math.Min(length, Math.Max(0, _box.Text.Length - start)));
            _box.SelectionStart = start;
            Insert(text.Text.Trim() is { Length: > 0 } words ? ChatText.LinkMarkup(words, url) : url);
        }
        add.Click += (_, _) => Go();
        void OnEnter(object _, Microsoft.UI.Xaml.Input.KeyRoutedEventArgs e)
        {
            if (e.Key != VirtualKey.Enter) return;
            e.Handled = true;
            Go();
        }
        text.KeyDown += OnEnter;
        address.KeyDown += OnEnter;
        flyout.Opened += (_, _) => (text.Text.Length > 0 ? address : text).Focus(FocusState.Programmatic);
        flyout.ShowAt(_link);
    }

    /// <summary>The faces people use most, in the emoji font: one click puts one in the box.</summary>
    private static readonly string[] Faces =
    [
        "👍", "👌", "🙏", "👏", "🙌", "💪", "👀", "✅",
        "😀", "😂", "🙂", "😉", "😅", "🤔", "😮", "😢",
        "❤️", "🔥", "🎉", "🚀", "💯", "⭐", "☕", "🐛",
    ];

    /// <summary>Emoji: a small grid of faces at the button (built the first time).</summary>
    private void OpenEmoji()
    {
        if (_emojiFlyout is null)
        {
            var grid = new Grid { RowSpacing = 2, ColumnSpacing = 2 };
            const int across = 8;
            for (var c = 0; c < across; c++) grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            for (var r = 0; r < (Faces.Length + across - 1) / across; r++) grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var flyout = new Flyout { Placement = Microsoft.UI.Xaml.Controls.Primitives.FlyoutPlacementMode.TopEdgeAlignedLeft, Content = grid };
            for (var i = 0; i < Faces.Length; i++)
            {
                var face = Faces[i];
                var b = ToolButton(new TextBlock { Text = face, FontSize = 18, FontFamily = new Microsoft.UI.Xaml.Media.FontFamily("Segoe UI Emoji") }, face, 36);
                b.Click += (_, _) =>
                {
                    flyout.Hide();
                    Insert(face);
                };
                Grid.SetRow(b, i / across);
                Grid.SetColumn(b, i % across);
                grid.Children.Add(b);
            }
            if (FlyoutBase() is { } look) flyout.FlyoutPresenterStyle = look;
            _emojiFlyout = flyout;
        }
        _emojiFlyout.ShowAt(_emoji);
    }

    /// <summary>Pull request: the open ones Crew has read, to search; the pick's link goes in the box (it shows as a card).</summary>
    private void OpenPrs()
    {
        var open = PullRequestsPage.KeptOpen();
        if (open.Count == 0)
        {
            Toast(Root, "No open pull requests yet: open Pull Requests once.");
            return;
        }
        _prPicker.Set(open.Select(p => new SearchPicker.Choice(p.Pr.Url, $"#{p.Pr.Number}  {p.Pr.Title}", Note: p.Repo,
            Icon: () => new FontIcon { Glyph = ChatGlyphs.PullRequest })).ToList(), "");
        _prPicker.OpenAt(_pr);
    }

    public FrameworkElement Root { get; }

    /// <summary>A message bubble's widest share of the conversation (the conversation itself takes the column's width).</summary>
    public const double ChatThreadMax = 880;

    /// <summary>The text in the box (a chat's draft going in or out).</summary>
    public string Text
    {
        get => _box.Text;
        set => _box.Text = value;
    }

    /// <summary>The box's placeholder: who the message goes to ("Message Layla", <see cref="ChatView.ComposeHint(ChatThread)"/>).</summary>
    public string Placeholder
    {
        set { if (_box.PlaceholderText != value) _box.PlaceholderText = value; }
    }

    /// <summary>Who @ offers: the chat's members (none before there is a chat).</summary>
    public Func<IReadOnlyList<ChatPerson>>? Members { get; set; }

    /// <summary>
    /// Sends the box's text (trimmed) and what is attached as the host does it: true when it went, and the box empties. Sending is on while
    /// there is something to send and nothing else is going out (<see cref="CanSend"/> can hold it).
    /// </summary>
    public Func<string, IReadOnlyList<UploadFile>, Task<bool>>? Send { get; set; }

    /// <summary>Whether the host takes a message now (New chat: once someone is picked).</summary>
    public bool CanSend
    {
        get => _canSend;
        set
        {
            _canSend = value;
            ShowSend();
        }
    }

    private bool _canSend = true;

    private readonly TextBlock _replying = new() { FontSize = 12, Foreground = Theme.B(Theme.Current.Text2) };
    private readonly Border _replyBar;
    private ChatPost? _replyTo;

    /// <summary>The message the next one replies to, shown over the text; null for a plain message.</summary>
    public ChatPost? ReplyTo
    {
        get => _replyTo;
        set
        {
            _replyTo = value;
            _replyBar.Visibility = value is null ? Visibility.Collapsed : Visibility.Visible;
            if (value is not null) _replying.Text = $"{ChatView.FirstName(value.FromName)}: {(value.Text.Trim().Length > 0 ? value.Text.ReplaceLineEndings(" ").Trim() : "[file]")}";
        }
    }

    /// <summary>Puts the caret in the box.</summary>
    public void Focus() => _box.Focus(FocusState.Programmatic);

    /// <summary>A new chat in the same place: the # popup's place forgotten.</summary>
    public void Reset() => _hashAt = null;

    private void ShowSend() => _send.IsEnabled = Ready;

    private bool Ready => !_sending && _canSend && (_box.Text.Trim().Length > 0 || _files.Count > 0)
        && (!NeedsFiles || TeamsChat.Instance.FilesAllowed == true);

    /// <summary>
    /// The box empties at once (the chat shows the message while it goes); if it couldn't go, the text comes back.
    /// <see cref="OneAtATime"/> (a new chat being made): no second send until the first is done.
    /// </summary>
    private async Task SendAsync()
    {
        var text = _box.Text.Trim();
        if (!Ready || Send is not { } send) return;
        _sending = OneAtATime;
        _box.Text = "";
        var files = _files.Take();
        var ok = false;
        try
        {
            ok = await send(text, files);
        }
        finally
        {
            _sending = false;
            if (!ok && _box.Text.Length == 0) _box.Text = text;
            if (!ok && _files.Count == 0) _files.Add(files);
            ShowSend();
        }
    }

    /// <summary>No second message until the first is sent (the first makes the chat).</summary>
    public bool OneAtATime { get; init; }

    private Action? _refreshAt, _refreshTasks;
    private bool _readingTasks;

    /// <summary>@ in the box: the members, by the word that mentions them, then places in code (repo, branch, file).</summary>
    private IReadOnlyList<Crew.Core.Issues.MentionSuggestion> Suggest(string partial)
    {
        var code = ChatRefs.Code(partial, ChatCode.RepoNames(), ChatCode.Branches, ChatCode.Files)
            .Select(s => new Crew.Core.Issues.MentionSuggestion(s.Insert, s.Name, false, CodeGlyph(s.Kind), s.Detail, s.Continue)).ToList();
        if (partial.Contains('.')) return code; // past the repo: a person's word has no dot
        return [.. People(partial), .. code];
    }

    private static string CodeGlyph(RefKind kind) => kind switch { RefKind.File => "\uE8A5", RefKind.Branch => "\uE8AB", _ => "\uE8B7" };

    /// <summary># in the box: open tasks of the projects by key, number or summary (read once if Crew hasn't yet).</summary>
    private IReadOnlyList<Crew.Core.Issues.MentionSuggestion> Tasks(string partial)
    {
        var open = AppHost.Instance.OpenIssues.Kept;
        if (open is null)
        {
            if (!_readingTasks)
            {
                _readingTasks = true;
                _ = ReadTasksAsync();
            }
            return [];
        }
        return ChatRefs.Tasks(partial, open.Select(i => (i.Key, i.Summary, i.Type, (string?)i.Status)))
            .Select(s => new Crew.Core.Issues.MentionSuggestion(s.Insert, $"{s.Insert}  {s.Name}", false, Glyphs.Type(s.IssueType ?? "task"), s.Detail))
            .ToList();
    }

    private async Task ReadTasksAsync()
    {
        try { await AppHost.Instance.OpenIssues.ListAsync(); }
        catch (Exception ex) { Toast(Root, "Couldn't read the issues: " + ex.Message, error: true); }
        finally { _readingTasks = false; }
        _refreshTasks?.Invoke();
    }

    private IEnumerable<Crew.Core.Issues.MentionSuggestion> People(string partial)
    {
        var members = Members?.Invoke() ?? [];
        if (members.Count == 0) return [];
        var words = ChatView.MentionNames(members);
        return members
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
            Toast(Root, "Couldn't read the issues: " + ex.Message, error: true);
            return;
        }
        if (open.Count == 0)
        {
            Toast(Root, "No open issues in your projects.");
            return;
        }
        _issuePicker.Set(open.Select(i => new SearchPicker.Choice(i.Key, $"{i.Key}  {i.Summary}", Note: i.Status,
            Icon: () => new FontIcon { Glyph = Glyphs.Type(i.Type ?? "task") })).ToList(), "");
        _issuePicker.OpenAt(anchor);
    }
}
