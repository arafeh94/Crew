using System.Globalization;
using System.Text.RegularExpressions;
using Crew.Core.Jira;
using Crew.Core.Settings;

namespace Crew.Core.Issues;

/// <summary>What an @token in the New issue note sets.</summary>
public enum TokenKind { Person, Type, Points, Due, Parent, Watcher }

/// <summary>
/// A recognised @token. <paramref name="Value"/>: the person's account id, the type name, the tier, the date
/// (yyyy-MM-dd) or the parent's key. <paramref name="Label"/>: what its chip shows.
/// </summary>
public record NoteToken(TokenKind Kind, string Value, string Label)
{
    public int? Points => Kind == TokenKind.Points ? int.Parse(Value, CultureInfo.InvariantCulture) : null;
    public DateOnly? Due => Kind == TokenKind.Due ? DateOnly.ParseExact(Value, "yyyy-MM-dd", CultureInfo.InvariantCulture) : null;
}

/// <summary>A suggestion for the @word being typed: <paramref name="Insert"/> is the handle (without @) it stands for.</summary>
public record TokenSuggestion(NoteToken Token, string Insert, string? Detail = null);

/// <summary>The @word the caret is in: its span in the text and what is typed after the @.</summary>
public record ActiveToken(int Start, int End, string Partial);

/// <summary>
/// What the tokens can name: the team, you, the project's issue types, the issues a task can belong to, today.
/// <paramref name="Reserved"/>: handles that mean something else and stay text (Discord channels, base branches).
/// </summary>
/// <param name="Watcher">@claude is on (Settings → "Claude tasks"): it marks a task for your Jira watcher.</param>
public record NoteContext(IReadOnlyList<TeamMember> Team, TeamMember? Me, IReadOnlyList<string> Types, IReadOnlyList<JiraIssue> Parents, DateOnly Today,
    IReadOnlyCollection<string>? Reserved = null, bool Watcher = false);

/// <summary>
/// The New issue note's @tokens: @me or a name (assignee), @task @bug @story @epic (type), @3pt or @3 (difficulty,
/// rounded down to a tier), @today @tomorrow @mon…@sun @dec7 @3days (expected by), @INSTRUCT-123 (parent). A name
/// matches on the start of any of its words, so @so finds Souheir Jammal. Anything else stays text for the AI.
/// </summary>
public static partial class NoteTokens
{
    /// <summary>How many suggestions each kind shows at most.</summary>
    public const int PerKind = 5;

    private static readonly string[] Days = ["mon", "tue", "wed", "thu", "fri", "sat", "sun"];
    private static readonly Dictionary<string, DayOfWeek> Weekdays = new(StringComparer.Ordinal)
    {
        ["mon"] = DayOfWeek.Monday, ["monday"] = DayOfWeek.Monday, ["tue"] = DayOfWeek.Tuesday, ["tuesday"] = DayOfWeek.Tuesday,
        ["wed"] = DayOfWeek.Wednesday, ["wednesday"] = DayOfWeek.Wednesday, ["thu"] = DayOfWeek.Thursday, ["thursday"] = DayOfWeek.Thursday,
        ["fri"] = DayOfWeek.Friday, ["friday"] = DayOfWeek.Friday, ["sat"] = DayOfWeek.Saturday, ["saturday"] = DayOfWeek.Saturday,
        ["sun"] = DayOfWeek.Sunday, ["sunday"] = DayOfWeek.Sunday,
    };

    private static readonly string[] Months = ["jan", "feb", "mar", "apr", "may", "jun", "jul", "aug", "sep", "oct", "nov", "dec"];

    /// <summary>The @word around <paramref name="caret"/>, or null when the caret isn't in one.</summary>
    public static ActiveToken? At(string text, int caret)
    {
        caret = Math.Clamp(caret, 0, text.Length);
        var start = caret;
        while (start > 0 && !char.IsWhiteSpace(text[start - 1])) start--;
        if (start >= text.Length || text[start] != '@') return null;
        var end = caret;
        while (end < text.Length && !char.IsWhiteSpace(text[end])) end++;
        return new ActiveToken(start, end, text[(start + 1)..caret]);
    }

