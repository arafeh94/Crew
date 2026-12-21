using System.Globalization;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Crew.Core.Teams;

/// <summary>A team the signed-in user is in.</summary>
public record TeamInfo(string Id, string Name);

/// <summary>
/// The user's open time card: clocked in (since when), maybe on a break (since when), in which team, and where
/// (<see cref="ClockPlace"/>, from the clock-in's note; null when it has none, e.g. clocked in from the Teams app).
/// </summary>
public record TimeCard(string Id, DateTimeOffset ClockedInAt, bool OnBreak, DateTimeOffset? BreakSince, string TeamId = "", string? Place = null);

public enum ClockState { In, Break, Out }

/// <summary>A reason a team's schedule offers for time off ("Vacation", "Sick"), with its Teams icon name.</summary>
public record TimeOffReason(string Id, string Name, string Icon);

/// <summary>The signed-in user: Graph id and name as "First Last".</summary>
public record Profile(string Id, string Name);

/// <summary>A member of a team: user id and display name.</summary>
public record Member(string UserId, string Name, string? Email = null);

/// <summary>
/// A teammate on the time clock today: in (since clock-in), on a break (since it started) or out (since clock-out),
/// and where they clocked in (<see cref="ClockPlace"/>; null without a note).
/// </summary>
public record TeamClock(string UserId, string Name, ClockState State, DateTimeOffset Since, string? Place = null);

/// <summary>
/// Where someone clocked in: Shifts has no such field, so Crew writes it as the clock-in's note ("Office", "Remote"),
/// which managers see on the time card, and reads it back from everyone's cards.
/// </summary>
public static class ClockPlace
{
    public const string Office = "Office", Remote = "Remote";

    public static readonly IReadOnlyList<string> All = [Office, Remote];

