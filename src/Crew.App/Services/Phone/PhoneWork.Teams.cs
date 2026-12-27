using System.Collections.Concurrent;
using System.Text.Json.Nodes;
using Crew.App.Views;
using Crew.Core.Ai;
using Crew.Core.Git;
using Crew.Core.Phone;
using Crew.Core.Teams;

namespace Crew.App.Services;

/// <summary>The time clock, the people, the chats and the calendar. What Microsoft was never asked for is simply not there.</summary>
internal sealed partial class PhoneWork
{
    private const int ChatsWithMessages = 30, MessagesKept = 30;

    // ---- People and the clock ---------------------------------------------------------------------------------------

    /// <summary>A Teams person's id: the Jira one when Crew knows who they are there.</summary>
    private static string PersonId(string userId)
    {
        if (userId.Length == 0) return "";
        foreach (var m in S.Team) if (PeopleNames.TeamsPersonOf(m.AccountId)?.UserId == userId) return m.AccountId;
        return PhoneMap.TeamsPerson + userId;
    }

    private async Task PeopleAsync(PhonePublisher to)
    {
        var clock = TeamsClock.Instance;
        var (card, team, known) = await PhoneService.OnUi(() => Task.FromResult((clock.Card, clock.Team, clock.Known)));
        var chat = ChatReady;
        var people = new Dictionary<string, PhoneRecord>();
        foreach (var m in S.Team)
        {
            var teams = PeopleNames.TeamsPersonOf(m.AccountId);
            people[m.AccountId] = PhoneMap.Person(m.AccountId, PeopleNames.Of(m), teams is null ? null : team.FirstOrDefault(t => t.UserId == teams.UserId), chat && teams is not null && m.AccountId != S.MyAccountId);
        }
        foreach (var t in team) if (PersonId(t.UserId) is var id && !people.ContainsKey(id)) people[id] = PhoneMap.Person(id, t.Name, t, chat);
        foreach (var p in TeamsChat.Instance.Chats.SelectMany(c => c.Members)) if (p.UserId.Length > 0 && PersonId(p.UserId) is var id && !people.ContainsKey(id)) people[id] = PhoneMap.Person(id, p.Name, null, chat);
        to.Sync("person", people.Values);

        var ready = TeamsClock.Configured && known && !clock.NeedsSignIn;
        var models = (await BuilderAgents.ModelsAsync()).Where(m => m is { IsAuto: false, Decision: false, Offline: false });
        to.Sync("me", [PhoneRecord.Of("me", "me", ("personId", S.MyAccountId), ("name", S.MyName() ?? clock.MyName), ("email", S.JiraEmail),
            ("places", TeamsClock.Configured ? ClockPlace.All : null), ("place", TeamsClock.Configured ? clock.Place : null),
            ("clock", !ready ? null : PhoneRecord.Object(("state", PhoneMap.Clock(card is null ? ClockState.Out : card.OnBreak ? ClockState.Break : ClockState.In)),
                ("since", card is null ? null : card.OnBreak ? card.BreakSince ?? card.ClockedInAt : card.ClockedInAt), ("place", card?.Place))),
            ("clockReady", ready), ("models", models.Select(m => (JsonNode)PhoneRecord.Object(("id", new ModelRef(m.Provider, m.Model).Id), ("name", $"{m.Model} · {m.Provider}")))),
            ("model", GitAssist.Model(S).Id), ("mode", GitAssist.Auto(S) ? PhoneModes.Auto : PhoneModes.ReadOnly))]);
    }

