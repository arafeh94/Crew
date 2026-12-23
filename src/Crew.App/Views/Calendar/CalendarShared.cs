using System.Text.RegularExpressions;
using Crew.App.Services;
using Crew.Core.Teams;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Documents;
using static Crew.App.Views.WindowHelpers;
using TextDecorations = Windows.UI.Text.TextDecorations;

namespace Crew.App.Views;

/// <summary>A view of the calendar (the title bar's dropdown, the Calendar tab): the service's news, passed on by <see cref="CalendarButton"/>.</summary>
internal interface ICalendarView
{
    /// <summary>Connected, blocked, or the next hours changed.</summary>
    void StateChanged();

    /// <summary>An answer changed one event: its element changes in place.</summary>
    void Patched(CalendarEvent e);
}

/// <summary>The calendar's icons (Segoe Fluent).</summary>
internal static class CalendarGlyphs
{
    public const string Calendar = "\uE787";
    public const string Today = "\uE8D1";
    public const string Tomorrow = "\uE72A";
    public const string Day = "\uE8BF";
    public const string Week = "\uE8C0";
    public const string Previous = "\uE76B";
    public const string Next = "\uE76C";
    public const string Location = "\uE707";
    public const string Repeat = "\uE8EE";
    public const string Outlook = "\uE715";
    public const string Accept = "\uE73E";
    public const string Tentative = "\uE9CE";
    public const string Decline = "\uE711";
    public const string Close = "\uE711";
    public const string Failed = "\uE783";
    public const string Retry = "\uE72C";
    public const string Free = "\uE823";
}

/// <summary>
/// First use, or the calendar not possible: why, and the one thing to do (<see cref="ConnectCard"/>, as the chats').
/// Connect asks Microsoft to let Crew read the calendar, from this click only.
/// </summary>
internal sealed class CalendarConnect
{
    private readonly ConnectCard _card = new(CalendarGlyphs.Calendar, "Your Teams meetings");

    public FrameworkElement Root => _card.Root;

    /// <summary>The words and the button for the calendar's state.</summary>
    public void Show()
    {
        var calendar = TeamsCalendar.Instance;
        if (!TeamsClock.Connected || calendar.State == TeamsCalendar.CalendarState.NoAccount)
            _card.Set("Connect your Microsoft account in Settings first: meetings come from your Outlook calendar.", "\uE713", "Settings", () => App.ShowSettings("microsoft"));
        else if (calendar.State == TeamsCalendar.CalendarState.SignedOut)
            _card.Set("Microsoft signed you out. Sign in again in Settings.", "\uE713", "Settings", () => App.ShowSettings("microsoft"));
        else if (calendar.State == TeamsCalendar.CalendarState.Refused)
            _card.Set("Your organisation doesn't let Crew read calendars yet. An admin can allow it for Crew's app.", "\uE72C", "Retry", ConnectAsync);
        else
            _card.Set("Today's meetings, Join, and invitations to answer: from your Outlook calendar, read only until you answer.", CalendarGlyphs.Calendar, "Connect", ConnectAsync);
    }

    private async Task ConnectAsync()
    {
        if (!await TeamsCalendar.Instance.ConnectAsync() && TeamsCalendar.Instance.Error is { } why)
            Toast(Root, why, error: true);
    }
}

/// <summary>
/// A range Crew couldn't read and has no copy of (offline, Outlook asking Crew to wait): said where the meetings go,
/// with Retry, never "No meetings", which would tell the user something false. The same in the dropdown and the tab;
/// why it failed is the toast's.
/// </summary>
internal sealed class CalendarFailed
{
    private readonly Button _retry;
    private bool _busy;

