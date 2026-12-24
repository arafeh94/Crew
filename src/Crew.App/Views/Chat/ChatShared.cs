using Crew.App.Services;
using Crew.Core.Board;
using Crew.Core.Jira;
using Crew.Core.Teams;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using static Crew.App.Views.WindowHelpers;

namespace Crew.App.Views;

/// <summary>
/// "Message" on a person, wherever Crew shows one with actions (the clock's team, an issue's assignee): their
/// one-to-one Teams chat (Teams makes it the first time), opened in the title bar's chats. Without chat allowed yet,
/// the chats open on Connect.
/// </summary>
internal static class ChatWith
{
    /// <summary>The Message button: a chat bubble, its name on a long hover.</summary>
    public static Button Button(string name, double size = 32)
    {
        var b = IconButton(new FontIcon { Glyph = ChatGlyphs.Message, FontSize = Math.Round(size * 0.45) }, name);
        b.Width = b.Height = size;
        b.CornerRadius = new CornerRadius(size / 2);
        return b;
    }

    /// <summary>A Teams person (the clock's team, a chat's member).</summary>
    public static async Task PersonAsync(FrameworkElement anchor, ChatPerson person)
    {
        var soon = TeamsChat.Instance.Expected(person);
        if (soon is not null) App.OpenChat(soon.Id); // at once; Teams answers meanwhile
        var made = await TeamsChat.Instance.ChatWithAsync(person);
        if (soon is null || made.Ok && made.Value!.Id != soon.Id) Show(anchor, made);
    }

    /// <summary>A Jira person, found in Teams by their email (else their name).</summary>
    public static async Task JiraAsync(FrameworkElement anchor, string accountId, string name)
    {
        if (await TeamsChat.Instance.FindPersonAsync(accountId, name, PeopleNames.EmailOf(accountId)) is { } person) await PersonAsync(anchor, person);
        else Show(anchor, new(null, ChatProblem.NotFound, $"Couldn't find {name} in Teams."));
    }

    private static void Show(FrameworkElement anchor, ChatResult<ChatThread> made)
    {
        if (made.Ok) App.OpenChat(made.Value!.Id);
        // Chat not allowed yet, or not possible: the chats say why (Connect, Settings).
        else if (made.Problem is ChatProblem.NeedsSignIn or ChatProblem.SignedOut or ChatProblem.Forbidden) App.OpenChat(null);
        else Toast(anchor, made.Error ?? "Couldn't open the chat.", error: true);
    }
}

/// <summary>The chat view's icons (Segoe Fluent).</summary>
internal static class ChatGlyphs
{
    public const string Message = "\uE8BD";
    public const string Send = "\uE72A"; // an arrow, as the design's
    public const string NewChat = "\uE70F";
    public const string Back = "\uE72B";
    public const string Details = "\uE946";
    public const string People = "\uE716";
    public const string Add = "\uE710";
    public const string Rename = "\uE8AC";
    public const string Video = "\uE714";
    public const string Call = "\uE717";
    public const string Pin = "\uE718";
    public const string Unpin = "\uE77A";
    public const string PullRequest = "\uE8AB"; // the branch mark, as in the Pull Requests page
    public const string Emoji = "\uE76E";
    public const string Attach = "\uE723";
    public const string Link = "\uE71B";
    public const string Task = "\uE73A"; // a ticked box: an issue or task
    public const string File = "\uE8A5";
    public const string Issues = "\uE80A"; // tiles: the board
}

/// <summary>
/// Whether a chat view is on screen (the title bar's dropdown, the Chats tab): the checker
/// (<see cref="TeamsChat.Start"/>, itself off unless Delivery is Checking) runs only while one is, and stops
/// when both are gone.
/// </summary>
internal static class ChatSession
{
    private static readonly HashSet<string> Shown = [];

    public static void Show(string view, bool on)
    {
        if (on ? !Shown.Add(view) : !Shown.Remove(view)) return;
        if (Shown.Count > 0) TeamsChat.Instance.Start();
        else TeamsChat.Instance.Stop();
    }