    /// <summary>
    /// The text without its recognised tokens (spaces tidied), and the tokens, in order; the last of a kind wins.
    /// An @person isn't a token here: it tags them, so it stays in the text (see <see cref="Tagged"/>).
    /// </summary>
    public static (string FreeText, IReadOnlyList<NoteToken> Tokens) Parse(string text, NoteContext ctx)
    {
        var tokens = new List<NoteToken>();
        var free = Handle().Replace(text, m =>
        {
            if (Resolve(m.Groups[1].Value.TrimEnd(',', ';', ':', '.'), ctx) is not { } t || t.Kind == TokenKind.Person) return m.Value;
            tokens.RemoveAll(x => x.Kind == t.Kind);
            tokens.Add(t);
            return "";
        });
        return (Spaces().Replace(free, " ").Trim(), tokens);
    }

    /// <summary>The people the text tags with @, once each, in order (@me included).</summary>
    public static IReadOnlyList<TeamMember> Tagged(string text, NoteContext ctx)
    {
        var people = new List<TeamMember>();
        foreach (Match m in Handle().Matches(text))
            if (Resolve(m.Groups[1].Value.TrimEnd(',', ';', ':', '.'), ctx) is { Kind: TokenKind.Person } t && people.All(p => p.AccountId != t.Value))
                people.Add(ctx.Team.FirstOrDefault(p => p.AccountId == t.Value) ?? (ctx.Me is { } me && me.AccountId == t.Value ? me : new TeamMember(t.Value, t.Label)));
        return people;
    }