    private static Task<PhoneOutcome> ClockAsync(PhoneCommand.Clock c) => PhoneService.OnUi(() => TeamsClock.WithoutWindowAsync(async () =>
    {
        var clock = TeamsClock.Instance;
        if (!TeamsClock.Configured) return PhoneOutcome.Failed("Set up the Teams clock in Crew on your PC first.");
        await clock.RefreshAsync(); // clocked in or out in Teams meanwhile
        if (clock.NeedsSignIn) return PhoneOutcome.Failed("Microsoft signed you out. Sign in to it in Crew on your PC, or use Teams.");
        if (!clock.Known || clock.Error is not null) return PhoneOutcome.Failed("Crew can't reach the Teams clock now. Try again, or use Teams.");
        switch (c.Do)
        {
            case PhoneCommand.Clock.In:
                if (clock.Card is not null) return PhoneOutcome.Done("You were clocked in already.");
                if (c.Place is not null)
                {
                    if (ClockPlace.Of(c.Place) is not { } place) return PhoneOutcome.Failed("Crew doesn't know this place.");
                    if (place != clock.Place) clock.SetPlace(place);
                }
                await clock.ClockInAsync();
                break;
            case PhoneCommand.Clock.Out:
                if (clock.Card is null) return PhoneOutcome.Done("You were clocked out already.");
                await clock.ClockOutAsync();
                break;
            default:
                if (clock.Card is not { } card) return PhoneOutcome.Failed("You aren't clocked in.");
                var start = c.Do == PhoneCommand.Clock.Break;
                if (card.OnBreak == start) return PhoneOutcome.Done(start ? "You were on a break already." : "Your break had ended already.");
                await clock.BreakAsync();
                break;
        }
        return clock.Error is { } error ? PhoneOutcome.Failed(error) : PhoneOutcome.Done();
    }));

    // ---- Chats ------------------------------------------------------------------------------------------------------

    private readonly ConcurrentDictionary<string, string> _pictures = []; // a picture's short name → its address in Teams
    private readonly ConcurrentDictionary<string, string> _sent = []; // a message sent for a phone → its request
    private readonly Dictionary<string, (string? Last, IReadOnlyList<PhoneRecord> Messages)> _messages = []; // Chats' alone
    private readonly ConcurrentDictionary<string, byte> _chatTouched = [];

    /// <summary>A message in this chat was added, edited or deleted.</summary>
    public void ChatTouched(string chatId) => _chatTouched[chatId] = 0;

    private static bool ChatReady => TeamsClock.Connected && TeamsChat.AllowedNow && TeamsChat.Instance.State == TeamsChat.ChatState.Ready;
    private const string NoChat = "Crew can't use your Teams chats yet. Allow it in Crew on your PC.";

    private async Task ChatsAsync(PhonePublisher to, CancellationToken ct)
    {
        if (!TeamsClock.Connected || !TeamsChat.AllowedNow) { to.Sync("chat", []); to.Sync("message", []); return; }
        var teams = TeamsChat.Instance;
        if (teams.State != TeamsChat.ChatState.Ready) return; // not read yet, or Teams doesn't answer: what is there stays
        var chats = teams.Chats.OrderByDescending(c => c.Last?.At ?? c.Updated).ToList();
        to.Sync("chat", chats.Select(c => PhoneMap.Chat(c, S.MyAccountId is null ? null : S.MyName(), p => PersonId(p.UserId))));
        var failed = new HashSet<string>();
        var newest = chats.Take(ChatsWithMessages).ToList();
        foreach (var chat in newest)
        {
            var touched = _chatTouched.TryRemove(chat.Id, out _);
            if (!touched && _messages.TryGetValue(chat.Id, out var had) && had.Last == chat.Last?.Id) continue;
            var page = await teams.KeptAsync(chat.Id);
            if (page is null || chat.Last is { } last && page.Messages.All(m => m.Id != last.Id)) page = (await teams.PeekAsync(chat.Id, ct)).Value;
            if (page is null) { failed.Add(chat.Id); continue; }
            _messages[chat.Id] = (chat.Last?.Id, Messages(page.Messages.OrderByDescending(m => m.At).Take(MessagesKept)));
        }
        var ids = newest.Select(c => c.Id).ToHashSet();
        foreach (var gone in _messages.Keys.Where(k => !ids.Contains(k)).ToList()) _messages.Remove(gone);
        to.Sync("message", _messages.Values.SelectMany(m => m.Messages), k => !failed.Any(f => k.StartsWith(f + "/", StringComparison.Ordinal)));
    }