    /// <summary>The user's own clock: in (not on a break), for a group's "N online".</summary>
    public static bool MeOnline => TeamsClock.Instance.Card is { OnBreak: false };

    /// <summary>A person's clock today, by Microsoft user id.</summary>
    public static TeamClock? Clock(string? userId) => ChatView.ClockOf(userId, TeamsClock.Instance.Team);

    /// <summary>
    /// Opens a Teams link (a chat's, a meeting's) in the Teams app when it's here, else the browser; an app link Windows
    /// couldn't open goes to the browser too (<see cref="TeamsChat.OpenJoinLinkAsync"/>).
    /// </summary>
    public static async Task OpenInTeamsAsync(FrameworkElement anchor, string? url, string missing = "Teams gave no link for this chat.")
    {
        var link = url is { Length: > 0 } ? await TeamsChat.JoinLinkAsync(url) : "";
        if (link.Length == 0)
        {
            Toast(anchor, missing, error: true);
            return;
        }
        if (!await TeamsChat.OpenJoinLinkAsync(link)) Toast(anchor, "Windows couldn't open Teams.", error: true);
    }

    /// <summary>
    /// Join's hint for where its link goes: "Join on zoom.us" for a meeting that isn't on Teams, none for Teams'
    /// (<see cref="TeamsApp.JoinHint"/>). For a Join whose link can be any host's (the calendar's).
    /// </summary>
    public static void HintJoin(Button join, string? url) => Hint(join, TeamsApp.JoinHint(url));

    /// <summary>Join for a meeting: green while the call goes on (<see cref="PaintJoin"/>), compact in a row or a card.</summary>
    public static Button JoinButton(bool small = false)
    {
        var b = CrewButton(ChatGlyphs.Video, "Join");
        if (small)
        {
            b.MinHeight = 0;
            b.Height = 28;
            b.Padding = new Thickness(10, 0, 10, 0);
            b.FontSize = 12;
        }
        PaintJoin(b, live: true);
        return b;
    }

    /// <summary>
    /// Join's look: Teams' green while the call goes on (text in the page colour on a dark theme); the accent when it
    /// starts <paramref name="soon"/> (the calendar's meetings, from 10 minutes before); else plain.
    /// </summary>
    public static void PaintJoin(Button b, bool live, bool soon = false)
    {
        var p = Theme.Current;
        if (!live && soon)
        {
            Style(b, ButtonKind.Contained);
            b.Translation = default; // flat in a row or a card: no raised shadow
            b.Shadow = null;
            return;
        }
        if (!live)
        {
            Style(b, ButtonKind.Outlined);
            return;
        }
        var on = p.Dark ? p.Page : p.OnAccent;
        Paint(b, Hex(p.Success), Hex(p.Success, 0xE0), Hex(p.Success, 0xC0), Hex(on), Hex(on), Hex(p.Success), Hex(p.Success, 0xE0));
        b.CornerRadius = new CornerRadius(4);
    }

    /// <summary>"● In progress" in green: a meeting card's call going on.</summary>
    public static StackPanel LiveLabel(string words = "In progress")
    {
        var t = Theme.Current;
        return new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            VerticalAlignment = VerticalAlignment.Center,
            Children =
            {
                new Microsoft.UI.Xaml.Shapes.Ellipse { Width = 7, Height = 7, Fill = Theme.B(t.Success), VerticalAlignment = VerticalAlignment.Center },
                new TextBlock { Text = words, FontSize = 12, FontWeight = FontWeights.SemiBold, Foreground = Theme.B(t.SuccessText), VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis },
            },
        };
    }

    /// <summary>A small section heading: "ONLINE NOW", "MEMBERS".</summary>
    public static TextBlock Caps(string text) => new()
    {
        Text = text.ToUpperInvariant(),
        FontSize = 11,
        FontWeight = FontWeights.SemiBold,
        CharacterSpacing = 60,
        Foreground = Theme.B(Theme.Current.Text3),
        VerticalAlignment = VerticalAlignment.Center,
    };

    /// <summary>An icon button sized for a chat header (32, the icon 16).</summary>
    public static Button HeaderButton(string glyph, string name) => HeaderButton(new FontIcon { Glyph = glyph, FontSize = 15 }, name);

    public static Button HeaderButton(UIElement icon, string name) => TitleBarPanelButton.HeaderButton(icon, name);
}

