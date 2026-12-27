using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Crew.Core.Board;

namespace Crew.Core.Phone;

/// <summary>A picture that came with a request: a JPEG, checked to be one.</summary>
public sealed record PhonePicture(byte[] Data)
{
    public const string Mime = "image/jpeg";
}

/// <summary>
/// What a phone asked for, checked: every kind is a type of its own with only the values it may have. Nothing here is ever
/// part of a command line or a path; keys and ids are looked up among what Crew itself knows.
/// </summary>
/// <param name="Target">Requests about the same thing run one after another.</param>
public abstract record PhoneCommand(string Target)
{
    /// <param name="Line">Of a file: the line it is opened at.</param>
    /// <param name="View">Of the board: the filters to look for.</param>
    /// <param name="Have">Of a file: when the copy that the phone has was changed.</param>
    public sealed record Open(string Type, string Key, long? Before, int? Line = null, long? Have = null, HomeView? View = null) : PhoneCommand($"open:{Type}:{Key}:{Before}");
    public sealed record Refresh() : PhoneCommand("refresh");
    public sealed record CardDone(string Id) : PhoneCommand("card:" + Id);
    public sealed record IssueComment(string Key, string Text) : PhoneCommand("issue:" + Key);
    public sealed record IssueMove(string Key, string Move) : PhoneCommand("issue:" + Key);
    public sealed record IssueAssign(string Key, string? PersonId) : PhoneCommand("issue:" + Key);
    public sealed record IssueDraft(string RequestId, string Text, PhonePicture? Picture) : PhoneCommand("draft:" + RequestId);
    public sealed record IssueCreate(string RequestId, string Title, string? Text, string Type, string Project, string? PersonId, string? Priority, PhonePicture? Picture)
        : PhoneCommand("create:" + RequestId);
    public sealed record AskSend(string RequestId, string? ThreadId, string? ProjectId, string Text, string? Mode, string? Model, PhonePicture? Picture, string? File = null)
        : PhoneCommand("thread:" + (ThreadId ?? RequestId));
    public sealed record AskAnswer(string ThreadId, string AskId, string? Option, string? Text) : PhoneCommand("thread:" + ThreadId);
    public sealed record AskStop(string ThreadId) : PhoneCommand("stop:" + ThreadId);
    public sealed record AskUndo(string ThreadId, string Change) : PhoneCommand("thread:" + ThreadId);
    /// <param name="Way">merge, squash or rebase; empty with a method that is a command.</param>
    /// <param name="Method">One of the methods the PC offers, by its id.</param>
    /// <param name="Inputs">What the method asks for, by the input's id.</param>
    public sealed record PrMerge(string Key, string Way, string Head, string? Method = null, IReadOnlyDictionary<string, string>? Inputs = null) : PhoneCommand("pr:" + Key);
    public sealed record PrHide(string Key, bool Hidden) : PhoneCommand("pr:" + Key);
    public sealed record PrClose(string Key, string Head) : PhoneCommand("pr:" + Key);
    public sealed record PrStop(string Key, string Run) : PhoneCommand("pr:" + Key);
    public sealed record ProjectRun(string Id, bool Start) : PhoneCommand("project:" + Id);
    public sealed record Clock(string Do, string? Place) : PhoneCommand("clock")
    {
        public const string In = "in", Break = "break", Back = "back", Out = "out";
    }
    public sealed record ChatSend(string RequestId, string? ChatId, string? PersonId, string? Text, PhonePicture? Picture) : PhoneCommand("chat:" + (ChatId ?? PersonId));
    public sealed record ChatRead(string ChatId) : PhoneCommand("chat:" + ChatId);
    public sealed record MeetingAnswer(string Id, string Answer) : PhoneCommand("meeting:" + Id);
}

/// <summary>The <c>do</c> table of docs/phone-protocol.md: what each request takes, and how long it is good for.</summary>
public static partial class PhoneCommands
{
    public const string UpdateCrew = "Update Crew on your PC.";
    public const int MaxText = 20_000;
    public static readonly IReadOnlySet<string> Opens = new HashSet<string> { "issueText", "picture", "prText", "diff", "output", "turn", "message", "files", "file", "board" };
    public static readonly IReadOnlySet<string> Modes = new HashSet<string> { PhoneModes.Auto, PhoneModes.ReadOnly };