    public CalendarFailed(Func<Task> retry)
    {
        var t = Theme.Current;
        var icon = new FontIcon { Glyph = CalendarGlyphs.Failed, FontSize = 20, Foreground = Theme.B(t.Text3), HorizontalAlignment = HorizontalAlignment.Center };
        var words = new TextBlock
        {
            Text = "Couldn't read your calendar",
            FontSize = 13.5,
            FontWeight = FontWeights.SemiBold,
            Foreground = Theme.B(t.Text2),
            TextWrapping = TextWrapping.Wrap,
            TextAlignment = TextAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center,
        };
        AutomationProperties.SetLiveSetting(words, Microsoft.UI.Xaml.Automation.Peers.AutomationLiveSetting.Polite);
        _retry = CrewButton(CalendarGlyphs.Retry, "Retry");
        _retry.HorizontalAlignment = HorizontalAlignment.Center;
        _retry.Click += async (_, _) =>
        {
            if (_busy) return;
            _busy = true;
            _retry.IsEnabled = false;
            try { await retry(); }
            finally
            {
                _busy = false;
                _retry.IsEnabled = true;
            }
        };
        Root = new StackPanel
        {
            Spacing = 10,
            Margin = new Thickness(16, 32, 16, 16),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Top,
            Visibility = Visibility.Collapsed,
            Children = { icon, words, _retry },
        };
    }

    public FrameworkElement Root { get; }

    /// <summary>Shown in place of the meetings, or not.</summary>
    public bool On
    {
        get => Root.Visibility == Visibility.Visible;
        set => Root.Visibility = value ? Visibility.Visible : Visibility.Collapsed;
    }
}

/// <summary>The words and pieces the calendar's views share: a meeting's linked title, its answer, Join, Outlook.</summary>
internal static class MeetingText
{
    /// <summary>
    /// The issue keys a meeting's text names that become links: the user's Jira projects', or with no project in
    /// Settings only issues Crew has read (<see cref="ChatIssues.Find"/>), so "COVID-19" or "UTF-8" in a title isn't one.
    /// </summary>
    public static IReadOnlyList<string> Keys(string text) =>
        CalendarAgenda.IssueKeys(text, AppHost.Instance.Settings.ProjectKeys, key => ChatIssues.Find(key) is not null);

    /// <summary>
    /// Fills <paramref name="block"/> with <paramref name="text"/>, its issue keys as links that open the issue in a
    /// Crew tab (the accent colour, no underline). <paramref name="clicked"/> hears a key's click first (a row that
    /// opens on a click leaves it alone then).
    /// </summary>
    public static void Linked(TextBlock block, string text, Action? clicked = null)
    {
        block.Inlines.Clear();
        var keys = Keys(text);
        if (keys.Count == 0)
        {
            block.Inlines.Add(new Run { Text = text });
            return;
        }
        var at = 0;
        foreach (Match m in Regex.Matches(text, @"(?<![A-Za-z0-9_-])(" + string.Join("|", keys.Select(Regex.Escape)) + @")(?![0-9A-Za-z_])"))
        {
            if (m.Index > at) block.Inlines.Add(new Run { Text = text[at..m.Index] });
            var key = m.Value;
            var link = new Hyperlink { Foreground = Theme.B(Theme.Current.AccentText), UnderlineStyle = UnderlineStyle.None };
            link.Inlines.Add(new Run { Text = key });
            AutomationProperties.SetName(link, "Open " + key);
            link.Click += (_, _) =>
            {
                clicked?.Invoke();
                App.OpenIssue(key);
            };
            block.Inlines.Add(link);
            at = m.Index + m.Length;
        }
        if (at < text.Length) block.Inlines.Add(new Run { Text = text[at..] });
    }

    /// <summary>An answer's colour: accepted green, tentative yellow, declined red, not answered muted.</summary>
    public static string Color(MeetingResponse r) => r switch
    {
        MeetingResponse.Accepted or MeetingResponse.Organizer => Theme.Current.SuccessText,
        MeetingResponse.Tentative => Theme.Current.WarningText,
        MeetingResponse.Declined => Theme.Current.CriticalText,
        _ => Theme.Current.Text3,
    };