/// <summary>
/// Issue cards in chat (under a message, the details' "In progress" and "In this chat"): Crew's own Jira data (the
/// projects' open issues, an issue tab's copy), never a Jira read per message. A key Crew hasn't read shows a key-only
/// card; when such cards come into view their issues are read once a session, together (<see cref="IssueFill"/>: one
/// <c>key in (…)</c> search with only what a card shows), and published like any read, so the cards fill in place.
/// Keys Jira doesn't return stay key-only ("Not found" on a long hover). Every card on screen changes in place when
/// Crew changes or reads the issue (<see cref="IssuePatch"/> through <c>AppHost.Issues</c>): nothing polls.
/// </summary>
internal static class ChatIssues
{
    private static readonly List<WeakReference<ChatIssueCard>> Cards = [];
    private static bool _hooked;
    private static Task? _listing;
    private static IssueFill? _fill;

    /// <summary>The key-only cards' reads, made the first time one comes into view.</summary>
    private static IssueFill Fill => _fill ??= new IssueFill(
        () => AppHost.Instance.Jira,
        key => Known(key) is not null,
        i => AppHost.Instance.Issues.Publish(IssuePatch.Card(i)), // every card of it fills in, here and in other chats
        keys => App.RunOnUi(() => ShowMissing(keys)),
        TimeProvider.System,
        log: Log.Write);

    /// <summary>The issue as Crew has it (its lists, an issue tab, a card read), or null when Crew hasn't read it.</summary>
    public static JiraIssue? Find(string key) => Known(key) ?? _fill?.Held(key);

    /// <summary>Jira didn't return the key when its card asked: the card stays key-only.</summary>
    public static bool IsMissing(string key) => _fill?.IsMissing(key) == true;

    /// <summary>
    /// A key-only card came into view: its issue is read soon, with the others that came into view with it. After the
    /// projects' open issues when those are being read (they may have it).
    /// </summary>
    public static void Want(string key)
    {
        if (!AppHost.Instance.IsConfigured) return;
        Hook();
        if (_listing is { IsCompleted: false } listing) _ = AfterAsync(listing, key);
        else Fill.Want([key]);

        static async Task AfterAsync(Task listing, string key)
        {
            await listing; // ListAsync logs its own failure
            Fill.Want([key]);
        }
    }

    /// <summary>The issue in Crew's own lists: the projects' open issues, or an issue tab's copy.</summary>
    private static JiraIssue? Known(string key)
    {
        var host = AppHost.Instance;
        if (host.OpenIssues.Kept?.FirstOrDefault(i => i.Key.Equals(key, StringComparison.OrdinalIgnoreCase)) is { } open) return open;
        if (host.CachedIssue(key)?.Issue is { } d)
            return new JiraIssue(d.Key, d.Summary, d.Status, d.Assignee, d.Priority, d.Updated, d.StatusCategoryChanged, 0, 0,
                StatusCategory: d.StatusCategory, Type: d.Type, Reporter: d.Reporter, Due: d.Due);
        return null;
    }

    /// <summary>The projects' open issues, read once if Crew hasn't yet (a conversation opening): the cards fill in after.</summary>
    public static void Ensure()
    {
        if (AppHost.Instance.OpenIssues.Kept is not null || _listing is { IsCompleted: false }) return;
        _listing = ListAsync();
    }

    private static async Task ListAsync()
    {
        try { await AppHost.Instance.OpenIssues.ListAsync(); }
        catch (Exception ex) { Log.Write("chat: open issues: " + ex.Message); return; }
        App.RunOnUi(Refresh);
    }