    /// <summary>"ask @sara about it" becomes "ask Sara about it": each @tag reads as the person's first name (for a title).</summary>
    public static string Untagged(string text, NoteContext ctx) => Handle().Replace(text, m =>
    {
        var word = m.Groups[1].Value;
        var bare = word.TrimEnd(',', ';', ':', '.');
        if (Resolve(bare, ctx) is not { Kind: TokenKind.Person } t) return m.Value;
        var first = t.Label.Split([' ', '.', '_'], StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? bare;
        return char.ToUpperInvariant(first[0]) + first[1..] + word[bare.Length..];
    });

    /// <summary>The handle an @tag for <paramref name="person"/> uses ("sara", or "me" for you).</summary>
    public static string HandleOf(TeamMember person, NoteContext ctx) =>
        Handles.For(ctx.Team).FirstOrDefault(kv => kv.Value.AccountId == person.AccountId).Key
        ?? (ctx.Me?.AccountId == person.AccountId ? Handles.MeHandle : Handles.Normalize(person.DisplayName));

    /// <summary>The token a whole word (without @) stands for, or null when it names nothing (or more than one person).</summary>
    public static NoteToken? Resolve(string word, NoteContext ctx)
    {
        var w = word.Trim();
        if (w.Length == 0 || ctx.Reserved?.Contains(w, StringComparer.OrdinalIgnoreCase) == true) return null;
        var low = w.ToLowerInvariant();
        if (ctx.Watcher && low == WatcherTask.Handle) return WatcherToken;
        if (low == Handles.MeHandle && ctx.Me is { } me) return Person(me);
        if (ctx.Types.FirstOrDefault(t => Squash(t) == Squash(low)) is { } type) return Type(type);
        if (PointsWord().Match(low) is { Success: true } p) return PointsToken(TaskPlan.RoundDown(int.Parse(p.Groups[1].Value, CultureInfo.InvariantCulture)));
        if (DueDate(low, ctx.Today) is { } due) return DueToken(due, ctx.Today);
        if (IssueKey().IsMatch(w))
        {
            var key = w.ToUpperInvariant();
            return ParentToken(key, ctx.Parents.FirstOrDefault(i => i.Key.Equals(key, StringComparison.OrdinalIgnoreCase))?.Summary);
        }
        if (Handles.For(ctx.Team).TryGetValue(Handles.Normalize(w), out var exact)) return Person(exact);
        var people = People(low, ctx).ToList();
        return people.Count == 1 ? Person(people[0]) : null;
    }

    /// <summary>Suggestions for the partial word after @, by kind: people, types, difficulty, date, parent.</summary>
    public static IReadOnlyList<TokenSuggestion> Suggest(string partial, NoteContext ctx)
    {
        var p = partial.Trim().ToLowerInvariant();
        var result = new List<TokenSuggestion>();

        // @claude: a task for your Jira watcher (only when it's on in Settings).
        if (ctx.Watcher && p.Length > 0 && WatcherTask.Handle.StartsWith(p, StringComparison.Ordinal))
            result.Add(new TokenSuggestion(WatcherToken, WatcherTask.Handle, "task for your Jira watcher"));

        // People: you, then the team, on the start of any word of the name.
        var handles = Handles.For(ctx.Team).ToDictionary(kv => kv.Value.AccountId, kv => kv.Key);
        if (ctx.Me is { } me && (p.Length == 0 || Handles.MeHandle.StartsWith(p, StringComparison.Ordinal) || NameStarts(me.DisplayName, p)))
            result.Add(new TokenSuggestion(Person(me), Handles.MeHandle, "you"));
        foreach (var m in People(p, ctx).Where(m => m.AccountId != ctx.Me?.AccountId).Take(PerKind))
            result.Add(new TokenSuggestion(Person(m), handles.TryGetValue(m.AccountId, out var h) ? h : Handles.Normalize(m.DisplayName)));

        // Types.
        foreach (var t in ctx.Types.Where(t => Squash(t).StartsWith(Squash(p), StringComparison.Ordinal)).Take(PerKind))
            result.Add(new TokenSuggestion(Type(t), Squash(t)));

        // Difficulty and days: a number.
        if (Number().Match(p) is { Success: true } num)
        {
            var digits = num.Groups[1].Value;
            var rest = p[digits.Length..];
            if (rest.Length == 0 || "pt".StartsWith(rest, StringComparison.Ordinal) || rest == "pts")
                foreach (var tier in TaskPlan.Tiers.Where(t => t.ToString(CultureInfo.InvariantCulture).StartsWith(digits, StringComparison.Ordinal)).Take(PerKind))
                    result.Add(new TokenSuggestion(PointsToken(tier), $"{tier}pt"));
            if (rest.Length == 0 || "days".StartsWith(rest, StringComparison.Ordinal))
            {
                var n = int.Parse(digits, CultureInfo.InvariantCulture);
                if (n is > 0 and <= 365)
                    result.Add(new TokenSuggestion(DueToken(ctx.Today.AddDays(n), ctx.Today), n == 1 ? "1day" : $"{n}days", n == 1 ? "in 1 day" : $"in {n} days"));
            }
        }

        // Dates by name: today, tomorrow, a weekday, a month and day.
        if (p.Length > 0)
        {
            foreach (var word in new[] { "today", "tomorrow" }.Concat(Days))
                if (word.StartsWith(p, StringComparison.Ordinal) && DueDate(word, ctx.Today) is { } d)
                    result.Add(new TokenSuggestion(DueToken(d, ctx.Today), word));
            if (MonthDay().Match(p) is { Success: true } md && DueDate(p, ctx.Today) is { } exact)
                result.Add(new TokenSuggestion(DueToken(exact, ctx.Today), p));
        }

        // Parent: @par lists the epics and stories; a key or a word of a title finds one.
        var parents = ctx.Parents.OrderBy(i => ParentOrder(i.Type)).ThenByDescending(i => i.Updated);
        IEnumerable<JiraIssue> found =
            p.Length >= 2 && "parent".StartsWith(p, StringComparison.Ordinal) ? parents.Where(i => ParentOrder(i.Type) < 2)
            : p.Length >= 3 ? parents.Where(i => i.Key.StartsWith(p, StringComparison.OrdinalIgnoreCase)
                || (!IssueKey().IsMatch(p) && Regex.Split(i.Summary.ToLowerInvariant(), @"[^\p{L}\p{N}]+").Any(x => x.StartsWith(p, StringComparison.Ordinal))))
            : [];
        foreach (var i in found.Take(PerKind))
            result.Add(new TokenSuggestion(ParentToken(i.Key, i.Summary), i.Key, i.Type));
        return result;
    }

    /// <summary>A date the word names: today, tomorrow, the next weekday (after today), dec7 (next year if past), 3days.</summary>
    public static DateOnly? DueDate(string word, DateOnly today)
    {
        var w = word.ToLowerInvariant();
        if (w == "today") return today;
        if (w is "tomorrow" or "tmrw") return today.AddDays(1);
        if (DaysWord().Match(w) is { Success: true } n) return today.AddDays(int.Parse(n.Groups[1].Value, CultureInfo.InvariantCulture));
        if (Weekdays.TryGetValue(w, out var target))
        {
            var ahead = ((int)target - (int)today.DayOfWeek + 7) % 7;
            return today.AddDays(ahead == 0 ? 7 : ahead);
        }
        if (MonthDay().Match(w) is { Success: true } md)
        {
            var month = Array.FindIndex(Months, m => md.Groups[1].Value.StartsWith(m, StringComparison.Ordinal)) + 1;
            var dayOfMonth = int.Parse(md.Groups[2].Value, CultureInfo.InvariantCulture);
            if (month < 1 || dayOfMonth < 1 || dayOfMonth > DateTime.DaysInMonth(today.Year, month)) return null;
            var date = new DateOnly(today.Year, month, dayOfMonth);
            return date < today ? date.AddYears(1) : date;
        }
        return null;
    }

    private static IEnumerable<TeamMember> People(string p, NoteContext ctx) =>
        ctx.Team.Where(m => p.Length == 0 || NameStarts(m.DisplayName, p))
            .OrderBy(m => m.DisplayName, StringComparer.OrdinalIgnoreCase);

    /// <summary>A word of the name starts with <paramref name="p"/> ("so" → Souheir Jammal, "as" → said.asfour).</summary>
    private static bool NameStarts(string name, string p) =>
        Regex.Split(name, @"[\s._\-]+").Any(part => Handles.Normalize(part).StartsWith(Handles.Normalize(p), StringComparison.Ordinal));

    /// <summary>The @claude token: the task is for your Jira watcher.</summary>
    public static readonly NoteToken WatcherToken = new(TokenKind.Watcher, WatcherTask.Handle, "Claude");

    private static NoteToken Person(TeamMember m) => new(TokenKind.Person, m.AccountId, m.DisplayName);
    private static NoteToken Type(string t) => new(TokenKind.Type, t, t);
    private static NoteToken PointsToken(int tier) => new(TokenKind.Points, tier.ToString(CultureInfo.InvariantCulture), $"{tier} pt");
    private static NoteToken ParentToken(string key, string? summary) => new(TokenKind.Parent, key, summary is { Length: > 0 } ? $"{key} {summary}" : key);

    private static NoteToken DueToken(DateOnly d, DateOnly today) =>
        new(TokenKind.Due, d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), DueLabel(d, today));