    /// <summary>The small "● Accepted" of a row: a dot and the word in the answer's colour.</summary>
    public static StackPanel Answer()
    {
        var dot = new Microsoft.UI.Xaml.Shapes.Ellipse { Width = 7, Height = 7, VerticalAlignment = VerticalAlignment.Center };
        var words = new TextBlock { FontSize = 12, VerticalAlignment = VerticalAlignment.Center };
        return new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Children = { dot, words } };
    }

    /// <summary>Shows an answer in an <see cref="Answer"/>: hollow and muted while not answered.</summary>
    public static void PaintAnswer(StackPanel answer, MeetingResponse r)
    {
        if (answer.Children is not [Microsoft.UI.Xaml.Shapes.Ellipse dot, TextBlock words]) return;
        var color = Color(r);
        var open = r is MeetingResponse.None or MeetingResponse.NotAnswered;
        dot.Fill = open ? null : Theme.B(color);
        dot.Stroke = open ? Theme.B(color) : null;
        dot.StrokeThickness = open ? 1.5 : 0;
        words.Text = MeetingResponses.Label(r);
        words.Foreground = Theme.B(color);
    }

    /// <summary>Opens a meeting's join link in Teams (the app when it's here), as the chats' Join does.</summary>
    public static Task JoinAsync(FrameworkElement anchor, CalendarEvent e) =>
        ChatSession.OpenInTeamsAsync(anchor, e.JoinUrl, "Teams gave no link for this meeting.");

    /// <summary>
    /// Shows or hides a meeting's Join and paints it: green while it's on, the accent in the 10 minutes before. A meeting
    /// that isn't on Teams says where Join goes on a long hover ("Join on zoom.us").
    /// </summary>
    public static void ShowJoin(Button join, CalendarEvent e, DateTimeOffset now)
    {
        var can = CalendarAgenda.CanJoin(e, now);
        join.Visibility = can ? Visibility.Visible : Visibility.Collapsed;
        if (!can) return;
        ChatSession.PaintJoin(join, live: e.InProgress(now), soon: true);
        ChatSession.HintJoin(join, e.JoinUrl);
    }

    /// <summary>"Layla Hammoud · Teams meeting": who and where, the parts there are.</summary>
    public static string WhoWhere(CalendarEvent e) =>
        string.Join(" · ", new[] { e.IsOrganizer ? "You" : e.Organizer?.Name, e.Where }.Where(s => !string.IsNullOrWhiteSpace(s)));
}

/// <summary>
/// A meeting's details, the same in the dropdown (under its row) and in the tab (the side panel): when and where, the
/// people and their answers, the preview folded with Show more, Accept / Tentative / Decline for an invitation (with a
/// note), and Open in Outlook. Changed in place when the meeting changes.
/// </summary>
internal sealed class MeetingDetails
{
    /// <summary>People shown before "+N more".</summary>
    private const int PeopleShown = 8;

    /// <summary>The preview's lines while folded.</summary>
    private const int FoldedLines = 4;

    private readonly StackPanel _root = new() { Spacing = 10 };
    private readonly TextBlock _when;
    private readonly TextBlock _where;
    private readonly StackPanel _whereRow;
    private readonly TextBlock _peopleHead;
    private readonly StackPanel _people = new() { Spacing = 6 };
    private readonly StackPanel _peopleBlock;
    private readonly TextBlock _preview;
    private readonly ShowMore _more;
    private readonly StackPanel _previewBlock;
    private readonly TextBox _note;
    private readonly Button _accept, _tentative, _decline;
    private readonly StackPanel _answerBlock;
    private readonly Button _outlook;
    private string _peopleShape = "";
    private bool _answering;