    private IReadOnlyList<PhoneRecord> Messages(IEnumerable<ChatPost> posts) => [.. posts.Where(m => !m.Deleted).Select(m =>
    {
        foreach (var p in m.Pictures ?? []) _pictures[p.Key] = p.Url;
        return PhoneMap.Message(m, PersonId, TeamsChat.IssueKeys(m.Text), _sent.GetValueOrDefault(m.ChatId + "/" + m.Id));
    })];

    private async Task<PhoneOutcome> OpenMessagesAsync(string chatId, long? before, PhonePublisher to, CancellationToken ct)
    {
        if (!ChatReady) return PhoneOutcome.Failed(NoChat);
        if (TeamsChat.Instance.Find(chatId) is null) return PhoneOutcome.Failed("This chat isn't there any more.");
        var page = before is { } ms ? await TeamsChat.Instance.EarlierAsync(chatId, DateTimeOffset.FromUnixTimeMilliseconds(ms), ct) : await TeamsChat.Instance.PeekAsync(chatId, ct);
        if (page.Value is not { } read) return PhoneOutcome.Failed(page.Error ?? "Crew can't reach Teams now. Try again.");
        foreach (var m in Messages(read.Messages)) to.Open(m);
        return PhoneOutcome.Done();
    }

    /// <summary>Where a message's picture is. After a restart its messages are looked through again, on this PC only.</summary>
    private async Task<string?> ChatPictureAsync(string reference)
    {
        if (!reference.StartsWith("c-", StringComparison.Ordinal) || !ChatReady) return null;
        var key = reference[2..];
        if (_pictures.TryGetValue(key, out var url)) return url;
        foreach (var chat in TeamsChat.Instance.Chats)
            if (await TeamsChat.Instance.KeptAsync(chat.Id) is { } page && page.Messages.SelectMany(m => m.Pictures ?? []).FirstOrDefault(p => p.Key == key) is { } found) return _pictures[key] = found.Url;
        return null;
    }

    private async Task<PhoneOutcome> ChatSendAsync(PhoneCommand.ChatSend c, CancellationToken ct)
    {
        if (!ChatReady) return PhoneOutcome.Failed(NoChat);
        var teams = TeamsChat.Instance;
        ChatThread? chat;
        if (c.ChatId is { } id) chat = teams.Find(id);
        else
        {
            var person = c.PersonId!;
            ChatResult<ChatThread>? made = null;
            if (S.Team.FirstOrDefault(m => m.AccountId == person) is { } member) made = await teams.ChatWithAsync(member.AccountId, member.DisplayName, null, ct);
            else if (person.StartsWith(PhoneMap.TeamsPerson, StringComparison.Ordinal) && person[PhoneMap.TeamsPerson.Length..] is var user
                && (teams.Chats.SelectMany(x => x.Members).FirstOrDefault(p => p.UserId == user) ?? (TeamsClock.Instance.Team.FirstOrDefault(t => t.UserId == user) is { } t ? new ChatPerson(t.UserId, t.Name) : null)) is { } known)
                made = await teams.ChatWithAsync(known);
            if (made is { Ok: false }) return PhoneOutcome.Failed(made.Error ?? "Crew can't reach Teams now. Try again.");
            chat = made?.Value;
        }
        if (chat is null) return PhoneOutcome.Failed(c.ChatId is null ? "Crew can't find this person in Teams." : "This chat isn't there any more.");
        var pictures = c.Picture is { } p ? await ChatPictures.PrepareAsync([new("photo.jpg", p.Data, PhonePicture.Mime)]) : null;
        var sent = await teams.SendAsync(chat.Id, c.Text ?? "", null, ct, pictures);
        // No answer in time, or one Crew can't read: Teams may have it, so nobody is told to send it again.
        if (sent is { Ok: false, Problem: ChatProblem.Failed, Error: { } said } && said.StartsWith("Teams ", StringComparison.Ordinal)
            && (said.Contains("didn't answer") || said.Contains("sent an answer") || said.Contains("took the message")))
            return PhoneOutcome.Unsure("Crew can't tell if the message was sent. Look at the chat first.");
        if (!sent.Ok) return PhoneOutcome.Failed(sent.Error ?? "Teams didn't take the message.");
        _sent[chat.Id + "/" + sent.Value!.Id] = c.RequestId;
        ChatTouched(chat.Id);
        PublishAgain?.Invoke(PhoneArea.Chats);
        return PhoneOutcome.Done(made: chat.Id + "/" + sent.Value.Id);
    }