    /// <summary>The projects' open issues now (empty until read).</summary>
    public static IReadOnlyList<JiraIssue> Open => AppHost.Instance.OpenIssues.Kept ?? [];

    public static void Track(ChatIssueCard card)
    {
        Hook();
        Cards.Add(new WeakReference<ChatIssueCard>(card));
    }

    private static void Hook()
    {
        if (_hooked) return;
        _hooked = true;
        AppHost.Instance.Issues.Changed += patch =>
        {
            _fill?.Apply(patch); // the copies read for key-only cards keep up too
            App.RunOnUi(() => Patch(patch));
        };
        AppHost.Instance.OpenIssues.Changed += () => App.RunOnUi(Refresh);
    }

    private static IEnumerable<ChatIssueCard> Alive()
    {
        Cards.RemoveAll(w => !w.TryGetTarget(out _));
        foreach (var w in Cards.ToList())
            if (w.TryGetTarget(out var card)) yield return card;
    }

    /// <summary>
    /// An edit Crew made, or a read of the issue: the cards showing it change those fields; a key-only card fills in
    /// from a read (a patch with the summary and status).
    /// </summary>
    private static void Patch(IssuePatch patch)
    {
        foreach (var card in Alive())
            if (card.Key.Equals(patch.Key, StringComparison.OrdinalIgnoreCase))
            {
                if (card.Issue is { } i) card.Show(patch.ApplyTo(i));
                else if (patch.AsIssue() is { } read) card.Show(read);
            }
    }

    /// <summary>Keys Jira didn't return: their cards say "Not found" on a long hover.</summary>
    private static void ShowMissing(IReadOnlyList<string> keys)
    {
        foreach (var card in Alive())
            if (card.Issue is null && keys.Contains(card.Key, StringComparer.OrdinalIgnoreCase)) card.ShowMissing();
    }

    /// <summary>The open issues changed (a check, the first read): each card takes its issue when that differs.</summary>
    private static void Refresh()
    {
        foreach (var card in Alive())
            if (Find(card.Key) is { } i && i != card.Issue) card.Show(i);
    }
}

internal static class ChatFileChip
{
    /// <summary>A file sent in a chat: its name, opened where Teams keeps it (OneDrive or SharePoint). Under its message, and in the side pane's Shared files.</summary>
    public static FrameworkElement Make(ChatFile file, HorizontalAlignment align)
    {
        var t = Theme.Current;
        var row = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            Children =
            {
                new FontIcon { Glyph = ChatGlyphs.File, FontSize = 14, Foreground = Theme.B(t.AccentText), VerticalAlignment = VerticalAlignment.Center },
                new TextBlock { Text = file.Name, FontSize = 12.5, Foreground = Theme.B(t.Text1), TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 220, VerticalAlignment = VerticalAlignment.Center },
            },
        };
        var chip = new Border
        {
            Background = Theme.B(t.Page),
            BorderBrush = Theme.B(t.Border),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(10, 7, 12, 7),
            HorizontalAlignment = align,
            Child = row,
        };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(chip, "Open " + file.Name);
        return Pressable(chip, () =>
        {
            if (Uri.TryCreate(file.Url, UriKind.Absolute, out var uri)) _ = OpenLinkAsync(uri);
        });
    }
}