    public MeetingDetails()
    {
        var t = Theme.Current;
        _when = new TextBlock { FontSize = 12.5, Foreground = Theme.B(t.Text2), TextWrapping = TextWrapping.Wrap };
        _where = new TextBlock { FontSize = 12.5, Foreground = Theme.B(t.Text2), TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true };
        _whereRow = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            Children = { new FontIcon { Glyph = CalendarGlyphs.Location, FontSize = 12, Foreground = Theme.B(t.Text3), VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 2, 0, 0) }, _where },
        };

        _peopleHead = ChatSession.Caps("People");
        _peopleBlock = new StackPanel { Spacing = 8, Children = { _peopleHead, _people } };

        _preview = new TextBlock { FontSize = 12.5, Foreground = Theme.B(t.Text1), TextWrapping = TextWrapping.Wrap, MaxLines = FoldedLines, TextTrimming = TextTrimming.CharacterEllipsis, IsTextSelectionEnabled = true };
        _more = new ShowMore(_preview);
        _more.Button.Margin = new Thickness(-10, -2, 0, -2); // the chevron under the words' first letter
        _more.Toggled += open => _preview.MaxLines = open ? 0 : FoldedLines;
        // Long from the layout (as Ask Claude's questions): folded, the words were cut; open, they're taller than the fold.
        var folded = 0.0;
        void Measure()
        {
            if (!_more.Open)
            {
                if (_preview.IsTextTrimmed) folded = _preview.ActualHeight;
                _more.Long = _preview.IsTextTrimmed;
            }
            else _more.Long = folded > 0 && _preview.ActualHeight > folded * (FoldedLines + 0.5) / FoldedLines;
        }
        _preview.IsTextTrimmedChanged += (_, _) => Measure();
        _preview.SizeChanged += (_, _) => Measure();
        _previewBlock = new StackPanel { Spacing = 2, Children = { _preview, _more.Button } };

        _note = new TextBox { PlaceholderText = "Add a note", FontSize = 12.5, MaxLength = CalendarClient.CommentMax };
        AutomationProperties.SetName(_note, "Note with your answer");
        _accept = CrewButton(CalendarGlyphs.Accept, "Accept");
        _tentative = CrewButton(CalendarGlyphs.Tentative, "Maybe");
        _decline = CrewButton(CalendarGlyphs.Decline, "Decline");
        AutomationProperties.SetName(_tentative, "Tentative");
        Hint(_tentative, "Tentative");
        var answers = new[] { _accept, _tentative, _decline };
        foreach (var b in answers)
        {
            b.Padding = new Thickness(8, 5, 8, 5);
            b.HorizontalAlignment = HorizontalAlignment.Stretch;
            b.HorizontalContentAlignment = HorizontalAlignment.Center;
        }
        _accept.Click += async (_, _) => await AnswerAsync(MeetingAnswer.Accept);
        _tentative.Click += async (_, _) => await AnswerAsync(MeetingAnswer.Tentative);
        _decline.Click += async (_, _) => await AnswerAsync(MeetingAnswer.Decline);
        // Three equal columns across the details' width (the dropdown's is narrow): never wider than it. When a label
        // doesn't fit its column the three show their icons only, each named on a long hover.
        var buttons = new Grid { ColumnSpacing = 6 };
        for (var i = 0; i < answers.Length; i++)
        {
            buttons.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            Grid.SetColumn(answers[i], i);
            buttons.Children.Add(answers[i]);
        }
        var names = new[] { "Accept", "Tentative", "Decline" };
        var labels = answers.Select(b => b.Content is StackPanel { Children: [_, TextBlock label] } ? label : null).ToList();
        var needs = 0.0; // measured once, while the labels show (a hidden one measures 0)
        buttons.SizeChanged += (_, e) =>
        {
            if (e.NewSize.Width == e.PreviousSize.Width) return;
            var column = (e.NewSize.Width - buttons.ColumnSpacing * 2) / 3;
            // What a button needs with its label: the label's own width, the icon, the gap and the padding.
            if (needs == 0) needs = labels.Max(l => l is null ? 0 : FeedRow.MeasuredWidth(l) + 13 + 8 + 16 + 2);
            var iconsOnly = column < needs;
            for (var i = 0; i < answers.Length; i++)
            {
                if (labels[i] is { } l) l.Visibility = iconsOnly ? Visibility.Collapsed : Visibility.Visible;
                Hint(answers[i], iconsOnly || i == 1 ? names[i] : ""); // Maybe is "Tentative" on a hover always
            }
        };
        _answerBlock = new StackPanel { Spacing = 8, Children = { ChatSession.Caps("Your answer"), _note, buttons } };

        _outlook = CrewButton(CalendarGlyphs.Outlook, "Outlook", text: true);
        AutomationProperties.SetName(_outlook, "Open in Outlook");
        Hint(_outlook, "Open in Outlook");
        _outlook.HorizontalAlignment = HorizontalAlignment.Left;
        _outlook.Click += async (_, _) =>
        {
            if (Event?.WebLink is { } link && Uri.TryCreate(link, UriKind.Absolute, out var uri)) await OpenInBrowserAsync(uri);
            else Toast(_root, "Outlook gave no link for this meeting.", error: true);
        };

        _root.Children.Add(_when);
        _root.Children.Add(_whereRow);
        _root.Children.Add(_peopleBlock);
        _root.Children.Add(_previewBlock);
        _root.Children.Add(_answerBlock);
        _root.Children.Add(_outlook);
    }

    public FrameworkElement Root => _root;

    /// <summary>The meeting shown.</summary>
    public CalendarEvent? Event { get; private set; }

    /// <summary>
    /// Shows a meeting, changing only what differs from the one shown; the same meeting unchanged (a refresh, a redraw)
    /// changes nothing, so a selection in its preview stays.
    /// </summary>
    public void Show(CalendarEvent e)
    {
        if (Event?.SameAs(e) == true) return;
        var same = Event?.Id == e.Id;
        Event = e;
        var zone = TeamsCalendar.Zone;
        var start = TimeZoneInfo.ConvertTime(e.Start, zone);
        _when.Text = $"{start:dddd d MMMM} · {CalendarAgenda.TimeRange(e, zone)}" + (e.Recurring ? " · repeats" : "");
        _where.Text = e.Where;
        _whereRow.Visibility = e.Where.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        ShowPeople(e);
        if (!same)
        {
            _note.Text = "";
            _more.Fold();
        }
        var description = e.Description;
        MeetingText.Linked(_preview, description);
        _previewBlock.Visibility = description.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        _answerBlock.Visibility = e.IsInvitation ? Visibility.Visible : Visibility.Collapsed;
        PaintAnswers(e.MyResponse);
        _outlook.Visibility = e.WebLink is null ? Visibility.Collapsed : Visibility.Visible;
    }

    /// <summary>The organizer, then the people and their answers (rooms left out); built again only when they changed.</summary>
    private void ShowPeople(CalendarEvent e)
    {
        var people = e.Attendees.Where(a => a.Type != "resource").ToList();
        var shape = e.Organizer?.Email + "|" + string.Join("|", people.Select(p => $"{p.Email}/{p.Response}"));
        _peopleBlock.Visibility = people.Count > 0 || e.Organizer is not null && e.IsMeeting ? Visibility.Visible : Visibility.Collapsed;
        if (shape == _peopleShape) return;
        _peopleShape = shape;
        _people.Children.Clear();
        _peopleHead.Text = people.Count > 0 ? $"PEOPLE · {people.Count + (e.Organizer is null ? 0 : 1)}" : "ORGANIZER";
        if (e.Organizer is { } o) _people.Children.Add(Person(o.Name, "Organizer", Theme.Current.Text2));
        foreach (var p in people.Where(p => !p.Email.Equals(e.Organizer?.Email, StringComparison.OrdinalIgnoreCase)).Take(PeopleShown))
            _people.Children.Add(Person(p.Name, MeetingResponses.Label(p.Response) + (p.Type == "optional" ? " · optional" : ""), MeetingText.Color(p.Response)));
        var rest = people.Count - PeopleShown;
        if (rest > 0) _people.Children.Add(new TextBlock { Text = $"+{rest} more", FontSize = 12, Foreground = Theme.B(Theme.Current.Text3), Margin = new Thickness(30, 0, 0, 0) });
    }

    private static Grid Person(string name, string answer, string color)
    {
        var row = new Grid { ColumnSpacing = 8 };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var face = Avatar(name, 22);
        var who = new TextBlock { Text = name, FontSize = 12.5, Foreground = Theme.B(Theme.Current.Text1), TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
        var said = new TextBlock { Text = answer, FontSize = 12, Foreground = Theme.B(color), VerticalAlignment = VerticalAlignment.Center };
        Grid.SetColumn(who, 1);
        Grid.SetColumn(said, 2);
        row.Children.Add(face);
        row.Children.Add(who);
        row.Children.Add(said);
        return row;
    }

    /// <summary>The answer given is the filled button; the others outlined.</summary>
    private void PaintAnswers(MeetingResponse r)
    {
        Style(_accept, r == MeetingResponse.Accepted ? ButtonKind.Contained : ButtonKind.Outlined);
        Style(_tentative, r == MeetingResponse.Tentative ? ButtonKind.Contained : ButtonKind.Outlined);
        Style(_decline, r == MeetingResponse.Declined ? ButtonKind.Contained : ButtonKind.Outlined);
        foreach (var b in new[] { _accept, _tentative, _decline })
        {
            b.Translation = default; // flat inside a card
            b.Shadow = null;
        }
    }

    private async Task AnswerAsync(MeetingAnswer answer)
    {
        if (_answering || Event is not { } e) return;
        _answering = true;
        _accept.IsEnabled = _tentative.IsEnabled = _decline.IsEnabled = false;
        try
        {
            var done = await TeamsCalendar.Instance.AnswerAsync(e, answer, _note.Text);
            if (done.Ok)
            {
                _note.Text = "";
                Toast(_root, answer switch { MeetingAnswer.Accept => "Accepted", MeetingAnswer.Tentative => "Tentative", _ => "Declined" });
            }
            else Toast(_root, done.Error ?? "Outlook didn't take the answer.", error: true);
        }
        finally
        {
            _answering = false;
            _accept.IsEnabled = _tentative.IsEnabled = _decline.IsEnabled = true;
        }
    }
}

