using System.Globalization;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json.Nodes;

namespace Crew.Core.Teams;

/// <summary>
/// The user's Outlook calendar (Teams meetings and the rest) through Microsoft Graph, as the signed-in user: the events
/// of a range (/me/calendarView, only the fields Crew shows, its times in UTC, page after page), and an
/// answer to an invitation (accept, tentative, decline, with a short message, the organizer told). Reading needs
/// delegated Calendars.Read; answering Calendars.ReadWrite, a token of its own asked for the first time the user
/// answers. Neither needs admin consent. Graph's refusals and a failed connection come back as a
/// <see cref="ChatResult{T}"/> (the Teams calls' result), never as an exception.
/// https://learn.microsoft.com/graph/api/user-list-calendarview
/// </summary>
/// <param name="token">A token with Calendars.Read.</param>
/// <param name="answerToken">A token with Calendars.ReadWrite, asked for only when the user answers an invitation.</param>
/// <param name="zone">
/// The user's time zone: an all-day event's dates become its local midnights. Times are asked for in UTC, never in this
/// zone: a wall-clock time in the hour the clock repeats (the fall-back night) would stand for two instants.
/// </param>
public sealed class CalendarClient(HttpClient http, Func<CancellationToken, Task<string>> token,
    Func<CancellationToken, Task<string>>? answerToken, TimeZoneInfo zone)
{
    public const string Graph = ShiftsClient.Graph;

    /// <summary>
    /// Events a page (Graph's calendarView gives 10 unless asked), and the pages read at most (a busy week fits in one;
    /// past them the read is <see cref="CalendarEvents.Cut"/>).
    /// </summary>
    public const int PageSize = 50, MaxPages = 10;

    /// <summary>A message with an answer: Outlook takes more, but it is a short note.</summary>
    public const int CommentMax = 500;

    /// <summary>
    /// Only the fields Crew shows. onlineMeeting carries the join link (its joinUrl: Graph selects the whole object);
    /// responseStatus is the user's own answer; seriesMasterId and type tell an occurrence of a series.
    /// </summary>
    public const string Fields = "subject,start,end,isAllDay,location,organizer,attendees,isOnlineMeeting,onlineMeeting,"
        + "responseStatus,responseRequested,isOrganizer,showAs,isCancelled,bodyPreview,webLink,seriesMasterId,type";

    /// <summary>
    /// The time zone Graph is asked to give times in (Prefer: outlook.timezone): UTC, so each time is one instant. The
    /// user's zone would give wall-clock times, and on the fall-back night 01:30 happens twice (05:30Z and 06:30Z in
    /// New York): turned back into an instant, the second meeting would show and remind an hour early.
    /// </summary>
    public const string TimesIn = "UTC";

    /// <summary>The address of a range's first page.</summary>
    public static string ViewUrl(CalendarRange range) =>
        $"{Graph}/me/calendarView?startDateTime={Utc(range.Start)}&endDateTime={Utc(range.End)}"
        + $"&$select={Fields}&$orderby=start/dateTime&$top={PageSize}";

    /// <summary>
    /// The events of <paramref name="range"/> (those partly in it count, as calendarView's rule), all-day ones first
    /// then by start, each once. Cancelled meetings stay: the views strike them through. More than
    /// <see cref="MaxPages"/> pages: the first ones, the list marked <see cref="CalendarEvents.Cut"/>.
    /// </summary>
    public async Task<ChatResult<IReadOnlyList<CalendarEvent>>> EventsAsync(CalendarRange range, CancellationToken ct)
    {
        var events = new List<CalendarEvent>();
        var url = ViewUrl(range);
        for (var page = 0; page < MaxPages && url is not null; page++)
        {
            var (json, problem) = await CallAsync(HttpMethod.Get, url, null, token, ct);
            if (problem is not null) return problem.As<IReadOnlyList<CalendarEvent>>();
            foreach (var e in json?["value"]?.AsArray() ?? [])
                if (Parse(e, zone) is { } parsed) events.Add(parsed);
            url = Str(json?["@odata.nextLink"]);
        }
        var ordered = CalendarAgenda.Ordered(events.GroupBy(e => e.Id).Select(g => g.First()));
        return ChatResult<IReadOnlyList<CalendarEvent>>.Of(new CalendarEvents(ordered, cut: url is not null));
    }

    /// <summary>
    /// Answers an invitation as the user, the organizer told (sendResponse), with <paramref name="comment"/> when one is
    /// given (trimmed, <see cref="CommentMax"/> at most). Outlook takes a decline's meeting off the user's calendar.
    /// https://learn.microsoft.com/graph/api/event-accept
    /// </summary>
    public async Task<ChatResult<bool>> AnswerAsync(string eventId, MeetingAnswer answer, string? comment, CancellationToken ct)
    {
        if (eventId.Length == 0) return new(false, ChatProblem.Failed, "No meeting to answer.");
        var url = $"{Graph}/me/events/{Uri.EscapeDataString(eventId)}/{AnswerPath(answer)}";
        var (_, problem) = await CallAsync(HttpMethod.Post, url, AnswerBody(comment), answerToken ?? token, ct);
        return problem?.As<bool>() ?? ChatResult<bool>.Of(true);
    }

    /// <summary>Graph's action for an answer.</summary>
    public static string AnswerPath(MeetingAnswer answer) => answer switch
    {
        MeetingAnswer.Accept => "accept",
        MeetingAnswer.Tentative => "tentativelyAccept",
        _ => "decline",
    };

    /// <summary>The answer's body: the message when there is one, and sendResponse so the organizer hears it.</summary>
    public static JsonObject AnswerBody(string? comment)
    {
        var body = new JsonObject();
        if (comment?.Trim() is { Length: > 0 } c) body["comment"] = c.Length > CommentMax ? c[..CommentMax] : c;
        body["sendResponse"] = true;
        return body;
    }

    /// <summary>An event from Graph's JSON (times in <paramref name="zone"/>), or null when it isn't one Crew can show.</summary>
    public static CalendarEvent? Parse(JsonNode? e, TimeZoneInfo zone)
    {
        var id = Str(e?["id"]);
        if (id is null) return null;
        var allDay = Bool(e?["isAllDay"]);
        var start = Time(e?["start"], zone, allDay);
        var end = Time(e?["end"], zone, allDay);
        if (start is null || end is null) return null;
        if (end < start) end = start;
        var attendees = (e?["attendees"]?.AsArray() ?? [])
            .Select(a => new CalendarAttendee(
                Str(a?["emailAddress"]?["name"]) ?? Str(a?["emailAddress"]?["address"]) ?? "",
                Str(a?["emailAddress"]?["address"]) ?? "",
                Str(a?["type"]) ?? "required",
                MeetingResponses.Parse(Str(a?["status"]?["response"]))))
            .Where(a => a.Name.Length > 0 || a.Email.Length > 0)
            .ToList();
        var organizer = e?["organizer"]?["emailAddress"] is JsonObject o
            ? new CalendarPerson(Str(o["name"]) ?? Str(o["address"]) ?? "", Str(o["address"]) ?? "")
            : null;
        var preview = Str(e?["bodyPreview"]) ?? "";
        var online = Bool(e?["isOnlineMeeting"]);
        // The join link: the online meeting's, else one in the location or the preview (a meeting pasted by hand).
        var join = Str(e?["onlineMeeting"]?["joinUrl"])
            ?? ChatText.MeetingLinks(Str(e?["location"]?["displayName"])).FirstOrDefault()
            ?? ChatText.MeetingLinks(preview).FirstOrDefault();
        var isOrganizer = Bool(e?["isOrganizer"]);
        var mine = MeetingResponses.Parse(Str(e?["responseStatus"]?["response"]));
        if (isOrganizer && mine == MeetingResponse.None && attendees.Count > 0) mine = MeetingResponse.Organizer;
        return new CalendarEvent(
            id,
            Str(e?["subject"]) ?? "",
            start.Value,
            end.Value,
            allDay,
            Str(e?["location"]?["displayName"]) ?? "",
            organizer,
            attendees,
            online,
            join,
            mine,
            isOrganizer,
            e?["responseRequested"] is JsonValue rr && rr.TryGetValue<bool>(out var asked) ? asked : !isOrganizer,
            Str(e?["showAs"]) ?? "busy",
            Bool(e?["isCancelled"]),
            preview.Trim(),
            Str(e?["webLink"]),
            Str(e?["seriesMasterId"]),
            Str(e?["type"]) ?? "singleInstance");
    }

    /// <summary>
    /// Graph's dateTimeTimeZone (a wall-clock time and the zone it is in) as an instant: in the zone Graph names (UTC,
    /// as asked, or another Windows / IANA name), else in <paramref name="zone"/>. An all-day event's ends are the
    /// user's local midnights of those dates, whatever zone Outlook kept them in.
    /// </summary>
    public static DateTimeOffset? Time(JsonNode? dateTimeTimeZone, TimeZoneInfo zone, bool allDay = false)
    {
        if (Str(dateTimeTimeZone?["dateTime"]) is not { } text
            || !DateTime.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AllowWhiteSpaces | DateTimeStyles.RoundtripKind, out var wall)) return null;
        wall = DateTime.SpecifyKind(wall, DateTimeKind.Unspecified);
        if (allDay) return CalendarRange.Midnight(DateOnly.FromDateTime(wall), zone);
        return CalendarRange.Local(wall, Zone(Str(dateTimeTimeZone?["timeZone"]), zone));
    }

    /// <summary>The zone Graph named: the user's (by either of its names), UTC, else the system's, else the user's.</summary>
    public static TimeZoneInfo Zone(string? name, TimeZoneInfo zone)
    {
        if (string.IsNullOrWhiteSpace(name) || name == zone.Id || name == WindowsZone(zone)) return zone;
        if (name is "UTC" or "Etc/UTC" or "Coordinated Universal Time" or "tzone://Microsoft/Utc") return TimeZoneInfo.Utc;
        try { return TimeZoneInfo.FindSystemTimeZoneById(name); }
        catch (Exception ex) when (ex is TimeZoneNotFoundException or InvalidTimeZoneException) { return zone; }
    }

    /// <summary>Windows' name for a zone (Outlook names zones as Windows does), whatever name the system gave it: the user's zone when Graph names it.</summary>
    public static string WindowsZone(TimeZoneInfo zone)
    {
        if (zone == TimeZoneInfo.Utc || zone.Id is "Etc/UTC" or "UTC") return "UTC";
        return zone.HasIanaId && TimeZoneInfo.TryConvertIanaIdToWindowsId(zone.Id, out var windows) ? windows : zone.Id;
    }

    /// <summary>A refusal from Graph: its status (0 when Outlook wasn't reached) and the result to hand on.</summary>
    private sealed record Refusal(int Status, ChatProblem Problem, string Error, TimeSpan? RetryAfter)
    {
        public ChatResult<T> As<T>() => new(default, Problem, Error, RetryAfter);
    }

    private async Task<(JsonNode? Json, Refusal? Problem)> CallAsync(HttpMethod method, string url, JsonNode? body,
        Func<CancellationToken, Task<string>> withToken, CancellationToken ct)
    {
        HttpResponseMessage response;
        string text;
        try
        {
            using var request = new HttpRequestMessage(method, url);
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", await withToken(ct));
            request.Headers.TryAddWithoutValidation("Prefer", $"outlook.timezone=\"{TimesIn}\"");
            if (body is not null) request.Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json");
            response = await http.SendAsync(request, ct);
            text = await response.Content.ReadAsStringAsync(ct);
        }
        catch (Exception ex) when (ex is HttpRequestException || ex is TaskCanceledException && !ct.IsCancellationRequested)
        {
            var why = ex is TaskCanceledException ? "Outlook didn't answer in time." : "Couldn't reach Outlook: " + ex.Message;
            return (null, new Refusal(0, ChatProblem.Failed, why, null));
        }
        using (response)
        {
            if (response.IsSuccessStatusCode)
            {
                try { return (text.Length == 0 ? null : JsonNode.Parse(text), null); }
                catch (System.Text.Json.JsonException) { return (null, new Refusal(0, ChatProblem.Failed, "Outlook sent an answer Crew can't read.", null)); }
            }
            var status = (int)response.StatusCode;
            var problem = status switch
            {
                401 => ChatProblem.SignedOut,
                403 => ChatProblem.Forbidden,
                404 => ChatProblem.NotFound,
                429 => ChatProblem.Throttled,
                _ => ChatProblem.Failed,
            };
            TimeSpan? retry = problem == ChatProblem.Throttled ? ChatClient.RetryAfter(response.Headers.RetryAfter, DateTimeOffset.UtcNow) : null;
            return (null, new Refusal(status, problem, Message(status, text), retry));
        }
    }

    /// <summary>Graph's refusal in plain words, with the usual causes spelled out.</summary>
    public static string Message(int status, string body)
    {
        var (detail, _) = ShiftsClient.Error(body);
        var hint = status switch
        {
            401 => "Sign in to Microsoft again.",
            403 => "Outlook refused: Crew's app needs Calendars.Read (Calendars.ReadWrite to answer invitations) for your account, allowed in Microsoft Entra.",
            404 => "Outlook has no such meeting any more.",
            429 => "Outlook asks Crew to slow down; it tries again later.",
            _ => null,
        };
        return string.Join(" ", new[] { hint, detail }.Where(s => !string.IsNullOrWhiteSpace(s))) is { Length: > 0 } m ? m : $"Outlook answered {status}.";
    }

    private static string Utc(DateTimeOffset t) => t.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);

    private static bool Bool(JsonNode? node) => node is JsonValue v && v.TryGetValue<bool>(out var b) && b;

    private static string? Str(JsonNode? node) => node is JsonValue v && v.TryGetValue<string>(out var s) && s.Length > 0 ? s : null;
}

/// <summary>
/// A range's events as Graph gave them. <see cref="Cut"/>: Outlook had more than <see cref="CalendarClient.MaxPages"/>
/// pages (a shared or room calendar's week) and only the first ones were read.
/// </summary>
public sealed class CalendarEvents(IReadOnlyList<CalendarEvent> events, bool cut) : IReadOnlyList<CalendarEvent>
{
    public bool Cut { get; } = cut;

    public CalendarEvent this[int index] => events[index];

    public int Count => events.Count;

    public IEnumerator<CalendarEvent> GetEnumerator() => events.GetEnumerator();

    System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
}