    /// <summary>How long the request is good for; null for one this Crew doesn't know.</summary>
    public static TimeSpan? GoodFor(string? what) => what switch
    {
        "clock.in" or "clock.break" or "clock.back" or "clock.out" => TimeSpan.FromSeconds(30),
        "pr.merge" or "pr.close" or "pr.stop" or "project.start" or "project.stop" => TimeSpan.FromMinutes(1),
        "open" or "refresh" or "ask.stop" or "ask.undo" => TimeSpan.FromMinutes(2),
        "issue.draft" or "ask.send" or "chat.send" => TimeSpan.FromMinutes(10),
        "card.done" or "issue.comment" or "issue.move" or "issue.assign" or "issue.create" or "ask.answer" or "chat.read" or "meeting.answer" or "pr.hide" => TimeSpan.FromMinutes(60),
        _ => null,
    };

    private sealed class Bad(string what) : Exception(what);

    /// <summary>The checked command, or why not: a sentence for the person.</summary>
    public static (PhoneCommand? Command, string? Error) Read(string requestId, string? what, JsonObject? args)
    {
        if (GoodFor(what) is null) return (null, UpdateCrew);
        try { return (Command(requestId, what!, new Args(args ?? [])), null); }
        catch (Bad ex) { return (null, ex.Message); }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or FormatException or JsonException) { return (null, "Crew couldn't read this request."); }
    }

    private static PhoneCommand Command(string id, string what, Args a) => what switch
    {
        "open" => Open(a),
        "refresh" => new PhoneCommand.Refresh(),
        "card.done" => new PhoneCommand.CardDone(a.Need("id", AnyId(), "card")),
        "issue.comment" => new PhoneCommand.IssueComment(a.Issue(), a.Words("text", MaxText) ?? throw new Bad("The comment is empty.")),
        "issue.move" => new PhoneCommand.IssueMove(a.Issue(), a.Need("move", AnyId(), "status")),
        "issue.assign" => new PhoneCommand.IssueAssign(a.Issue(), a.May("personId", AnyId(), "person")),
        "issue.draft" => a.Words("text", MaxText) is var text && a.Picture() is var picture && (text ?? (object?)picture) is not null
            ? new PhoneCommand.IssueDraft(id, text ?? "", picture) : throw new Bad("Write what the issue is about."),
        "issue.create" => new PhoneCommand.IssueCreate(id, a.Line("title", 255) ?? throw new Bad("The issue needs a title."), a.Words("text", MaxText),
            a.Line("type", 100) ?? throw new Bad("Choose the issue's type."), a.Need("project", ProjectKey(), "project"), a.May("personId", AnyId(), "person"), a.Line("priority", 50), a.Picture()),
        "ask.send" => AskSend(id, a),
        "ask.answer" => a.May("option", AnyId(), "answer") is var option && a.Words("text", MaxText) is var words && (option ?? words) is not null
            ? new PhoneCommand.AskAnswer(a.Need("threadId", ShortId(), "thread"), a.Need("askId", AnyId(), "question"), option, words) : throw new Bad("The answer is empty."),
        "ask.stop" => new PhoneCommand.AskStop(a.Need("threadId", ShortId(), "thread")),
        "ask.undo" => new PhoneCommand.AskUndo(a.Need("threadId", ShortId(), "thread"), a.Need("change", ShortId(), "change")),
        "pr.merge" => PrMerge(a),
        "pr.hide" => new PhoneCommand.PrHide(a.Need("key", PrKey(), "pull request"), a.Flag("hidden")),
        "pr.close" => new PhoneCommand.PrClose(a.Need("key", PrKey(), "pull request"), a.Need("head", Commit(), "commit").ToLowerInvariant()),
        "pr.stop" => new PhoneCommand.PrStop(a.Need("key", PrKey(), "pull request"), a.Need("run", ShortId(), "run")),
        "project.start" or "project.stop" => new PhoneCommand.ProjectRun(a.Need("id", ShortId(), "project"), what == "project.start"),
        "clock.in" => new PhoneCommand.Clock(PhoneCommand.Clock.In, a.Line("place", 100)),
        "clock.break" => new PhoneCommand.Clock(PhoneCommand.Clock.Break, null),
        "clock.back" => new PhoneCommand.Clock(PhoneCommand.Clock.Back, null),
        "clock.out" => new PhoneCommand.Clock(PhoneCommand.Clock.Out, null),
        "chat.send" => ChatSend(id, a),
        "chat.read" => new PhoneCommand.ChatRead(a.Need("chatId", AnyId(), "chat")),
        "meeting.answer" => new PhoneCommand.MeetingAnswer(a.Need("id", LongId(), "meeting"),
            a.Line("answer", 10) is "accept" or "maybe" or "decline" ? a.Line("answer", 10)! : throw new Bad("Choose an answer.")),
        _ => throw new Bad(UpdateCrew),
    };

    private static PhoneCommand.Open Open(Args a)
    {
        var type = a.Line("t", 20);
        if (type is null || !Opens.Contains(type)) throw new Bad(type is null ? "Crew couldn't read this request." : UpdateCrew);
        var key = type switch
        {
            "issueText" => a.Need("k", IssueKey(), "issue"),
            "prText" => a.Need("k", PrKey(), "pull request"),
            "output" or "turn" or "files" => a.Need("k", ShortId(), "item"),
            "file" => a.Need("k", FileRef(), "file"),
            "board" => a.Need("k", BoardId(), "board"),
            "message" => a.Need("k", AnyId(), "chat"),
            _ => a.Need("k", RefId(), "item"),
        };
        return new(type, key, type == "message" ? a.Time("before") : null, type == "file" ? a.Count("line", 10_000_000) : null, type == "file" ? a.Time("have") : null, type == "board" ? a.View() : null);
    }

    private static PhoneCommand.PrMerge PrMerge(Args a)
    {
        var method = a.May("method", ShortId(), "way to merge");
        var way = method is "merge" or "squash" or "rebase" ? method : method is not null ? "" : a.Line("way", 10);
        if (way is not ("merge" or "squash" or "rebase" or "")) throw new Bad("Choose how to merge.");
        return new(a.Need("key", PrKey(), "pull request"), way, a.Need("head", Commit(), "commit").ToLowerInvariant(), method, a.Lines("inputs", 20, 200));
    }

    private static PhoneCommand.AskSend AskSend(string id, Args a)
    {
        var thread = a.May("threadId", ShortId(), "thread");
        var project = a.May("projectId", ShortId(), "project");
        if (thread is null && project is null) throw new Bad("Choose a project.");
        var text = a.Words("text", MaxText);
        var picture = a.Picture();
        if (text is null && picture is null) throw new Bad("The message is empty.");
        var mode = a.Line("mode", 20);
        if (mode is not null && !Modes.Contains(mode)) throw new Bad(UpdateCrew);
        return new(id, thread, project, text ?? "", mode, a.May("model", AnyId(), "model"), picture, a.May("file", ShortId(), "file"));
    }

    private static PhoneCommand.ChatSend ChatSend(string id, Args a)
    {
        var chat = a.May("chatId", AnyId(), "chat");
        var person = a.May("personId", AnyId(), "person");
        if (chat is null == person is null) throw new Bad("Choose who to write to.");
        var text = a.Words("text", MaxText);
        var picture = a.Picture();
        return text is null && picture is null ? throw new Bad("The message is empty.") : new(id, chat, person, text, picture);
    }

    /// <summary>One request's args: text from outside, so each is checked as it is read.</summary>
    private sealed class Args(JsonObject o)
    {
        private string? Raw(string name) => o[name] switch
        {
            null => null,
            JsonValue v when v.TryGetValue<string>(out var s) => s,
            _ => throw new Bad("Crew couldn't read this request."),
        };

        public string? May(string name, Regex shape, string what) =>
            Raw(name) is not { Length: > 0 } s ? null : shape.IsMatch(s) ? s : throw new Bad($"Crew doesn't know this {what}.");

        public string Need(string name, Regex shape, string what) => May(name, shape, what) ?? throw new Bad($"Crew doesn't know this {what}.");

        public string Issue() => Need("key", IssueKey(), "issue");

        /// <summary>One line, trimmed; null when empty.</summary>
        public string? Line(string name, int max) => Words(name, max) is not { } s ? null : s.Any(char.IsControl) ? throw new Bad("Crew couldn't read this request.") : s;

        /// <summary>What the person wrote: its lines kept, other control characters taken out.</summary>
        public string? Words(string name, int max)
        {
            if (Raw(name) is not { } raw) return null;
            if (raw.Length > max * 2) throw new Bad("The text is too long.");
            var s = string.Concat(raw.ReplaceLineEndings("\n").Where(c => c is '\n' or '\t' || !char.IsControl(c))).Trim();
            return s.Length == 0 ? null : s.Length <= max ? s : throw new Bad("The text is too long.");
        }

        public long? Time(string name)
        {
            if (o[name] is null) return null;
            var n = new PhoneRecord("", "", o).Number(name);
            return n is > 0 and < 253_402_300_799_000 ? n : throw new Bad("Crew couldn't read this request.");
        }

        public bool Flag(string name) => o[name] is JsonValue v && v.TryGetValue<bool>(out var b) ? b : throw new Bad("Crew couldn't read this request.");

        /// <summary>One-line texts by their ids; null when there are none.</summary>
        public IReadOnlyDictionary<string, string>? Lines(string name, int most, int max)
        {
            if (o[name] is null) return null;
            if (o[name] is not JsonObject all || all.Count > most) throw new Bad("Crew couldn't read this request.");
            var each = new Args(all);
            return all.ToDictionary(p => ShortId().IsMatch(p.Key) ? p.Key : throw new Bad("Crew couldn't read this request."), p => each.Line(p.Key, max) ?? "");
        }

        /// <summary>A board's filters (docs/phone-protocol.md, Board): names of this shape, and only the choices the board has.</summary>
        public HomeView View()
        {
            if (o["view"] is not JsonObject v) throw new Bad("Crew couldn't read this request.");
            var filters = v["filters"] switch { null => new JsonObject(), JsonObject f => f, _ => throw new Bad("Crew couldn't read this request.") };
            string? One(string name, IEnumerable<string> of) => new Args(filters).Line(name, 20) is not { } s ? null : of.Contains(s) ? s : throw new Bad(UpdateCrew);
            var epics = filters["epics"] switch { null => new JsonArray(), JsonArray a => a, _ => throw new Bad("Crew couldn't read this request.") };
            if (epics.Count > 100) throw new Bad("Choose fewer filters.");
            return new()
            {
                Types = Names(v, "types"), Statuses = Names(v, "statuses"), People = Names(v, "people"),
                Filters = new()
                {
                    Priorities = Names(filters, "priorities"), Due = One("due", ViewFilters.DueChoices.Select(c => c.Tag)), Updated = One("updated", ViewFilters.UpdatedChoices.Select(c => c.Tag)),
                    Epics = [.. epics.Select(e => new ViewEpic(e is JsonObject x ? new Args(x).Need("key", IssueKey(), "epic") : throw new Bad("Crew couldn't read this request."), ""))],
                },
            };
        }

        private static List<string> Names(JsonObject of, string name)
        {
            if (of[name] is null) return [];
            if (of[name] is not JsonArray list) throw new Bad("Crew couldn't read this request.");
            if (list.Count > 100) throw new Bad("Choose fewer filters.");
            return [.. list.Select(x => x is JsonValue v && v.TryGetValue<string>(out var s) && s.Length is > 0 and <= 200 && !s.Any(char.IsControl) ? s : throw new Bad("Crew couldn't read this request.")).Distinct()];
        }

        /// <summary>A number from 1; null when there is none.</summary>
        public int? Count(string name, int max) =>
            o[name] is null ? null : new PhoneRecord("", "", o).Number(name) is { } n && n >= 1 && n <= max ? (int)n : throw new Bad("Crew couldn't read this request.");

        public PhonePicture? Picture()
        {
            if (Raw("picture") is not { Length: > 0 } s) return null;
            var data = new byte[s.Length / 4 * 3 + 3];
            return Convert.TryFromBase64String(s, data, out var n) && n > 4 && data[0] == 0xFF && data[1] == 0xD8 && data[2] == 0xFF
                ? new(data[..n]) : throw new Bad("The picture can't be read.");
        }
    }

    [GeneratedRegex(@"\A[A-Z][A-Z0-9_]{0,30}-[0-9]{1,9}\z")] private static partial Regex IssueKey();
    [GeneratedRegex(@"\A[A-Z][A-Z0-9_]{0,30}\z")] private static partial Regex ProjectKey();
    [GeneratedRegex(@"\A[A-Za-z0-9._-]{1,100}(?:/[A-Za-z0-9._-]{1,100})?#[0-9]{1,9}\z")] private static partial Regex PrKey();
    [GeneratedRegex(@"\A(?:[0-9a-fA-F]{40}|[0-9a-fA-F]{64})\z")] private static partial Regex Commit();
    [GeneratedRegex(@"\A[A-Za-z0-9_-]{1,64}\z")] private static partial Regex ShortId();
    [GeneratedRegex(@"\A[A-Za-z0-9_-]{1,64}(?:/full)?\z")] private static partial Regex RefId();
    [GeneratedRegex(@"\A[A-Za-z0-9_-]{1,64}(?:/[1-9][0-9]{0,2})?\z")] private static partial Regex FileRef();
    [GeneratedRegex(@"\A[0-9a-f]{1,64}\z")] private static partial Regex BoardId();
    /// <summary>An id of Jira's, Teams' or a model's, or a short name: letters, digits and the marks those have, no spaces at its ends.</summary>
    [GeneratedRegex(@"\A(?! )[\p{L}\p{N}_:@.|/ ()\[\]&'+-]{1,200}(?<! )\z")] private static partial Regex AnyId();
    [GeneratedRegex(@"\A[A-Za-z0-9_=+/-]{1,1000}\z")] private static partial Regex LongId();
}

/// <summary>What Ask Claude may do in a thread: the two modes the Git tab has.</summary>
public static class PhoneModes
{
    public const string Auto = "auto", ReadOnly = "readonly";
}