    private static async Task<PhoneOutcome> ChatReadAsync(string chatId)
    {
        if (!ChatReady) return PhoneOutcome.Failed(NoChat);
        if (TeamsChat.Instance.Find(chatId) is null) return PhoneOutcome.Failed("This chat isn't there any more.");
        var done = await TeamsChat.Instance.MarkReadAsync(chatId);
        return done.Ok ? PhoneOutcome.Done() : PhoneOutcome.Failed(done.Error ?? "Crew can't reach Teams now. Try again.");
    }

    // ---- The calendar -----------------------------------------------------------------------------------------------

    private IReadOnlyList<CalendarEvent> _meetings = [];

    /// <summary>7 days back and 30 ahead, from midnight: the same stretch all day, so Outlook is asked every 5 minutes at most.</summary>
    private static CalendarRange MeetingDays()
    {
        var zone = TeamsCalendar.Zone;
        var today = DateOnly.FromDateTime(DateTime.Now);
        DateTimeOffset At(DateOnly d) => new(d.ToDateTime(TimeOnly.MinValue), zone.GetUtcOffset(d.ToDateTime(TimeOnly.MinValue)));
        return new(At(today.AddDays(-7)), At(today.AddDays(31)), CalendarSpan.Week, today.AddDays(-7));
    }

    private async Task MeetingsAsync(PhonePublisher to, CancellationToken ct)
    {
        if (!TeamsCalendar.Connected) { to.Sync("meeting", []); return; }
        var read = await TeamsCalendar.Instance.ReadAsync(MeetingDays(), opening: false, ct);
        if (!read.Ok) return; // not reached now: what is there stays
        Volatile.Write(ref _meetings, read.Value!);
        to.Sync("meeting", read.Value!.Select(PhoneMap.Meeting));
    }

    private async Task<PhoneOutcome> AnswerMeetingAsync(PhoneCommand.MeetingAnswer c, CancellationToken ct)
    {
        if (!TeamsCalendar.Connected) return PhoneOutcome.Failed("Connect your calendar in Crew on your PC first.");
        var all = Volatile.Read(ref _meetings);
        if (all.Count == 0 && (await TeamsCalendar.Instance.ReadAsync(MeetingDays(), opening: false, ct)).Value is { } read) all = read;
        if (all.FirstOrDefault(e => e.Id == c.Id) is not { } meeting) return PhoneOutcome.Failed("This meeting isn't in your calendar any more.");
        if (meeting.IsCancelled) return PhoneOutcome.Failed("This meeting was cancelled.");
        if (meeting.IsOrganizer) return PhoneOutcome.Failed("This is your own meeting.");
        var answer = c.Answer switch { "accept" => MeetingAnswer.Accept, "maybe" => MeetingAnswer.Tentative, _ => MeetingAnswer.Decline };
        var done = await TeamsClock.WithoutWindowAsync(() => TeamsCalendar.Instance.AnswerAsync(meeting, answer, null));
        return done.Ok ? PhoneOutcome.Done()
            : done.Problem is ChatProblem.NeedsSignIn or ChatProblem.Forbidden ? PhoneOutcome.Failed("Answer one meeting in Crew on your PC first, so Microsoft can ask you to allow it.")
            : PhoneOutcome.Failed(done.Error ?? "Crew can't reach Outlook now. Try again.");
    }
}