    /// <summary>The place a clock-in note names (any case, tags or spaces around it), or null for any other note.</summary>
    public static string? Of(string? note)
    {
        if (string.IsNullOrWhiteSpace(note)) return null;
        var text = System.Text.RegularExpressions.Regex.Replace(note, "<[^>]*>", " ").Trim();
        return All.FirstOrDefault(p => text.Equals(p, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>The saved choice as a place: Office unless it is Remote.</summary>
    public static string Normal(string? saved) => Of(saved) ?? Office;
}

public class ShiftsException(int status, string message, string? code = null) : Exception(message)
{
    public int Status { get; } = status;
    /// <summary>Graph's most specific error code (the inner one when there is one), e.g. TimeClockStateInvalid.</summary>
    public string? Code { get; } = code;
    /// <summary>Teams refused a clock-in because the user is already clocked in (in this team or another).</summary>
    public bool AlreadyClockedIn => Code == "TimeClockStateInvalid" || (Status == 412 && Message.Contains("not clocked out", StringComparison.OrdinalIgnoreCase));
}

/// <summary>
/// The Teams Shifts time clock through Microsoft Graph, as the signed-in user (delegated Schedule.ReadWrite.All):
/// clock in, clock out, start and end a break, and find the user's open time card.
/// https://learn.microsoft.com/graph/api/timecard-clockin
/// </summary>
/// <param name="membersToken">A token with TeamMember.Read.All, for the team's members and their names (a time card
/// carries only a user id). Kept apart so that a missing consent costs only the names, never the clock.</param>
public class ShiftsClient(HttpClient http, Func<CancellationToken, Task<string>> token, Func<CancellationToken, Task<string>>? membersToken = null,
    Func<CancellationToken, Task<string>>? namesToken = null)
{
    public const string Graph = "https://graph.microsoft.com/v1.0";
    private static readonly string[] OpenStates = ["clockedIn", "onBreak"];

    /// <summary>The signed-in user's id (time cards are listed for the whole team).</summary>
    public async Task<string> MeAsync(CancellationToken ct) =>
        (await SendAsync(HttpMethod.Get, Graph + "/me?$select=id", null, ct))?["id"]?.GetValue<string>()
        ?? throw new ShiftsException(0, "Graph didn't say who you are.");

    /// <summary>Who is signed in (User.Read): id, and the name as First Last (Graph's display name when either is missing).</summary>
    public async Task<Profile> ProfileAsync(CancellationToken ct)
    {
        var me = await SendAsync(HttpMethod.Get, Graph + "/me?$select=id,givenName,surname,displayName", null, ct);
        var id = Str(me?["id"]) ?? throw new ShiftsException(0, "Graph didn't say who you are.");
        return new Profile(id, FullName(Str(me?["givenName"]), Str(me?["surname"]), Str(me?["displayName"])));
    }

    /// <summary>"First Last" from Graph's parts, else its display name, else "".</summary>
    public static string FullName(string? given, string? surname, string? display)
    {
        var parts = new[] { given?.Trim(), surname?.Trim() }.Where(p => !string.IsNullOrEmpty(p)).ToArray();
        return parts.Length == 2 ? string.Join(' ', parts) : display?.Trim() is { Length: > 0 } d ? d : string.Join(' ', parts);
    }

    public async Task<IReadOnlyList<TeamInfo>> TeamsAsync(CancellationToken ct)
    {
        var json = await SendAsync(HttpMethod.Get, Graph + "/me/joinedTeams?$select=id,displayName", null, ct);
        return (json?["value"]?.AsArray() ?? [])
            .Select(t => new TeamInfo(t?["id"]?.GetValue<string>() ?? "", t?["displayName"]?.GetValue<string>() ?? ""))
            .Where(t => t.Id.Length > 0)
            .OrderBy(t => t.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    /// <summary>The user's time card in this team that is still open (clocked in or on a break), or null.</summary>
    public async Task<TimeCard?> CurrentAsync(string teamId, string userId, CancellationToken ct)
    {
        foreach (var state in OpenStates)
            await foreach (var card in CardsAsync(teamId, $"state eq '{state}'", ct))
            {
                // Checked here too, in case Graph ignores the filter.
                if (Str(card["userId"]) == userId && OpenStates.Contains(Str(card["state"])) && Parse(card, teamId) is { } open)
                    return open;
            }
        return null;
    }

    /// <summary>
    /// Everyone on the team's time clock today, except <paramref name="exceptUserId"/>: who is in, on a break, or
    /// clocked out since <paramref name="dayStart"/>. Cards carry user ids, usually without names: see
    /// <see cref="WithRoster"/>. Clocked-out cards are left out when Graph won't filter them by date, rather than
    /// reading the team's whole history.
    /// </summary>
    public Task<IReadOnlyList<TeamClock>> TeamTodayAsync(string teamId, DateTimeOffset dayStart, string exceptUserId, CancellationToken ct) =>
        TeamCardsTodayAsync(teamId, dayStart, exceptUserId, ct);

    /// <summary>The team's members with their names (TeamMember.Read.All, through the members token), page after page.</summary>
    public async Task<IReadOnlyList<Member>> MembersAsync(string teamId, CancellationToken ct)
    {
        var members = new List<Member>();
        string? url = $"{Graph}/teams/{Esc(teamId)}/members";
        for (var page = 0; url is not null && page < 20; page++)
        {
            var json = await SendAsync(HttpMethod.Get, url, null, ct, membersToken ?? token);
            foreach (var m in json?["value"]?.AsArray() ?? [])
                if (Str(m?["userId"]) is { } id) members.Add(new Member(id, Str(m?["displayName"]) ?? "", Str(m?["email"])));
            url = Str(json?["@odata.nextLink"]);
        }
        return members;
    }

    /// <summary>
    /// The members as the directory has them: first and last name, mail and sign-in name (User.ReadBasic.All, through
    /// the names token), 20 people per Graph batch. A person the directory doesn't return keeps the member's own name
    /// and email.
    /// </summary>
    public async Task<IReadOnlyList<TeamsPerson>> PeopleAsync(IReadOnlyList<Member> members, CancellationToken ct)
    {
        var found = new Dictionary<string, JsonNode>();
        foreach (var chunk in members.Select(m => m.UserId).Distinct().Chunk(20))
        {
            var requests = new JsonArray();
            for (var i = 0; i < chunk.Length; i++)
                requests.Add(new JsonObject { ["id"] = i.ToString(CultureInfo.InvariantCulture), ["method"] = "GET", ["url"] = $"/users/{Esc(chunk[i])}?$select=id,givenName,surname,mail,userPrincipalName" });
            var json = await SendAsync(HttpMethod.Post, Graph + "/$batch", new JsonObject { ["requests"] = requests }, ct, namesToken ?? membersToken ?? token);
            foreach (var r in json?["responses"]?.AsArray() ?? [])
                if (r?["status"]?.GetValue<int>() == 200 && r["body"] is { } body && Str(body["id"]) is { } id) found[id] = body;
        }
        return members.GroupBy(m => m.UserId).Select(g =>
        {
            var m = g.First();
            found.TryGetValue(m.UserId, out var u);
            var emails = new[] { m.Email, Str(u?["mail"]), Str(u?["userPrincipalName"]) }.OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            return new TeamsPerson(m.UserId, m.Name, emails, Str(u?["givenName"]), Str(u?["surname"]));
        }).ToList();
    }

    /// <summary>
    /// Someone in the directory by email (User.ReadBasic.All, through the names token): whoever has it as their mail
    /// or sign-in name. Null when no one, or more than one, has it. For people outside the Teams team (a Jira person
    /// to chat with, say).
    /// </summary>
    public async Task<TeamsPerson?> FindUserAsync(string email, CancellationToken ct)
    {
        email = email.Trim();
        if (email.Length < 3 || !email.Contains('@')) return null;
        var q = email.Replace("'", "''");
        var filter = Uri.EscapeDataString($"mail eq '{q}' or userPrincipalName eq '{q}'");
        var json = await SendAsync(HttpMethod.Get, $"{Graph}/users?$filter={filter}&$select=id,displayName,givenName,surname,mail,userPrincipalName", null, ct,
            namesToken ?? membersToken ?? token);
        var hits = (json?["value"]?.AsArray() ?? []).Where(u => Str(u?["id"]) is not null).ToList();
        if (hits.Count != 1) return null;
        var u = hits[0]!;
        var emails = new[] { Str(u["mail"]), Str(u["userPrincipalName"]) }.OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        return new TeamsPerson(Str(u["id"])!, Str(u["displayName"]) ?? FullName(Str(u["givenName"]), Str(u["surname"]), null), emails, Str(u["givenName"]), Str(u["surname"]));
    }

    /// <summary>
    /// The time clock with the roster: each card gets its member's name, and members with no card today join as
    /// out (Since = <see cref="DateTimeOffset.MinValue"/>: not in today), after those who clocked out, by name.
    /// </summary>
    public static IReadOnlyList<TeamClock> WithRoster(IReadOnlyList<TeamClock> today, IReadOnlyList<Member> members, string exceptUserId)
    {
        var names = members.GroupBy(m => m.UserId).ToDictionary(g => g.Key, g => g.First().Name);
        var list = today.Select(p => p.Name.Length == 0 && names.TryGetValue(p.UserId, out var n) ? p with { Name = n } : p).ToList();
        var seen = list.Select(p => p.UserId).ToHashSet();
        list.AddRange(members
            .Where(m => m.UserId != exceptUserId && seen.Add(m.UserId))
            .OrderBy(m => m.Name, StringComparer.OrdinalIgnoreCase)
            .Select(m => new TeamClock(m.UserId, m.Name, ClockState.Out, DateTimeOffset.MinValue)));
        return list;
    }

    private async Task<IReadOnlyList<TeamClock>> TeamCardsTodayAsync(string teamId, DateTimeOffset dayStart, string exceptUserId, CancellationToken ct)
    {
        var people = new Dictionary<string, TeamClock>();
        void Add(JsonNode card)
        {
            var user = Str(card["userId"]);
            if (user is null || user == exceptUserId) return;
            var entry = Entry(card, user);
            if (entry is null) return;
            // An open card wins over a closed one; between two closed ones, the latest clock-out.
            if (!people.TryGetValue(user, out var had) || (had.State == ClockState.Out && (entry.State != ClockState.Out || entry.Since > had.Since)))
                people[user] = entry;
        }

        foreach (var state in OpenStates)
            await foreach (var card in CardsAsync(teamId, $"state eq '{state}'", ct))
                if (OpenStates.Contains(Str(card["state"]))) Add(card);
        try
        {
            var since = dayStart.ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture);
            await foreach (var card in CardsAsync(teamId, $"state eq 'clockedOut' and clockInEvent/dateTime ge {since}", ct))
                if (Str(card["state"]) == "clockedOut" && Entry(card, "") is { } e && e.Since >= dayStart) Add(card);
        }
        catch (ShiftsException ex) when (ex.Status == 400) { }

        return people.Values
            .OrderBy(p => p.State)
            .ThenBy(p => p.State == ClockState.Out ? -p.Since.ToUnixTimeSeconds() : p.Since.ToUnixTimeSeconds())
            .ToList();
    }

    /// <summary>One card as a teammate's state: since clock-in when in, since the open break, since clock-out when out.</summary>
    private static TeamClock? Entry(JsonNode card, string user)
    {
        // Cards usually carry only ids: an empty name is filled from the directory afterwards.
        var name = Str(card["createdBy"]?["user"]?["displayName"]) ?? "";
        if (Str(card["state"]) == "clockedOut")
            return DateTimeOffset.TryParse(Str(card["clockOutEvent"]?["dateTime"]), CultureInfo.InvariantCulture, DateTimeStyles.None, out var outAt)
                ? new TeamClock(user, name, ClockState.Out, outAt) : null;
        if (Parse(card) is not { } open) return null;
        return open.OnBreak
            ? new TeamClock(user, name, ClockState.Break, open.BreakSince ?? open.ClockedInAt, open.Place)
            : new TeamClock(user, name, ClockState.In, open.ClockedInAt, open.Place);
    }

    /// <summary>
    /// Hours each person worked in [from, to) on this team's time clock. Asks Teams for the cards clocked in from a day
    /// before (a night shift that started the evening before); when Teams refuses that filter, reads all the cards.
    /// </summary>
    public async Task<IReadOnlyList<WorkTime>> WorkAsync(string teamId, DateTimeOffset from, DateTimeOffset to, DateTimeOffset now, CancellationToken ct)
    {
        var cards = new List<JsonNode>();
        var since = from.AddDays(-1).ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture);
        var until = to.ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture);
        try
        {
            await foreach (var card in CardsAsync(teamId, $"clockInEvent/dateTime ge {since} and clockInEvent/dateTime lt {until}", ct, 100))
                cards.Add(card);
        }
        catch (ShiftsException ex) when (ex.Status == 400)
        {
            cards.Clear();
            await foreach (var card in CardsAsync(teamId, "", ct, 200)) cards.Add(card);
        }
        return WorkHours.Tally(cards, from, to, now);
    }

    /// <summary>
    /// How long the user has worked today on these teams' time clocks: every card of the day (one clocked in the evening
    /// before counts from midnight; one still open, up to <paramref name="now"/>), breaks left out. Null when no team
    /// would show its cards.
    /// </summary>
    public async Task<TimeSpan?> MyDayAsync(IEnumerable<string> teamIds, string userId, DateTimeOffset dayStart, DateTimeOffset now, CancellationToken ct)
    {
        var cards = new List<JsonNode>();
        var read = false;
        var since = dayStart.AddDays(-1).ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture);
        foreach (var team in teamIds.Where(t => t.Length > 0).Distinct())
        {
            try
            {
                await foreach (var card in CardsAsync(team, $"clockInEvent/dateTime ge {since}", ct))
                    if (Str(card["userId"]) == userId) cards.Add(card);
                read = true;
            }
            catch (ShiftsException ex) when (ex.Status is 400 or 403 or 404) { }
        }
        if (!read) return null;
        return WorkHours.Tally(cards, dayStart, dayStart.AddDays(1), now).FirstOrDefault()?.Worked ?? TimeSpan.Zero;
    }

    /// <summary>A team's time cards matching an OData filter, page after page (at most 20 pages).</summary>
    private async IAsyncEnumerable<JsonNode> CardsAsync(string teamId, string filter, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct, int maxPages = 20)
    {
        string? url = $"{Graph}/teams/{Esc(teamId)}/schedule/timeCards" + (filter.Length > 0 ? "?$filter=" + filter : "");
        for (var page = 0; url is not null && page < maxPages; page++)
        {
            var json = await SendAsync(HttpMethod.Get, url, null, ct);
            foreach (var card in json?["value"]?.AsArray() ?? [])
                if (card is not null) yield return card;
            url = Str(json?["@odata.nextLink"]);
        }
    }

    /// <summary>
    /// The user's open time card in any of these teams, the first team first: Teams lets a user be clocked in on one
    /// schedule at a time, and that needn't be the team picked in Crew. A team that refuses (no schedule, clock off) is skipped.
    /// </summary>
    public async Task<TimeCard?> FindOpenAsync(IEnumerable<string> teamIds, string userId, CancellationToken ct)
    {
        foreach (var team in teamIds.Where(t => t.Length > 0).Distinct())
        {
            try
            {
                if (await CurrentAsync(team, userId, ct) is { } open) return open;
            }
            catch (ShiftsException ex) when (ex.Status is 403 or 404) { }
        }
        return null;
    }

    /// <param name="place">Office or Remote (<see cref="ClockPlace"/>): sent as the clock-in's note. Null sends none.</param>
    public async Task<TimeCard> ClockInAsync(string teamId, CancellationToken ct, string? place = null) =>
        Parse(await SendAsync(HttpMethod.Post, $"{Graph}/teams/{Esc(teamId)}/schedule/timeCards/clockIn", ClockInBody(place), ct), teamId)
        ?? throw new ShiftsException(0, "Clocked in, but Graph sent no time card back.");

    /// <summary>The clock-in's body: the place as a plain-text note, or nothing.</summary>
    public static JsonObject ClockInBody(string? place) =>
        ClockPlace.Of(place) is { } p ? new JsonObject { ["notes"] = new JsonObject { ["contentType"] = "text", ["content"] = p } } : new JsonObject();

    public Task ClockOutAsync(string teamId, string cardId, CancellationToken ct) =>
        SendAsync(HttpMethod.Post, $"{Graph}/teams/{Esc(teamId)}/schedule/timeCards/{Esc(cardId)}/clockOut", new JsonObject(), ct);

    public Task StartBreakAsync(string teamId, string cardId, CancellationToken ct) =>
        SendAsync(HttpMethod.Post, $"{Graph}/teams/{Esc(teamId)}/schedule/timeCards/{Esc(cardId)}/startBreak", new JsonObject(), ct);

    public Task EndBreakAsync(string teamId, string cardId, CancellationToken ct) =>
        SendAsync(HttpMethod.Post, $"{Graph}/teams/{Esc(teamId)}/schedule/timeCards/{Esc(cardId)}/endBreak", new JsonObject(), ct);

    /// <summary>The time off reasons the team's schedule offers (Shifts → Settings), active ones only, in Teams' order.</summary>
    public async Task<IReadOnlyList<TimeOffReason>> TimeOffReasonsAsync(string teamId, CancellationToken ct)
    {
        var json = await SendAsync(HttpMethod.Get, $"{Graph}/teams/{Esc(teamId)}/schedule/timeOffReasons", null, ct);
        return (json?["value"]?.AsArray() ?? [])
            .Where(r => r?["isActive"] is not JsonValue v || !v.TryGetValue<bool>(out var on) || on)
            .Select(r => (Id: Str(r?["id"]), Name: Str(r?["displayName"]), Icon: Str(r?["iconType"]) ?? "none"))
            .Where(r => r.Id is not null && r.Name is not null)
            .Select(r => new TimeOffReason(r.Id!, r.Name!, r.Icon))
            .ToList();
    }

    /// <summary>
    /// Asks the team's managers for time off, as the signed-in user: Teams files it as a pending request, the same as
    /// one made in the Shifts app. https://learn.microsoft.com/graph/api/timeoffrequest-post
    /// </summary>
    public Task RequestTimeOffAsync(string teamId, string userId, string reasonId, DateTimeOffset start, DateTimeOffset end, string? message, CancellationToken ct) =>
        SendAsync(HttpMethod.Post, $"{Graph}/teams/{Esc(teamId)}/schedule/timeOffRequests", TimeOffBody(userId, reasonId, start, end, message), ct);

    /// <summary>The time off request Graph takes: times in UTC, the note only when there is one.</summary>
    public static JsonObject TimeOffBody(string userId, string reasonId, DateTimeOffset start, DateTimeOffset end, string? message)
    {
        if (end <= start) throw new ArgumentException("Time off must end after it starts.");
        var body = new JsonObject
        {
            ["senderUserId"] = userId,
            ["timeOffReasonId"] = reasonId,
            ["startDateTime"] = start.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture),
            ["endDateTime"] = end.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture),
        };
        if (!string.IsNullOrWhiteSpace(message)) body["senderMessage"] = message.Trim();
        return body;
    }

    /// <summary>
    /// Whole days off, from the first day to the last (both included), as the user's local midnights: Teams shows a
    /// time off from 00:00 to the next day's 00:00 as one full day.
    /// </summary>
    public static (DateTimeOffset Start, DateTimeOffset End) WholeDays(DateOnly first, DateOnly last, TimeZoneInfo zone)
    {
        if (last < first) (first, last) = (last, first);
        DateTimeOffset Midnight(DateOnly d)
        {
            var local = d.ToDateTime(TimeOnly.MinValue);
            return new DateTimeOffset(local, zone.GetUtcOffset(local));
        }
        return (Midnight(first), Midnight(last.AddDays(1)));
    }

    /// <summary>A time card from Graph's JSON: when the clock-in happened and whether a break is open.</summary>
    public static TimeCard? Parse(JsonNode? card, string teamId = "")
    {
        var id = card?["id"]?.GetValue<string>();
        if (id is null || !DateTimeOffset.TryParse(card?["clockInEvent"]?["dateTime"]?.GetValue<string>(), CultureInfo.InvariantCulture, DateTimeStyles.None, out var since)) return null;
        DateTimeOffset? breakSince = null;
        foreach (var b in card?["breaks"]?.AsArray() ?? [])
            if (b?["end"] is null && DateTimeOffset.TryParse(b?["start"]?["dateTime"]?.GetValue<string>(), CultureInfo.InvariantCulture, DateTimeStyles.None, out var start)) breakSince = start;
        var onBreak = card?["state"]?.GetValue<string>() == "onBreak" || breakSince is not null;
        return new TimeCard(id, since, onBreak, onBreak ? breakSince : null, teamId, ClockPlace.Of(Str(card?["clockInEvent"]?["notes"]?["content"])));
    }

    private static string Esc(string s) => Uri.EscapeDataString(s);

    /// <summary>
    /// Any Microsoft Graph call as the signed-in user (a widget's crew.microsoft): what Graph answers, status and body,
    /// errors included, so a user without access to something gets Graph's own 403 and no more.
    /// </summary>
    /// <param name="path">From the version on: /v1.0/... or /beta/...</param>
    public async Task<(int Status, string Body)> RawAsync(string method, string path, string? jsonBody, CancellationToken ct)
    {
        if (!path.StartsWith("/v1.0/", StringComparison.Ordinal) && !path.StartsWith("/beta/", StringComparison.Ordinal))
            throw new ArgumentException("A Microsoft Graph path starts with /v1.0/ or /beta/", nameof(path));
        using var request = new HttpRequestMessage(new HttpMethod(method.ToUpperInvariant()), "https://graph.microsoft.com" + path);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", await token(ct));
        if (jsonBody is not null) request.Content = new StringContent(jsonBody, Encoding.UTF8, "application/json");
        using var response = await http.SendAsync(request, ct);
        return ((int)response.StatusCode, await response.Content.ReadAsStringAsync(ct));
    }

    private async Task<JsonNode?> SendAsync(HttpMethod method, string url, JsonNode? body, CancellationToken ct,
        Func<CancellationToken, Task<string>>? withToken = null)
    {
        using var request = new HttpRequestMessage(method, url);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", await (withToken ?? token)(ct));
        if (body is not null) request.Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json");
        using var response = await http.SendAsync(request, ct);
        var text = await response.Content.ReadAsStringAsync(ct);
        if (!response.IsSuccessStatusCode)
        {
            var status = (int)response.StatusCode;
            throw new ShiftsException(status, Message(status, text), Error(text).Code);
        }
        return text.Length == 0 ? null : JsonNode.Parse(text);
    }

    /// <summary>
    /// Graph's error message and most specific code. Shifts sometimes puts a whole error JSON inside error.message:
    /// that one is unwrapped, so the user reads a sentence, not JSON.
    /// </summary>
    public static (string? Message, string? Code) Error(string body)
    {
        string? message = null, code = null;
        for (var depth = 0; depth < 3 && body.TrimStart().StartsWith('{'); depth++)
        {
            JsonNode? error;
            try { error = JsonNode.Parse(body)?["error"]; }
            catch (JsonException) { break; }
            if (error is null) break;
            code = Str(error["innererror"]?["code"]) ?? Str(error["code"]) ?? code;
            message = Str(error["message"]);
            if (message is null) break;
            body = message;
        }
        return (message, code);
    }

    private static string? Str(JsonNode? node) => node is JsonValue v && v.TryGetValue<string>(out var s) && s.Length > 0 ? s : null;

    /// <summary>Graph's error in plain words, with the usual causes spelled out.</summary>
    public static string Message(int status, string body)
    {
        var (detail, code) = Error(body);
        var hint = status switch
        {
            401 => "Connect your Microsoft account again (Settings → Microsoft account).",
            403 => "Teams refused: the app needs Schedule.ReadWrite.All with admin consent, and you must be in this team's Shifts schedule.",
            404 => "This team has no Shifts schedule, or the time clock is off (Shifts → Settings → Time clock).",
            _ => null,
        };
        return string.Join(" ", new[] { hint, detail }.Where(s => !string.IsNullOrWhiteSpace(s))) is { Length: > 0 } m ? m : $"Teams answered {status}.";
    }
}