/// <summary>
/// A pull request a message links to, as a card beside the issue cards (same look): its number and repo, the review
/// decision, its title, and who opened it into which branch. What it shows comes from the lists the Pull Requests page
/// keeps (no call to GitHub); one it hasn't listed shows its number and repo. A click opens it beside the list.
/// </summary>
internal static class ChatPrCard
{
    public static Border Make(string repoPath, string repoName, int number, string background)
    {
        var t = Theme.Current;
        var pr = PullRequestsPage.KeptOpen().FirstOrDefault(p => p.Pr.Number == number
            && Path.TrimEndingDirectorySeparator(p.Repo).Equals(Path.TrimEndingDirectorySeparator(repoPath), StringComparison.OrdinalIgnoreCase));
        var tile = new Border
        {
            Width = 20, Height = 20, CornerRadius = new CornerRadius(4), Background = Theme.Soft(t.Success),
            Child = new FontIcon { Glyph = ChatGlyphs.PullRequest, FontSize = 11, Foreground = Theme.B(Theme.TextOn(t.Success)) },
        };
        var key = new TextBlock
        {
            Text = $"#{number} · {repoName}", FontSize = 12, FontWeight = FontWeights.SemiBold, Foreground = Theme.B(t.AccentText),
            VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis,
        };
        var head = new Grid { ColumnSpacing = 8 };
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(key, 1);
        head.Children.Add(tile);
        head.Children.Add(key);
        if (Review(pr?.ReviewDecision) is { } state)
        {
            var pill = MergeDialog.ReviewPill(state);
            Grid.SetColumn(pill, 2);
            head.Children.Add(pill);
        }
        var body = new StackPanel { Spacing = 6, Children = { head } };
        body.Children.Add(new TextBlock
        {
            Text = pr?.Pr.Title ?? "Pull request",
            FontSize = 13, FontWeight = FontWeights.Medium, Foreground = Theme.B(t.Text1),
            TextWrapping = TextWrapping.Wrap, MaxLines = 2, TextTrimming = TextTrimming.CharacterEllipsis,
        });
        if (pr is not null)
            body.Children.Add(new TextBlock
            {
                Text = $"{pr.Pr.Author} → {pr.Pr.Base} · +{pr.Additions} −{pr.Deletions}",
                FontSize = 11.5, Foreground = Theme.B(t.Text2), TextTrimming = TextTrimming.CharacterEllipsis,
            });
        var card = new Border
        {
            Background = Theme.B(background),
            BorderBrush = Theme.B(t.Border),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(12, 10, 12, 12),
            Child = body,
        };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(card, $"Open pull request #{number}");
        var root = Pressable(card, () => App.OpenPrInPanel(repoPath, number));
        Hint(root, "Open pull request");
        return root;
    }

    /// <summary>GitHub's review decision as the reviewers' pill: none while nobody's review is needed.</summary>
    private static Crew.Core.Git.PrReviewState? Review(string? decision) => decision switch
    {
        "APPROVED" => Crew.Core.Git.PrReviewState.Approved,
        "CHANGES_REQUESTED" => Crew.Core.Git.PrReviewState.ChangesRequested,
        "REVIEW_REQUIRED" => Crew.Core.Git.PrReviewState.Pending,
        _ => null,
    };
}

/// <summary>
/// An issue as a card: its type, key and status, its summary, and who has it (not where every card is that person's:
/// the details' In progress, their Issues popup). A click opens it in Crew (a tab, never the browser). Built once per
/// message; <see cref="Show"/> changes it in place.
/// </summary>
internal sealed class ChatIssueCard
{
    private readonly FontIcon _type = new() { FontSize = 11 };
    private readonly TextBlock _key;
    private readonly Border _pill = StatusPill(null);
    private readonly TextBlock _summary;
    private readonly TextBlock _meta;
    private readonly bool _who;

    public string Key { get; }

    /// <summary>
    /// The card was clicked: instead of the issue's popup at the card, the holder opens it (a popup holding the card
    /// closes first, and shows the issue at its own button).
    /// </summary>
    public event Action? Clicked;
    public JiraIssue? Issue { get; private set; }
    public Border Root { get; }
    private bool _watching;
    private bool _missing;
    private DateTimeOffset _askedAt = DateTimeOffset.MinValue;