    /// <summary>"Today", "Tomorrow", else "Mon, Dec 7".</summary>
    public static string DueLabel(DateOnly d, DateOnly today) =>
        d == today ? "Today" : d == today.AddDays(1) ? "Tomorrow" : d.ToString("ddd, MMM d", CultureInfo.InvariantCulture);

    private static int ParentOrder(string? type) => type?.ToLowerInvariant() switch { "epic" => 0, "story" => 1, _ => 2 };
    private static string Squash(string s) => s.Replace(" ", "").Replace("-", "").ToLowerInvariant();

    [GeneratedRegex(@"(?<!\S)@([^\s@]+)")]
    private static partial Regex Handle();

    [GeneratedRegex(@"\s{2,}")]
    private static partial Regex Spaces();

    [GeneratedRegex(@"^(\d{1,2})(?:pt|pts|p)?$")]
    private static partial Regex PointsWord();

    [GeneratedRegex(@"^(\d{1,3})(?:d|day|days)$")]
    private static partial Regex DaysWord();

    [GeneratedRegex(@"^(\d{1,3})")]
    private static partial Regex Number();

    [GeneratedRegex(@"^(jan|feb|mar|apr|may|jun|jul|aug|sep|oct|nov|dec)[a-z]*(\d{1,2})$")]
    private static partial Regex MonthDay();

    [GeneratedRegex(@"^[A-Za-z][A-Za-z0-9]+-\d+$")]
    private static partial Regex IssueKey();
}