/// <summary>
/// A meeting's row in the dropdown: the time, the title (issue keys linked; struck through when cancelled), who and
/// where, the user's answer, and Join from 10 minutes before to the end. Ended ones are dimmed. A click opens the
/// details under it (<see cref="MeetingDetails"/>, built the first time). Built once per meeting and changed in place.
/// </summary>
internal sealed class MeetingRow
{
    private readonly Border _card;
    private readonly TextBlock _from;
    private readonly TextBlock _to;
    private readonly TextBlock _title;
    private readonly TextBlock _who;
    private readonly StackPanel _answer = MeetingText.Answer();
    private readonly Button _join = ChatSession.JoinButton(small: true);
    private readonly Border _detailsHolder = new() { Visibility = Visibility.Collapsed, Margin = new Thickness(62, 4, 4, 6) };
    // The shared picked look, under the row's content (its card's padding covered).
    private readonly Grid _picked = PickedMark(radius: 6, inset: 8);
    private MeetingDetails? _details;
    private DateTimeOffset _linkClicked;

    public MeetingRow(CalendarEvent e, Action<MeetingRow> toggled)
    {
        Event = e;
        var t = Theme.Current;
        _from = new TextBlock { FontSize = 13, FontWeight = FontWeights.SemiBold, Foreground = Theme.B(t.Text1) };
        _to = new TextBlock { FontSize = 12, Foreground = Theme.B(t.Text3) };
        var time = new StackPanel { Width = 52, Spacing = 1, Children = { _from, _to } };
        _title = new TextBlock { FontSize = 13.5, FontWeight = FontWeights.SemiBold, Foreground = Theme.B(t.Text1), TextWrapping = TextWrapping.Wrap, MaxLines = 2, TextTrimming = TextTrimming.CharacterEllipsis };
        _who = new TextBlock { FontSize = 12, Foreground = Theme.B(t.Text2), TextTrimming = TextTrimming.CharacterEllipsis };
        var middle = new StackPanel { Spacing = 3, Children = { _title, _who, _answer } };
        _join.VerticalAlignment = VerticalAlignment.Top;
        _join.Click += async (_, _) => await MeetingText.JoinAsync(_join, Event);

        var grid = new Grid { ColumnSpacing = 10 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(middle, 1);
        Grid.SetColumn(_join, 2);
        grid.Children.Add(time);
        grid.Children.Add(middle);
        grid.Children.Add(_join);
        _picked.Margin = new Thickness(-10, -8, -10, -8);
        _card = new Border
        {
            Background = Theme.B(t.Card),
            BorderThickness = new Thickness(1),
            BorderBrush = Theme.B(t.Card),
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(10, 8, 10, 8),
            Child = new Grid { Children = { _picked, grid } },
        };
        Pressable(_card, () =>
        {
            if (DateTimeOffset.UtcNow - _linkClicked < TimeSpan.FromMilliseconds(500)) return; // an issue key's click
            toggled(this);
        }, _join);
        Root = new StackPanel { Children = { _card, _detailsHolder } };
        Update(e, DateTimeOffset.Now);
    }

    public FrameworkElement Root { get; }

    public CalendarEvent Event { get; private set; }

    /// <summary>The details show under it.</summary>
    public bool Open => _detailsHolder.Visibility == Visibility.Visible;

    /// <summary>Opens or closes the details (built the first time).</summary>
    public void ShowDetails(bool on)
    {
        if (on && _details is null)
        {
            _details = new MeetingDetails();
            _detailsHolder.Child = _details.Root;
        }
        if (on) _details!.Show(Event);
        _detailsHolder.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
        AutomationProperties.SetName(_card, Event.Title + (on ? ", details open" : ""));
    }

    /// <summary>Picked for the side panel beside the agenda (the Calendar tab's Day view).</summary>
    public void Picked(bool on) => _picked.Visibility = on ? Visibility.Visible : Visibility.Collapsed;

    /// <summary>The next meeting of the day: outlined in the accent (the Calendar tab's agenda).</summary>
    public void Mark(bool next) => _card.BorderBrush = Theme.B(next ? Theme.Current.Accent : Theme.Current.Card);

    /// <summary>The meeting changed (a read, an answer): its texts in place.</summary>
    public void Update(CalendarEvent e, DateTimeOffset now)
    {
        var zone = TeamsCalendar.Zone;
        Event = e;
        if (e.IsAllDay)
        {
            _from.Text = "All day";
            _to.Text = "";
        }
        else
        {
            var range = CalendarAgenda.TimeRange(e, zone).Split('–');
            _from.Text = range[0];
            _to.Text = range.Length > 1 ? range[1] : "";
        }
        MeetingText.Linked(_title, e.Title, () => _linkClicked = DateTimeOffset.UtcNow);
        _title.TextDecorations = e.IsCancelled ? TextDecorations.Strikethrough : TextDecorations.None;
        _who.Text = MeetingText.WhoWhere(e);
        _who.Visibility = _who.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        _answer.Visibility = e.IsMeeting && !e.IsCancelled ? Visibility.Visible : Visibility.Collapsed;
        if (e.IsCancelled) _answer.Visibility = Visibility.Collapsed;
        MeetingText.PaintAnswer(_answer, e.MyResponse);
        AutomationProperties.SetName(_card, e.Title + (Open ? ", details open" : ""));
        if (_details is not null && Open) _details.Show(e);
        Tick(now);
    }

    /// <summary>The time moved on: dimmed once ended, Join from 10 minutes before, the start in the accent while it's on.</summary>
    public void Tick(DateTimeOffset now)
    {
        var t = Theme.Current;
        _card.Opacity = Event.Ended(now) || Event.IsCancelled || Event.MyResponse == MeetingResponse.Declined ? 0.55 : 1;
        _from.Foreground = Theme.B(Event.InProgress(now) && !Event.IsAllDay ? t.AccentText : t.Text1);
        MeetingText.ShowJoin(_join, Event, now);
    }
}
