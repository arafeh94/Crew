using Crew.App.Services;
using Crew.Core.Settings;
using Crew.Core.Teams;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using static Crew.App.Views.WindowHelpers;

namespace Crew.App.Views;

/// <summary>
/// New chat, the same in the dropdown and the Chats tab, written like a conversation (as Teams does): "New chat", a
/// To row with the shared people picker (several at once, as chips), a Group name row once two or more are picked,
/// then the conversation's place and its box (the shared <see cref="ChatComposer"/>). The place shows the picked
/// people's faces; with one person whose chat already exists, that chat itself (its messages and box). Sending the
/// first message makes the chat (one person: their one-to-one chat; two or more: a group with everyone, named when a
/// name was given), sends it, and the host opens the chat (<see cref="Created"/>).
/// </summary>
internal sealed class ChatNewView
{
    private const int FacesShown = 5;
    private readonly PeoplePicker _people = new(pickGroups: false) { Multiple = true, Chips = true, Placeholder = "Add people" };
    private readonly TextBox _topic;
    private readonly Grid _topicRow;
    private readonly Border _topicRule;
    private readonly StackPanel _faces = new() { Orientation = Orientation.Horizontal, Spacing = 10, HorizontalAlignment = HorizontalAlignment.Center };
    private readonly Dictionary<string, FrameworkElement> _faceKept = [];
    private readonly FontIcon _noOne;
    private readonly TextBlock _names;
    private readonly TextBlock _line;
    private readonly ChatComposer _composer = new() { OneAtATime = true }; // the first message makes the chat
    private readonly Grid _fresh = new();
    private readonly ChatThreadView _existing;
    private bool _busy;

    /// <param name="back">Back to the list (the dropdown).</param>
    /// <param name="background">The colour it sits on (the dropdown's card, the tab's page).</param>
    public ChatNewView(bool back, string background)
    {
        var t = Theme.Current;
        var backButton = ChatSession.HeaderButton(ChatGlyphs.Back, "Back");
        backButton.Width = backButton.Height = 28;
        backButton.Click += (_, _) => Back?.Invoke();
        backButton.Visibility = back ? Visibility.Visible : Visibility.Collapsed;
        var title = new TextBlock { Text = "New chat", FontSize = 16, FontWeight = FontWeights.SemiBold, Foreground = Theme.B(t.Text1), VerticalAlignment = VerticalAlignment.Center };
        var head = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, MinHeight = 32, Children = { backButton, title } };

        // To: the people, full width, their chips inline.
        if (_people.Root is FrameworkElement picker) picker.HorizontalAlignment = HorizontalAlignment.Stretch;
        _people.PickedChanged += _ => ShowPicked();
        var to = Field("To", (FrameworkElement)_people.Root);
        // Group name: only for two or more.
        _topic = new TextBox
        {
            PlaceholderText = "Optional",
            MaxLength = ChatClient.TopicMax,
            BorderThickness = new Thickness(0),
            Padding = new Thickness(2, 5, 2, 5),
            MinHeight = 0,
            FontSize = 13,
            VerticalAlignment = VerticalAlignment.Center,
        };
        var clear = Theme.B(t.Page, 0);
        foreach (var key in new[] { "TextControlBackground", "TextControlBackgroundPointerOver", "TextControlBackgroundFocused",
                     "TextControlBorderBrush", "TextControlBorderBrushPointerOver", "TextControlBorderBrushFocused" })
            _topic.Resources[key] = clear;
        foreach (var key in new[] { "TextControlPlaceholderForeground", "TextControlPlaceholderForegroundPointerOver", "TextControlPlaceholderForegroundFocused" })
            _topic.Resources[key] = Theme.B(t.Text3);
        _topic.Background = clear;
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(_topic, "Group name");
        _topic.TextChanged += (_, _) => ShowHint();
        _topicRow = Field("Group name", _topic);
        _topicRule = Rule();

        // The middle while there is no chat yet: who it will be with.
        _noOne = new FontIcon { Glyph = ChatGlyphs.People, FontSize = 28, Foreground = Theme.B(t.Text3), HorizontalAlignment = HorizontalAlignment.Center };
        _names = new TextBlock
        {
            FontSize = 15,
            FontWeight = FontWeights.SemiBold,
            Foreground = Theme.B(t.Text1),
            TextAlignment = TextAlignment.Center,
            TextWrapping = TextWrapping.Wrap,
            MaxLines = 2,
            TextTrimming = TextTrimming.CharacterEllipsis,
            HorizontalAlignment = HorizontalAlignment.Center,
        };
        _line = new TextBlock { FontSize = 12.5, Foreground = Theme.B(t.Text2), HorizontalAlignment = HorizontalAlignment.Center };
        var empty = new StackPanel
        {
            Spacing = 10,
            MaxWidth = 360,
            Padding = new Thickness(16),
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center,
            Children = { _noOne, _faces, _names, _line },
        };
        _composer.Send = SendAsync;
        var drop = DropArea.Zone("Drop to add");
        Grid.SetRowSpan(drop, 2);
        DropArea.Accept(_fresh, drop, _composer.Attach, why => Toast(Root!, why, error: true), ChatLimits.FileBytes);
        _fresh.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        _fresh.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        Grid.SetRow(_composer.Root, 1);
        _fresh.Children.Add(empty);
        _fresh.Children.Add(_composer.Root);
        _fresh.Children.Add(drop);