    /// <param name="background">The card's colour (the page's, under a message on the card colour).</param>
    /// <param name="who">Who has it, under the summary; off where the cards are all one person's.</param>
    public ChatIssueCard(string key, string background, bool who = true)
    {
        var t = Theme.Current;
        Key = key;
        _who = who;
        _type.Foreground = Theme.B(t.AccentText);
        var tile = new Border { Width = 20, Height = 20, CornerRadius = new CornerRadius(4), Background = Theme.Soft(t.Accent), Child = _type };
        _key = new TextBlock { Text = key, FontSize = 12, FontWeight = FontWeights.SemiBold, Foreground = Theme.B(t.AccentText), VerticalAlignment = VerticalAlignment.Center };
        var head = new Grid { ColumnSpacing = 8 };
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(_key, 1);
        Grid.SetColumn(_pill, 2);
        head.Children.Add(tile);
        head.Children.Add(_key);
        head.Children.Add(_pill);
        _summary = new TextBlock
        {
            FontSize = 13,
            FontWeight = FontWeights.Medium,
            Foreground = Theme.B(t.Text1),
            TextWrapping = TextWrapping.Wrap,
            MaxLines = 2,
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        _meta = new TextBlock { FontSize = 11.5, Foreground = Theme.B(t.Text2), TextTrimming = TextTrimming.CharacterEllipsis };
        var card = new Border
        {
            Background = Theme.B(background),
            BorderBrush = Theme.B(t.Border),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(12, 10, 12, 12),
            Child = new StackPanel { Spacing = 6, Children = { head, _summary, _meta } },
        };
        // The issue in its popup, at the card (the tab is one click away in it).
        Root = Pressable(card, () =>
        {
            if (Clicked is { } held) held();
            else IssueDialog.Show(card, Key);
        });
        Show(ChatIssues.Find(key));
        ChatIssues.Track(this);
        if (Issue is not null) return;
        if (ChatIssues.IsMissing(key)) ShowMissing();
        else Watch(true);
    }

    /// <summary>Jira didn't return the issue: key-only, "Not found" on a long hover.</summary>
    public void ShowMissing()
    {
        Watch(false);
        if (_missing) return;
        _missing = true;
        Hint(Root, "Not found");
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(Root, $"{Key}, not found. Open");
    }

    /// <summary>A key-only card watches for coming into view (its issue is read then), until it has its issue.</summary>
    private void Watch(bool on)
    {
        if (_watching == on) return;
        _watching = on;
        if (on) Root.EffectiveViewportChanged += InView;
        else Root.EffectiveViewportChanged -= InView;
    }

    private void InView(FrameworkElement sender, EffectiveViewportChangedEventArgs e)
    {
        if (Issue is not null || ChatIssues.IsMissing(Key))
        {
            Watch(false);
            return;
        }
        var v = e.EffectiveViewport;
        if (v.Width <= 0 || v.Height <= 0 || v.Right <= 0 || v.Bottom <= 0 || v.X >= sender.ActualWidth || v.Y >= sender.ActualHeight) return;
        // Asked again only after a read that failed has had time to come back.
        var now = DateTimeOffset.UtcNow;
        if (now - _askedAt < IssueFill.RetryAfter) return;
        _askedAt = now;
        ChatIssues.Want(Key);
    }

    public void Show(JiraIssue? i)
    {
        Issue = i;
        if (i is not null)
        {
            Watch(false);
            if (_missing)
            {
                _missing = false;
                Hint(Root, "");
            }
        }
        var glyph = Glyphs.Type(i?.Type ?? "task");
        if (_type.Glyph != glyph) _type.Glyph = glyph;
        PaintStatusPill(_pill, i?.Status);
        _summary.Text = i?.Summary ?? "";
        _summary.Visibility = i is null ? Visibility.Collapsed : Visibility.Visible;
        _meta.Text = i is null ? "Open in Crew" : i.Assignee is { } a ? ChatView.Readable(PeopleNames.Of(a)) : "Unassigned";
        _meta.Visibility = i is not null && !_who ? Visibility.Collapsed : Visibility.Visible;
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(Root, i is null ? $"{Key}. Open" : $"{Key}: {i.Summary}, {i.Status}. Open");
    }
}
