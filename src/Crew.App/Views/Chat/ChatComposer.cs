using Crew.App.Services;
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
/// The message box at the bottom of a conversation, the same wherever a message is written (a chat, New chat): # (an
/// issue), the box (Enter sends, Shift+Enter a new line, @ a member or a place in code, "@repo.branch.file:line",
/// # a task, both suggested while typing) and Send. What a send does is its host's (<see cref="Send"/>): the box
/// empties when the host says it went.
/// </summary>
internal sealed class ChatComposer
{
    private readonly TextBox _box;
    private readonly Button _send;
    private readonly Button _hash;
    private readonly SearchPicker _issuePicker = new("", "Search issues") { Command = true };
    private int? _hashAt;
    private bool _sending;

    public ChatComposer()
    {
        var t = Theme.Current;
        _box = ComposerKit.Prompt("Message", 13, 18, 1, 6);
        _box.IsSpellCheckEnabled = true;
        var (ring, _) = ComposerKit.Frame(_box, _box, t.Card2, 18, new Thickness(8, 4, 8, 4), 2);
        _hash = ChatSession.HeaderButton(new TextBlock { Text = "#", FontSize = 16, FontWeight = FontWeights.SemiBold }, "Add an issue");
        _hash.VerticalAlignment = VerticalAlignment.Bottom;
        _hash.Margin = new Thickness(0, 0, 0, 4);
        _hash.Click += async (_, _) => { _hashAt = null; await OpenIssuesAsync(_hash); };
        _send = new Button
        {
            Content = new FontIcon { Glyph = ChatGlyphs.Send, FontSize = 15 },
            Width = 36,
            Height = 36,
            Padding = new Thickness(0),
            MinWidth = 0,
            MinHeight = 0,
            VerticalAlignment = VerticalAlignment.Bottom,
            Margin = new Thickness(0, 0, 0, 2),
            IsEnabled = false,
        };
        // A solid accent circle with a white arrow; nothing to send: a flat grey circle (no outline, no faded accent).
        Paint(_send, Theme.B(t.Accent), Theme.B(t.AccentHover), Theme.B(t.AccentPressed), Theme.B(t.OnAccent), Theme.B(t.OnAccent),
            Theme.B(t.Page, 0), Theme.B(t.Page, 0), bgDisabled: Theme.B(t.Card2), fgDisabled: Theme.B(t.Text3));
        _send.BorderThickness = new Thickness(0);
        _send.CornerRadius = new CornerRadius(18);
        _send.Translation = default; // flat beside the box: no raised shadow
        _send.Shadow = null;
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(_send, "Send");
        NameHint(_send);
        _send.Click += async (_, _) => await SendAsync();
        // One column with the messages: at most as wide as theirs, centred in a wide window.
        var root = new Grid { ColumnSpacing = 6, Padding = new Thickness(0, 8, 0, 0), MaxWidth = ChatThreadMax };
        root.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        root.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(ring, 1);
        Grid.SetColumn(_send, 2);
        root.Children.Add(_hash);
        root.Children.Add(ring);
        root.Children.Add(_send);
        Root = root;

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
    }

    public FrameworkElement Root { get; }

    /// <summary>The conversation's widest: messages and the box share it, centred in a wide window.</summary>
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
    /// Sends the box's text (trimmed) as the host does it: true when it went, and the box empties. Sending is on while
    /// there is text and nothing else is going out (<see cref="CanSend"/> can hold it).
    /// </summary>
    public Func<string, Task<bool>>? Send { get; set; }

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

    /// <summary>Puts the caret in the box.</summary>
    public void Focus() => _box.Focus(FocusState.Programmatic);

    /// <summary>A new chat in the same place: the # popup's place forgotten.</summary>
    public void Reset() => _hashAt = null;

    private void ShowSend() => _send.IsEnabled = !_sending && _canSend && _box.Text.Trim().Length > 0;

    /// <summary>
    /// The box empties at once (the chat shows the message while it goes); if it couldn't go, the text comes back.
    /// <see cref="OneAtATime"/> (a new chat being made): no second send until the first is done.
    /// </summary>
    private async Task SendAsync()
    {
        var text = _box.Text.Trim();
        if (text.Length == 0 || _sending || !_canSend || Send is not { } send) return;
        _sending = OneAtATime;
        _box.Text = "";
        var ok = false;
        try
        {
            ok = await send(text);
        }
        finally
        {
            _sending = false;
            if (!ok && _box.Text.Length == 0) _box.Text = text;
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