        // The middle with one person whose chat exists: that chat, under New chat's header.
        _existing = new ChatThreadView(background);
        _existing.HideHeader();
        _existing.Root.Visibility = Visibility.Collapsed;
        _existing.Sent += chat => Created?.Invoke(chat, null);

        var top = new StackPanel { Children = { head, Space(14), to, Rule(), _topicRow, _topicRule } };
        var root = new Grid();
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        var middle = new Grid { Padding = new Thickness(0, 8, 0, 0), Children = { _fresh, _existing.Root } };
        Grid.SetRow(middle, 1);
        root.Children.Add(top);
        root.Children.Add(middle);
        Root = root;

        static Border Space(double h) => new() { Height = h };
        Border Rule() => new() { Height = 1, Background = Theme.B(t.Border) };
    }

    /// <summary>A labelled row of the form: the label in a fixed column, then its control across the rest.</summary>
    private static Grid Field(string label, FrameworkElement control)
    {
        var name = new TextBlock
        {
            Text = label,
            FontSize = 12.5,
            Foreground = Theme.B(Theme.Current.Text2),
            VerticalAlignment = VerticalAlignment.Center,
        };
        var row = new Grid { ColumnSpacing = 10, MinHeight = 44, Padding = new Thickness(0, 6, 0, 6) };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(76) }); // the rows' controls start in line
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        control.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(control, 1);
        row.Children.Add(name);
        row.Children.Add(control);
        return row;
    }

    public FrameworkElement Root { get; }

    /// <summary>Back to the list (the dropdown).</summary>
    public Action? Back { get; set; }

    /// <summary>
    /// The chat is there (made by the first message, or the one already there where a message went): open it, with
    /// the text to leave in its box when the first message couldn't go (else null).
    /// </summary>
    public event Action<ChatThread, ChatDraft?>? Created;

    /// <summary>The chat shown inside, for a host passing on the engine's news (the one person's chat already there).</summary>
    public ChatThreadView Existing => _existing;

    /// <summary>A fresh start: nobody picked, no name, an empty box; the team as Settings has it (the user left out).</summary>
    public void Reset()
    {
        _people.SetMany([], Team(), []);
        _topic.Text = "";
        _composer.Text = "";
        _composer.Reset();
        ShowPicked();
    }

    /// <summary>Opens the people list (as the form shows).</summary>
    public void OpenPeople() => _people.Open();

    /// <summary>New chat went away (Back, a chat picked, the view closed): the chat shown inside stops being followed.</summary>
    public void Leave()
    {
        _existing.Leave();
        _existing.Root.Visibility = Visibility.Collapsed;
    }

    /// <summary>The chat list changed: the one person's chat may be there now (or have changed).</summary>
    public void ChatsChanged()
    {
        if (Root.Visibility == Visibility.Visible) ShowPicked(); // the one person's chat may have come with the list
        if (_existing.Chat is { } open && TeamsChat.Instance.Chats.FirstOrDefault(c => c.Id == open.Id) is { } now) _existing.Update(now);
    }

    private static IReadOnlyList<TeamMember> Team()
    {
        var s = AppHost.Instance.Settings;
        return s.Team.Where(m => m.AccountId != s.MyAccountId).ToList();
    }

    private List<TeamMember> Picked()
    {
        var team = Team();
        return _people.Picked.Select(id => team.FirstOrDefault(m => m.AccountId == id)).OfType<TeamMember>().ToList();
    }

    /// <summary>Who's picked: the Group name row, the faces in the middle, or the one person's chat when it exists.</summary>
    private void ShowPicked()
    {
        var picked = Picked();
        var group = picked.Count > 1;
        _topicRow.Visibility = _topicRule.Visibility = group ? Visibility.Visible : Visibility.Collapsed;

        var existing = picked.Count == 1
            ? ChatView.OneOnOneWith(TeamsChat.Instance.Chats, picked[0].AccountId, AppHost.Instance.Settings.Team, PeopleNames.EmailOf)
            : null;
        if (existing is not null)
        {
            var draft = _composer.Text;
            if (_existing.Chat?.Id != existing.Id && (draft.Trim().Length > 0 || _composer.Files.Count > 0)) _existing.SetDraft(existing.Id, new ChatDraft(draft, _composer.Files)); // what was typed goes along
            _fresh.Visibility = Visibility.Collapsed;
            _existing.Root.Visibility = Visibility.Visible;
            var following = _existing.Showing;
            _existing.Showing = true;
            if (_existing.Chat?.Id != existing.Id || !following) _ = _existing.OpenAsync(existing);
            return;
        }
        if (_existing.Root.Visibility == Visibility.Visible)
        {
            if (_composer.Files.Count == 0) _composer.Files = _existing.DraftFiles;
            if (_composer.Text.Length == 0) _composer.Text = _existing.Draft; // back to a new chat: the text comes back
            Leave();
        }
        _fresh.Visibility = Visibility.Visible;

        // The faces (kept by account id), their names, and what the chat will be.
        var names = picked.Select(m => ChatView.Readable(PeopleNames.Of(m))).ToList();
        var seq = new List<UIElement>(FacesShown);
        foreach (var m in picked.Take(FacesShown))
        {
            if (!_faceKept.TryGetValue(m.AccountId, out var face)) _faceKept[m.AccountId] = face = Avatar(ChatView.Readable(PeopleNames.Of(m)), 52);
            seq.Add(face);
        }
        ChatThreadView.Arrange(_faces, seq);
        _noOne.Visibility = picked.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        _faces.Visibility = picked.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        _names.Text = picked.Count switch
        {
            0 => "",
            1 => names[0],
            <= 3 => string.Join(", ", names.Take(names.Count - 1).Select(ChatView.FirstName)) + " and " + ChatView.FirstName(names[^1]),
            _ => string.Join(", ", names.Take(3).Select(ChatView.FirstName)) + $" and {names.Count - 3} more",
        };
        _names.Visibility = picked.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        _line.Text = ChatView.NewChatLine(names);
        ShowHint();
    }

    /// <summary>The box's placeholder ("Message Layla", "Message group"), and sending on once someone is picked.</summary>
    private void ShowHint()
    {
        var picked = Picked();
        _composer.Placeholder = ChatView.ComposeHint(picked.Select(m => PeopleNames.Of(m)).ToList(), _topic.Text);
        _composer.CanSend = picked.Count > 0 && !_busy;
    }

    /// <summary>
    /// The first message: the chat is made (one person: their one-to-one chat, which Teams returns when it exists;
    /// two or more: a new group, named when a name was given), then the message goes. True when it went.
    /// </summary>
    private async Task<bool> SendAsync(string text, IReadOnlyList<Crew.Core.Jira.UploadFile> files)
    {
        var picked = Picked();
        if (picked.Count == 0 || _busy) return false;
        var topic = _topic.Text.Trim();
        if (picked.Count > 1 && topic.Length > 0 && ChatClient.TopicError(topic) is { } why)
        {
            Toast(Root, why, error: true);
            return false;
        }
        _busy = true;
        ShowHint();
        try
        {
            ChatResult<ChatThread> made;
            if (picked.Count == 1)
            {
                var one = picked[0];
                made = await TeamsChat.Instance.ChatWithAsync(one.AccountId, PeopleNames.Of(one), PeopleNames.EmailOf(one.AccountId));
            }
            else
            {
                // Each Jira person as a Teams user (by email, else name): all of them, or say who's missing.
                var found = await Task.WhenAll(picked.Select(m => TeamsChat.Instance.FindPersonAsync(m.AccountId, PeopleNames.Of(m), PeopleNames.EmailOf(m.AccountId))));
                var missing = picked.Where((_, i) => found[i] is null).Select(m => PeopleNames.Of(m)).ToList();
                if (missing.Count > 0)
                {
                    Toast(Root, $"Couldn't find {string.Join(", ", missing)} in Teams.", error: true);
                    return false;
                }
                made = await TeamsChat.Instance.CreateGroupAsync(found.OfType<ChatPerson>().ToList(), topic.Length > 0 ? topic : null);
            }
            if (!made.Ok)
            {
                Toast(Root, made.Error ?? "Couldn't start the chat.", error: true);
                return false;
            }
            var chat = made.Value!;
            if (files.Count > 0)
            {
                // Pictures and files take a while: the chat opens and sends them there, where they show how far they are.
                Created?.Invoke(chat, new ChatDraft(text, files, Send: true));
                return true;
            }
            var sent = await TeamsChat.Instance.SendAsync(chat.Id, text, ChatView.Mentioned(text, chat.Members));
            if (!sent.Ok)
            {
                // The chat is made: it opens with the message still in its box (a second try would make another group).
                Toast(Root, sent.Error ?? "Couldn't send.", error: true);
                Created?.Invoke(chat, new ChatDraft(text, []));
                return true;
            }
            Created?.Invoke(chat, null);
            return true;
        }
        finally
        {
            _busy = false;
            ShowHint();
        }
    }
}
