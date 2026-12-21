using Crew.App.Services;
using Crew.Core.Settings;
using Crew.Core.Teams;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using static Crew.App.Views.WindowHelpers;

namespace Crew.App.Views;

/// <summary>
/// New chat, the same in the dropdown and the Chats tab: who it's with (the shared people picker, several at once),
/// a name when it's a group, and Start. One person: their one-to-one chat (Teams makes it the first time); two or
/// more: a new group chat with everyone.
/// </summary>
internal sealed class ChatNewView
{
    private readonly PeoplePicker _people = new(pickGroups: false) { Multiple = true, Placeholder = "Add people" };
    private readonly TextBox _topic = new() { PlaceholderText = "Optional", MaxLength = ChatClient.TopicMax };
    private readonly StackPanel _topicBlock;
    private readonly TextBlock _line;
    private readonly Button _start;
    private bool _busy;

    public ChatNewView(bool back)
    {
        var t = Theme.Current;
        var backButton = ChatSession.HeaderButton(ChatGlyphs.Back, "Back");
        backButton.Width = backButton.Height = 28;
        backButton.Click += (_, _) => Back?.Invoke();
        backButton.Visibility = back ? Visibility.Visible : Visibility.Collapsed;
        var title = new TextBlock { Text = "New chat", FontSize = 16, FontWeight = FontWeights.SemiBold, Foreground = Theme.B(t.Text1), VerticalAlignment = VerticalAlignment.Center };
        var head = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, MinHeight = 32, Children = { backButton, title } };

        if (_people.Root is FrameworkElement picker) picker.HorizontalAlignment = HorizontalAlignment.Stretch;
        _people.PickedChanged += _ => ShowPicked();
        var to = new StackPanel { Spacing = 8, Children = { ChatSession.Caps("To"), _people.Root } };
        _topicBlock = new StackPanel { Spacing = 8, Children = { ChatSession.Caps("Group name"), _topic } };
        var rule = new Border { Height = 1, Background = Theme.B(t.Border) };
        var body = new StackPanel { Spacing = 16, Children = { to, rule, _topicBlock } };

        _line = new TextBlock { FontSize = 12, Foreground = Theme.B(t.Text2), VerticalAlignment = VerticalAlignment.Center };
        _start = CrewButton(ChatGlyphs.Message, "Start", primary: true);
        _start.Click += async (_, _) => await StartAsync();
        var foot = new Grid();
        foot.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        foot.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(_start, 1);
        foot.Children.Add(_line);
        foot.Children.Add(_start);

        var root = new Grid { RowSpacing = 16 };
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        Grid.SetRow(body, 1);
        Grid.SetRow(foot, 2);
        root.Children.Add(head);
        root.Children.Add(body);
        root.Children.Add(foot);
        Root = root;
    }

    public FrameworkElement Root { get; }

    /// <summary>Back to the list (the dropdown).</summary>
    public Action? Back { get; set; }

    /// <summary>The chat is there: open it.</summary>
    public event Action<ChatThread>? Created;

    /// <summary>A fresh start: nobody picked, no name; the team as Settings has it (the user left out).</summary>
    public void Reset()
    {
        _people.SetMany([], Team(), []);
        _topic.Text = "";
        ShowPicked();
    }

    /// <summary>Opens the people list (as the form shows).</summary>
    public void OpenPeople() => _people.Open();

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

    private void ShowPicked()
    {
        var picked = Picked();
        _line.Text = ChatView.NewChatLine(picked.Select(m => PeopleNames.Of(m)).ToList());
        _topicBlock.Visibility = picked.Count > 1 ? Visibility.Visible : Visibility.Collapsed;
        _start.IsEnabled = picked.Count > 0 && !_busy;
    }

    private async Task StartAsync()
    {
        var picked = Picked();
        if (picked.Count == 0 || _busy) return;
        var topic = _topic.Text.Trim();
        if (picked.Count > 1 && topic.Length > 0 && ChatClient.TopicError(topic) is { } why)
        {
            Toast(Root, why, error: true);
            return;
        }
        _busy = true;
        _start.IsEnabled = false;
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
                    return;
                }
                made = await TeamsChat.Instance.CreateGroupAsync(found.OfType<ChatPerson>().ToList(), topic.Length > 0 ? topic : null);
            }
            if (!made.Ok)
            {
                Toast(Root, made.Error ?? "Couldn't start the chat.", error: true);
                return;
            }
            Created?.Invoke(made.Value!);
        }
        finally
        {
            _busy = false;
            ShowPicked();
        }
    }
}
