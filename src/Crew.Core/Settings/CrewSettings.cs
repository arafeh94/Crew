namespace Crew.Core.Settings;

/// <param name="Group">The member's group (e.g. "Backend"), set in Settings; null = no group.</param>
public record TeamMember(string AccountId, string DisplayName, string? Group = null);

/// <summary>What deleting a branch does with its copy on origin (<see cref="CrewSettings.GitDeleteRemote"/>).</summary>
public static class GitDelete
{
    public const string Ask = "ask", Delete = "delete", Keep = "keep";

    /// <summary>Settings → Git's choices, in order.</summary>
    public static readonly string[] All = [Ask, Delete, Keep];

    /// <summary>
    /// The delete dialog is skipped when a choice is saved and nothing would be lost; commits that are nowhere else
    /// always ask, whatever the setting.
    /// </summary>
    public static bool Asks(string setting, int lostCommits) => setting is not (Delete or Keep) || lostCommits > 0;
}

/// <summary>
/// How Crew hears about new Teams messages (<see cref="CrewSettings.TeamsChatDelivery"/>), Settings → Microsoft →
/// Teams chat → Delivery. Whichever it is, reading, sending and the rest work when the user asks.
/// </summary>
public static class ChatDelivery
{
    /// <summary>The Crew chat relay (the built-in one unless <see cref="CrewSettings.TeamsChatRelayUrl"/> names
    /// another): messages as they are sent. The default.</summary>
    public const string Relay = "relay";
    /// <summary>Crew asks Teams every minute on its own (Microsoft's rules for Teams discourage it).</summary>
    public const string Checking = "checking";
    /// <summary>Neither: chats are read when the user opens them.</summary>
    public const string Off = "off";

    /// <summary>Settings' choices, in order.</summary>
    public static readonly string[] All = [Relay, Checking, Off];

    /// <summary>
    /// The delivery chosen: <see cref="CrewSettings.TeamsChatDelivery"/> when set; else, for settings saved before it
    /// existed, Checking when <see cref="CrewSettings.TeamsChatChecks"/> was on, and the relay otherwise.
    /// </summary>
    public static string Of(CrewSettings s) =>
        All.FirstOrDefault(d => d == s.TeamsChatDelivery.Trim().ToLowerInvariant()) ?? (s.TeamsChatChecks ? Checking : Relay);

    /// <summary>The relay runs (once a Microsoft account is connected): Delivery is Relay. Off: no relay, no subscription.</summary>
    public static bool Relays(CrewSettings s) => Of(s) == Relay;

    /// <summary>The checker may run (while a chat view is on screen): Delivery is Checking. Off: no checks.</summary>
    public static bool Checks(CrewSettings s) => Of(s) == Checking;

    /// <summary>
    /// The chat relay's address: <paramref name="setting"/> (<see cref="CrewSettings.TeamsChatRelayUrl"/>, or Settings'
    /// box before Save) without a trailing slash, or <paramref name="builtIn"/> (Crew's own) when it is empty.
    /// </summary>
    public static string RelayUrl(string? setting, string builtIn) =>
        setting?.Trim().TrimEnd('/') is { Length: > 0 } url ? url : builtIn.Trim().TrimEnd('/');

    /// <summary>
    /// What Settings keeps for the address typed: empty for the built-in one (left empty, or typed out), so it follows
    /// when the built-in address moves; any other address as typed, without a trailing slash.
    /// </summary>
    public static string StoredRelayUrl(string typed, string builtIn)
    {
        var url = RelayUrl(typed, builtIn);
        return string.Equals(url, builtIn.Trim().TrimEnd('/'), StringComparison.OrdinalIgnoreCase) ? "" : url;
    }
}

/// <summary>Team groups, in the order they first appear in the team list.</summary>
public static class TeamGroups
{
    public static IReadOnlyList<string> Names(IEnumerable<TeamMember> team) =>
        team.Select(m => m.Group?.Trim()).OfType<string>().Where(g => g.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase).ToList();

    public static IReadOnlyList<TeamMember> Members(IEnumerable<TeamMember> team, string group) =>
        team.Where(m => string.Equals(m.Group?.Trim(), group.Trim(), StringComparison.OrdinalIgnoreCase)).ToList();
}

/// <summary>A Discord channel invite: "@handle" in a comment becomes "join the {Name}: {Url}".</summary>
/// <summary>A board status filter that combines several exact statuses under one name.</summary>
public record StatusFilter(string Name, List<string> Statuses);

/// <summary>A work branch Crew created for an issue: the project folder, the branch and what it started from.</summary>
public record IssueBranch(string Project, string Branch, string Base);

public record DiscordChannel(string Handle, string Name, string Url);

/// <summary>
/// An Inbox rule, like an email client's: a notification whose title or text contains these words, and each of
/// <paramref name="And"/> too, gets <paramref name="Action"/> and each of <paramref name="Also"/> done to it.
/// </summary>
public record InboxRule(string Contains, string Action = "focus", List<string>? And = null, List<string>? Also = null)
{
    /// <summary>Goes to the Inbox's Focused tab.</summary>
    public const string Focus = "focus";
    /// <summary>Goes to a tab of its own: "tab:" and the tab's name (<see cref="Favorites"/>, or one the lead names).</summary>
    public const string TabPrefix = "tab:";
    public const string Favorites = TabPrefix + "Favorites";
    /// <summary>Marked read as it arrives.</summary>
    public const string Read = "read";
    /// <summary>Flagged important on its Inbox card.</summary>
    public const string Important = "important";
    /// <summary>Its Windows notification plays no sound.</summary>
    public const string Quiet = "quiet";
    /// <summary>No Windows notification; still kept in the Inbox.</summary>
    public const string Ignore = "ignore";
    /// <summary>Neither shown nor kept.</summary>
    public const string Delete = "delete";
    /// <summary>The rules after this one are not applied to what it matches.</summary>
    public const string Stop = "stop";

    /// <summary>A condition that isn't words: the notification is about you (your task started, moved, assigned to you
    /// or unassigned, a reply to you, your reviews) or has your name in it.</summary>
    public const string AboutMe = "{about me}";
    /// <summary>A condition that isn't words: a change to the team's issues that isn't about you. Never Crew's own
    /// messages to you, and nothing while Crew doesn't know who you are, so a Delete rule can't empty the Inbox.</summary>
    public const string NotAboutMe = "{not about me}";

    /// <summary>The condition is one of the about-me ones, not words.</summary>
    public static bool IsAboutMe(string? condition) => condition is AboutMe or NotAboutMe;

    /// <summary>Before a condition's words: the notification must not contain them ("{not} bot").</summary>
    public const string NotPrefix = "{not}";

    /// <summary>The condition is words the notification must not contain.</summary>
    public static bool IsNot(string? condition) => condition is not null && condition.TrimStart().StartsWith(NotPrefix, StringComparison.OrdinalIgnoreCase);

    /// <summary>A condition's words, without <see cref="NotPrefix"/>.</summary>
    public static string WordsOf(string condition) => (IsNot(condition) ? condition.TrimStart()[NotPrefix.Length..] : condition).Trim();

    /// <summary>These words as a condition: to contain, or not to.</summary>
    public static string Condition(string words, bool not) => not ? $"{NotPrefix} {words.Trim()}" : words;

    /// <summary>
    /// A condition as it is stored, however it was written (the AI's answers come through here): the about-me ones in
    /// their own form, also when written as "{not} {about me}"; blank when it has no words.
    /// </summary>
    public static string Clean(string? condition)
    {
        var (words, not) = (WordsOf(condition ?? ""), IsNot(condition));
        if (words.Length == 0) return "";
        var about = words.Equals(AboutMe, StringComparison.OrdinalIgnoreCase);
        if (about || words.Equals(NotAboutMe, StringComparison.OrdinalIgnoreCase)) return about != not ? AboutMe : NotAboutMe;
        return Condition(words, not);
    }

    /// <summary>The rule's conditions as a sentence: "contains replied on and not bot", "is about me".</summary>
    public static string Sentence(IEnumerable<string> conditions) => string.Join(" and ", conditions.Select(Clean).Where(c => c.Length > 0)
        .Select((c, i) => IsAboutMe(c) ? (i == 0 ? "is " : "") + Describe(c)
            : (i == 0 ? IsNot(c) ? "does not contain " : "contains " : IsNot(c) ? "not " : "") + WordsOf(c)));

    /// <summary>How a condition reads in the rule's sentence: its words, or "about me" / "not about me".</summary>
    public static string Describe(string condition) => condition switch
    {
        AboutMe => "about me",
        NotAboutMe => "not about me",
        _ => WordsOf(condition),
    };

    /// <summary>Off: kept in the list but not applied (Settings → Notifications, the rule's switch). Old rules are on.</summary>
    public bool Enabled { get; init; } = true;

    /// <summary>Every condition, all of which must match: Contains, then each And.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public IReadOnlyList<string> Conditions => And is { Count: > 0 } more ? [Contains, .. more] : [Contains];

    /// <summary>Everything it does, in order: Action, then each Also.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public IReadOnlyList<string> Actions => Also is { Count: > 0 } more ? [Action, .. more] : [Action];

    /// <summary>
    /// A rule from its conditions and actions, blank or unknown ones left out (no action: goes to Focused); null when
    /// no condition has words (a "not" without any is blank too).
    /// </summary>
    public static InboxRule? Of(IEnumerable<string> conditions, IEnumerable<string>? actions = null)
    {
        var words = conditions.Select(Clean).Where(c => c.Length > 0).ToList();
        if (words.Count == 0) return null;
        var does = (actions ?? []).Select(Normal).OfType<string>().Distinct().ToList();
        if (does.Count == 0) does.Add(Focus);
        return new InboxRule(words[0], does[0], words.Count > 1 ? words.Skip(1).ToList() : null, does.Count > 1 ? does.Skip(1).ToList() : null);
    }

    /// <summary>
    /// An action as stored, or null when it isn't one: a tab named Focused is Focused; All and Mine are the Inbox's
    /// own tabs, not a rule's.
    /// </summary>
    public static string? Normal(string? action)
    {
        var a = (action ?? "").Trim();
        if (a.StartsWith(TabPrefix, StringComparison.OrdinalIgnoreCase))
        {
            var name = System.Text.RegularExpressions.Regex.Replace(a[TabPrefix.Length..].Trim(), @"\s+", " ");
            if (name.Length == 0 || name.Equals("All", StringComparison.OrdinalIgnoreCase) || name.Equals("Mine", StringComparison.OrdinalIgnoreCase)) return null;
            if (name.Equals("Focused", StringComparison.OrdinalIgnoreCase) || name.Equals("Focus", StringComparison.OrdinalIgnoreCase)) return Focus;
            return name.Equals("Favorites", StringComparison.OrdinalIgnoreCase) ? Favorites : TabPrefix + name;
        }
        a = a.ToLowerInvariant();
        return a is Focus or Read or Important or Quiet or Ignore or Delete or Stop ? a : null;
    }

    /// <summary>The tab a "goes to" action names (Focused for <see cref="Focus"/>), or null for any other action.</summary>
    public static string? TabOf(string action) =>
        action == Focus ? "Focused" : action.StartsWith(TabPrefix, StringComparison.Ordinal) ? action[TabPrefix.Length..] : null;
}

public class CrewSettings
{
    /// <summary>
    /// What the file holds that this build doesn't know (a newer build's setting): written back as it was. Without it,
    /// the first save of a build made before a setting existed erased it: pinned branches were lost that way.
    /// </summary>
    [System.Text.Json.Serialization.JsonExtensionData]
    public Dictionary<string, System.Text.Json.JsonElement>? Unknown { get; set; }

    public string JiraBaseUrl { get; set; } = "https://example.atlassian.net";

    /// <summary>
    /// Discord channels a comment can invite to with @handle. The first is the meet channel, which the header's
    /// Discord button opens. Direct channel links (discord.com/channels/server/channel), not invites, so people
    /// already on the server land in the channel instead of an invite page.
    /// </summary>
    public List<DiscordChannel> DiscordChannels { get; set; } =
    [
        new("discord", "Discord meet", "https://discord.com/channels/1345127220816904304/1345127220816904308"),
        new("lounge", "Discord lounge", "https://discord.com/channels/1345127220816904304/1345128556207804425"),
    ];
    public string JiraEmail { get; set; } = "";
    public List<string> ProjectKeys { get; set; } = ["PROJ"];
    public List<TeamMember> Team { get; set; } = [];
    public List<string> InProgressStatuses { get; set; } = ["In Progress"];
    public int PollSeconds { get; set; } = 60;
    public int StaleDays { get; set; } = 3;
    public bool AlertOnMyChanges { get; set; }
    public bool DailyBrief { get; set; } = true;
    public TimeOnly DailyBriefAt { get; set; } = new(9, 0);

    /// <summary>Pinned Relay provider. Null together with <see cref="AiModel"/> means the Auto route.</summary>
    public string? AiProvider { get; set; }
    public string? AiModel { get; set; }
    public bool AiFallbackToAuto { get; set; } = true;

    /// <summary>The issue page's Suggested actions card (the AI's next steps, under the description). Off hides it.</summary>
    public bool AiSuggestedActions { get; set; } = true;

    /// <summary>The Relay model that edits pictures (the image viewer's AI button). Null = not chosen yet.</summary>
    public Ai.ModelRef? ImageModel { get; set; }

    /// <summary>Older settings: the decision model as one model. Only its provider is read now (<see cref="DecisionProvider"/>).</summary>
    public Ai.ModelRef? DecisionModel { get; set; }

    /// <summary>
    /// The decision provider (Relay's kind=decision, e.g. jeff) that hears every broadcast signal; each decision rule
    /// says which of its models decides. Null = not chosen yet.
    /// </summary>
    public string? DecisionProvider { get; set; }

    /// <summary>The decision provider in effect: the chosen one, or the one an older decision model was on.</summary>
    public string? DecisionProviderInUse() => DecisionProvider ?? DecisionModel?.Provider;

    /// <summary>Decision rules: which signals the decision provider acts on, with which model, doing what (in order; first match).</summary>
    public List<Ai.DecisionRule> DecisionRules { get; set; } = [];

    /// <summary>An answer less sure than this (0 to 1) is logged but not acted on.</summary>
    public double DecisionMinConfidence { get; set; } = 0.6;

    /// <summary>The lead's plain words about the team and the work: every decision model's context is written from them.</summary>
    public string? DecisionContextText { get; set; }

    /// <summary>Those words as each model's context fields (model id → field → value), written by the AI per model.</summary>
    public Dictionary<string, Dictionary<string, string>> DecisionContexts { get; set; } = [];

    /// <summary>
    /// Models to try in order (any model, paid included). Empty = the single pinned model above, or Auto.
    /// A failing model is locked or disabled by ModelHealth and the next one is used.
    /// </summary>
    public List<Ai.ModelRef> AiChain { get; set; } = [];

    /// <summary>The order actually tried: the chain (or the pinned model / Auto), then Auto if fallback is on.</summary>
    public IReadOnlyList<Ai.ModelRef> EffectiveChain()
    {
        var list = AiChain.Count > 0 ? AiChain.ToList()
            : AiProvider is not null ? [new Ai.ModelRef(AiProvider, AiModel)]
            : [new Ai.ModelRef(null, null)];
        if (AiFallbackToAuto && !list.Any(m => m.IsAuto)) list.Add(new Ai.ModelRef(null, null));
        return list.DistinctBy(m => m.Id).ToList();
    }

    /// <summary>The Git tab's model (its chat, pull request text). Null = Relay's default (<see cref="EffectiveChain"/>).</summary>
    public Ai.ModelRef? GitModel { get; set; }

    /// <summary>The model Auto resolve runs in a terminal for a pull request's conflicts. Null = Relay's default.</summary>
    public Ai.ModelRef? ConflictModel { get; set; }

    /// <summary>The model that reviews code changes and answers in their threads. Null = Relay's default.</summary>
    public Ai.ModelRef? ReviewModel { get; set; }

    /// <summary>The model that writes the daily brief and scores the monthly report. Null = Relay's default.</summary>
    public Ai.ModelRef? ReportModel { get; set; }

    /// <summary>The model that corrects, improves and summarizes selected text (right-click). Null = Relay's default.</summary>
    public Ai.ModelRef? GrammarModel { get; set; }

    /// <summary>The model picked for <paramref name="job"/> in Settings → Models; null when it uses Relay's default.</summary>
    public Ai.ModelRef? JobModel(Ai.AiJob job) => job switch
    {
        Ai.AiJob.Git => GitModel,
        Ai.AiJob.Vision => ImageModel,
        Ai.AiJob.Conflict => ConflictModel,
        Ai.AiJob.Review => ReviewModel,
        Ai.AiJob.Report => ReportModel,
        Ai.AiJob.Grammar => GrammarModel,
        _ => null,
    } is { IsAuto: false } picked ? picked : null;

    public void SetJobModel(Ai.AiJob job, Ai.ModelRef? model)
    {
        model = model is { IsAuto: false } ? model : null;
        switch (job)
        {
            case Ai.AiJob.Git: GitModel = model; break;
            case Ai.AiJob.Vision: ImageModel = model; break;
            case Ai.AiJob.Conflict: ConflictModel = model; break;
            case Ai.AiJob.Review: ReviewModel = model; break;
            case Ai.AiJob.Report: ReportModel = model; break;
            case Ai.AiJob.Grammar: GrammarModel = model; break;
        }
    }

    /// <summary>
    /// The order tried for <paramref name="job"/>: its own model first when one is picked, then Relay's default
    /// (<see cref="EffectiveChain"/>) to fall back on; with none picked, Relay's default alone.
    /// </summary>
    public IReadOnlyList<Ai.ModelRef> ChainFor(Ai.AiJob job)
    {
        var chain = EffectiveChain();
        return JobModel(job) is { } picked ? [picked, .. chain.Where(m => m.Id != picked.Id)] : chain;
    }
    public List<string> LocalProviders { get; set; } = ["claude-ollama-laptop"];
    public bool StartWithWindows { get; set; } = true;

    /// <summary>The Git button and tab (branches, pull, stash, cherry-pick, AI help): on unless turned off in Settings → Git.</summary>
    public bool GitUi { get; set; } = true;

    /// <summary>Ask Claude in the Git tab only reads. Off: Auto, for the models that have it (<see cref="Git.GitAssist.ModeFor"/>).</summary>
    public bool GitAskReadOnly { get; set; }

    /// <summary>How many days of AI calls the AI log keeps on this PC.</summary>
    public int AiLogDays { get; set; } = Ai.AiLog.DefaultKeepDays;

    /// <summary>How many agents Ask Claude may have at once for parts of its work; 0: it works alone.</summary>
    public int GitAskAgents { get; set; } = 3;

    /// <summary>Ask Claude gives its agents a part of every question; else only for big work, or when they're asked for.</summary>
    public bool GitAskAgentsAlways { get; set; }

    /// <summary>Those agents: their names, roles and models (<see cref="Git.AgentTeam"/>). More than work now are kept for when they do.</summary>
    public List<Git.AgentMember> GitAskTeam { get; set; } = [];

    /// <summary>The roles the user defined, beside the well-known ones (<see cref="Git.AgentTeam.WellKnown"/>).</summary>
    public List<Git.AgentRole> AgentRoles { get; set; } = [];

    /// <summary>
    /// Deleting a branch in the Git tab: "ask" (a dialog each time), "delete" (its copy on origin goes too) or "keep"
    /// (only this PC's). The dialog's Don't ask again sets it; Settings → Git changes it.
    /// </summary>
    public string GitDeleteRemote { get; set; } = GitDelete.Ask;

    /// <summary>The dialog's "Also delete it on origin" box as it was last left: it opens that way next time.</summary>
    public bool GitDeleteRemoteLast { get; set; }

    /// <summary>The Git tab's pinned branches: repo folder (<see cref="Git.BranchPins.Key"/>) → branch names, in pin order.</summary>
    public Dictionary<string, List<string>> PinnedBranches { get; set; } = [];

    /// <summary>Auto resolve (a pull request's conflicts menu) skips its "what it does" step: "Don't show this again" was ticked.</summary>
    public bool AutoResolveIntroHidden { get; set; }
    public string? MyAccountId { get; set; }

    /// <summary>Your Jira name, for "@me".</summary>
    public string? MyDisplayName { get; set; }

    /// <summary>You as a mentionable person ("@me"), once Crew knows your account.</summary>
    /// <summary>Your name as notifications write it (the Inbox's Mine tab and the about-me rules), or null when unknown.</summary>
    public string? MyName() => Me()?.DisplayName ?? MyDisplayName;

    public TeamMember? Me() => MyAccountId is { } id
        ? Team.FirstOrDefault(m => m.AccountId == id) ?? new TeamMember(id, MyDisplayName ?? "You")
        : null;

    /// <summary>Local HTTP API on 127.0.0.1 for other programs on this PC.</summary>
    public bool ApiEnabled { get; set; } = true;
    public int ApiPort { get; set; } = 4792;

    /// <summary>
    /// Colour theme: Glance (the default), System (Glance when Windows is dark, else Light), Slate, Midnight, Graphite,
    /// Light or Paper.
    /// </summary>
    public string Theme { get; set; } = "Glance";

    /// <summary>Glance tile (widget mode) opacity in percent, 20–100.</summary>
    public int WidgetOpacity { get; set; } = 40;

    /// <summary>Glance tile corner: BottomRight, BottomLeft, TopRight, TopLeft, or Custom (dragged to WidgetX/WidgetY).</summary>
    public string WidgetCorner { get; set; } = "BottomRight";
    public int? WidgetX { get; set; }
    public int? WidgetY { get; set; }

    /// <summary>Board view "Assigned to me": only the open issues assigned to the signed-in user.</summary>
    public bool BoardMineOnly { get; set; }

    /// <summary>Board view "Unassigned": the project's issues with no assignee. Ignored while <see cref="BoardMineOnly"/>.</summary>
    public bool BoardUnassigned { get; set; }

    /// <summary>Board view for one team member (account id). Null = everyone. Ignored while <see cref="BoardMineOnly"/>.</summary>
    public string? BoardMember { get; set; }

    /// <summary>Board view for one group of the team. Ignored while <see cref="BoardMineOnly"/> or <see cref="BoardMember"/> is set.</summary>
    public string? BoardGroup { get; set; }

    /// <summary>
    /// The team group Auto assign picks from (Settings → Models, under Jeff). Null = the whole team. Either way Jeff
    /// gets its 12 most recently active people.
    /// </summary>
    public string? AutoAssignGroup { get; set; }

    /// <summary>Board status filter (Board.BoardFilter keys). Null = the default for the view.</summary>
    public string? BoardStatus { get; set; }

    /// <summary>Board issue-type filter (type name). Null = all types.</summary>
    public string? BoardType { get; set; }

    /// <summary>Board sort order (Board.BoardSort tags). Null = last update, newest first.</summary>
    public string? BoardSort { get; set; }

    /// <summary>Board grouping (Board.BoardGrouping tags). Null = <see cref="BoardGroupByDefault"/>.</summary>
    public string? BoardGroupBy { get; set; }

    /// <summary>
    /// The grouping the board started with before it had views: the In Progress view takes it over when it's made. Null = by user.
    /// </summary>
    public string? BoardGroupByDefault { get; set; }

    /// <summary>
    /// The board shows several of one kind (a view can; the board's own pickers pick one): the types, the exact statuses,
    /// the people and groups (as in <see cref="Board.HomeView.People"/>). Empty: the single field above says it.
    /// </summary>
    public List<string> BoardTypes { get; set; } = [];
    public List<string> BoardStatuses { get; set; } = [];
    public List<string> BoardPeople { get; set; } = [];

    /// <summary>The board's other filters (priority, due date, epic, last update), from the view it shows.</summary>
    public Board.ViewFilters BoardFilters { get; set; } = new();

    /// <summary>The view last picked on the board (its id); it counts while the board's filters are still its own.</summary>
    public string? BoardView { get; set; }

    /// <summary>Home's views, in order (Settings → Jira → Views); Crew's own two are added when missing.</summary>
    public List<Board.HomeView> HomeViews { get; set; } = [];

    /// <summary>How the main page shows the team: "list" (one card per person, stacked) or "grid" (cards in columns).</summary>
    public string BoardLayout { get; set; } = "list";

    /// <summary>Named groups of statuses the board's status filter also offers ("Review & QA": In Review, QA).</summary>
    public List<StatusFilter> CustomStatusFilters { get; set; } = [];

    /// <summary>
    /// The full prompt for the monthly reports (Reports tab), written by the lead with placeholders ({month}, {member},
    /// {tasks}, {anchors}, {hours}) that Crew fills. Crew holds no prompt of its own: empty means no reports.
    /// </summary>
    public string ReportPrompt { get; set; } = "";

    /// <summary>Scores the lead set in reports: shown to the AI as the scale for later months (latest 40 used).</summary>
    public List<Reports.ScoreAnchor> ReportAnchors { get; set; } = [];

    /// <summary>
    /// Folders where this user's project code lives. "Open with Claude" starts Claude Code in one of them, and the
    /// ones that are git repos are read for branches and commits that name an issue key, so the AI sees what is merged.
    /// </summary>
    public List<string> ProjectPaths { get; set; } = [];

    /// <summary>The Git tab's repository shortcuts (the squares under the repository block): four paths, "" for an empty one.</summary>
    public List<string> GitShortcuts { get; set; } = [];

    /// <summary>Repositories opened as one project in the Git tab (<see cref="Git.LinkedProjects"/>).</summary>
    public List<Git.LinkedProject> LinkedProjects { get; set; } = [];

    /// <summary>Colours chosen for projects, by folder name (#RRGGBB). Projects not listed get a fixed colour of their own.</summary>
    public Dictionary<string, string> ProjectColors { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    // Teams time clock (Shifts) through Microsoft Graph: Crew's app registration in the company's Entra (tenant and
    // client ids, not secrets: there is no client secret), the account that signed in, and the team whose schedule
    // the clock uses. The sign-in itself stays with Windows (WAM), never in these settings.
    public string TeamsTenantId { get; set; } = "";
    public string TeamsClientId { get; set; } = "";
    public string TeamsAccount { get; set; } = "";
    public string TeamsTeamId { get; set; } = "";

    /// <summary>Where Clock in says you are (Office or Remote): its note on the time card. The last one picked.</summary>
    public string TeamsClockPlace { get; set; } = "Office";
    public string TeamsTeamName { get; set; } = "";

    /// <summary>
    /// Teams chats, Settings → Microsoft → Teams chat → Delivery: <see cref="ChatDelivery.Relay"/> (the default),
    /// <see cref="ChatDelivery.Checking"/> or <see cref="ChatDelivery.Off"/>. Empty: chosen before this setting existed,
    /// read through <see cref="ChatDelivery.Of"/> (<see cref="TeamsChatChecks"/> on: Checking; else the relay).
    /// </summary>
    public string TeamsChatDelivery { get; set; } = "";

    /// <summary>
    /// The Microsoft account that let Crew use its Teams chats (Microsoft's one-time consent, or a silent sign-in that
    /// found it given). Setup's required Chat step is done while it's <see cref="TeamsAccount"/> (<see cref="Onboarding.ChatAllowed"/>).
    /// </summary>
    public string TeamsChatAllowedFor { get; set; } = "";
    /// <summary>
    /// Teams chats, Delivery: Checking, as settings saved before <see cref="TeamsChatDelivery"/> said it (still written,
    /// in step with it, for an older Crew). Checking: Crew checks for new messages on its own (the chat list every
    /// <see cref="TeamsChatListSeconds"/>, the open chat every <see cref="TeamsChatOpenSeconds"/>) once the chat view
    /// starts the checker. Microsoft's rules for Teams allow checking for changes about once a day, and ask for change
    /// notifications instead (the relay). Reading, sending and the rest work whatever the delivery, when the user asks.
    /// </summary>
    public bool TeamsChatChecks { get; set; }
    /// <summary>
    /// Teams chats, Delivery: Relay. The address of a Crew chat relay (server/ChatRelay, https://…): Graph's change
    /// notifications for the user's chats go there and come to Crew over a WebSocket, so messages arrive as they are
    /// sent. Empty: Crew's built-in relay (TeamsClock.DefaultChatRelayUrl). It starts with Crew.
    /// </summary>
    public string TeamsChatRelayUrl { get; set; } = "";
    /// <summary>The team's key-value store (Settings → Jira → Team store): its address. Empty: the one the team shares
    /// through Jira, else Crew's built-in one (TeamsClock.DefaultKvUrl).</summary>
    public string KvUrl { get; set; } = "";
    /// <summary>The scope Crew signs in to the chat relay with. Empty: api://&lt;Crew's client id&gt;/ChatRelay.Listen.</summary>
    public string TeamsChatRelayScope { get; set; } = "";
    /// <summary>Seconds between two reads of the chat list while the checker runs (10 at least).</summary>
    public int TeamsChatListSeconds { get; set; } = 60;
    /// <summary>Seconds between two checks of the open chat while the checker runs (2 at least).</summary>
    public int TeamsChatOpenSeconds { get; set; } = 15;
    /// <summary>
    /// A new chat message while Crew isn't the window in front shows a Windows notification (reply and open from it);
    /// off, only Crew's own toast while its window is on screen.
    /// </summary>
    public bool TeamsChatNotify { get; set; } = true;

    /// <summary>
    /// The title bar's Teams calendar (Settings → Microsoft → Calendar). On: its button shows (Connect the first time);
    /// off: no button and no reads.
    /// </summary>
    public bool CalendarOn { get; set; } = true;
    /// <summary>The user connected the calendar (allowed Calendars.Read once): only then Crew reads it on its own.</summary>
    public bool CalendarConnected { get; set; }
    /// <summary>Minutes before a meeting its reminder shows (with Join when it's online): 0 (Off), 1, 5 or 10.</summary>
    public int CalendarRemindMinutes { get; set; } = 5;

    /// <summary>First-run steps the user finished or skipped (Onboarding): not asked again.</summary>
    public List<string> OnboardedSteps { get; set; } = [];
    /// <summary>Setup opened on its own once (first run): from then on only Settings → Run setup opens it.</summary>
    public bool OnboardingShown { get; set; }
    /// <summary>The Crew version that last opened setup on its own: a new version opens it again with every step.</summary>
    public string OnboardedVersion { get; set; } = "";
    /// <summary>False on a PC whose owner installs new builds all the time: updates don't open setup there.</summary>
    public bool SetupAfterUpdates { get; set; } = true;
    /// <summary>The team's presence: false = the strip under the title (maximized), true = only the top-bar chip.</summary>
    public bool TeamsStripMinimized { get; set; }
    /// <summary>The attendance bell: a notification when a teammate clocks in, takes a break or clocks out.</summary>
    public bool TeamClockAlerts { get; set; }
    /// <summary>The Inbox shows only your notifications (Mine) instead of All.</summary>
    public bool InboxMineOnly { get; set; }
    /// <summary>The Inbox's tab: "all", "mine" or "focused". Empty: from InboxMineOnly (saved before Focused existed).</summary>
    public string InboxView { get; set; } = "";
    /// <summary>Inbox rules, like an email client's (Settings → Notifications): what they match goes to the Inbox's Focused tab.</summary>
    public List<InboxRule> InboxRules { get; set; } = [];

    /// <summary>Crew's default rules were added (<see cref="AddDefaultRules"/>): never again, so one you delete stays deleted.</summary>
    public bool DefaultRulesAdded { get; set; }

    /// <summary>
    /// The default rule, once: a change that isn't about you shows no Windows notification (it's still in the Inbox).
    /// An ordinary rule, switched off or deleted in Settings → Notifications. Last in the list, so a rule of yours with
    /// Stop here makes an exception; not added when a rule already silences those (even one switched off).
    /// </summary>
    public void AddDefaultRules()
    {
        if (DefaultRulesAdded) return;
        DefaultRulesAdded = true;
        if (!InboxRules.Any(r => r.Conditions is [InboxRule.NotAboutMe] && r.Actions.Any(a => a is InboxRule.Ignore or InboxRule.Delete)))
            InboxRules.Add(new InboxRule(InboxRule.NotAboutMe, InboxRule.Ignore));
    }

    /// <summary>Saved commands per project, run from the home page's Run button and, marked Merge, offered on the merge button (Settings → Projects → Commands).</summary>
    public List<ProjectCommand> ProjectCommands { get; set; } = [];

    /// <summary>
    /// The terminals the tab bar's ⌄ lists (Settings → Terminals); + opens the <see cref="TerminalProfile.Default"/> one.
    /// Empty: Crew's own (PowerShell, Command Prompt).
    /// </summary>
    public List<TerminalProfile> TerminalProfiles { get; set; } = [];

    /// <summary>The coding agent "Open with Claude" starts: claude, opencode or codex. It decides the arguments Crew passes.</summary>
    public string AgentProvider { get; set; } = "claude";

    /// <summary>
    /// What to type to start the agent, when not just the provider's command: a program, a PowerShell profile
    /// command or a launcher with its arguments (e.g. "claude-work", "ori claude"). Empty: the provider's command.
    /// </summary>
    public string AgentRunner { get; set; } = "";

    /// <summary>The Relay agent that builds widgets: "provider/model", a route name, or null for Relay's default route.</summary>
    public string? WidgetBuilder { get; set; }

    /// <summary>
    /// The team's base branches, in order: new work branches start from one ("Create branch"), and work counts as
    /// merged once it reaches one (the Git card). "main" until the lead sets their own (e.g. app, uat, dev).
    /// </summary>
    public List<string> BaseBranches { get; set; } = ["main"];

    /// <summary>
    /// @claude in the New issue note: a task for your own Jira watcher, assigned to you, titled "@claude …", with the
    /// projects and branches the AI picks (see <see cref="Issues.WatcherTask"/>). Off: @claude means nothing.
    /// </summary>
    public bool ClaudeTasks { get; set; }

    /// <summary>After Crew creates a branch and switches to it, open the project in <see cref="OpenAfterBranchApp"/>.</summary>
    public bool OpenAfterBranch { get; set; }

    /// <summary>The editor for <see cref="OpenAfterBranch"/>: an <see cref="Editor"/> id (VS Code by default).</summary>
    public string OpenAfterBranchApp { get; set; } = Editors.Default;

    /// <summary>Work branches created from Crew, by issue key: where Claude opens and which branch it works on.</summary>
    /// <summary>The merge button's method (merge, squash, rebase): the last one picked from its arrow.</summary>
    public string MergeMethod { get; set; } = "merge";

    /// <summary>Tabs pinned in the strip (before Crew), in order: "issue:KEY", "diff:KEY", "inbox", "reports", "notifications", "discord:URL". Reopened at start.</summary>
    public List<string> PinnedTabs { get; set; } = [];

    /// <summary>The sidebar with the pinned tabs is hidden (its toggle, before the tabs, shows it again).</summary>
    public bool SidebarHidden { get; set; }

    /// <summary>
    /// The installed widgets the sidebar shows (pinned), by id, in its order; the others open from the widget launcher
    /// only. Null until the first pin, unpin or move: until then every installed widget is pinned
    /// (<see cref="Widgets.WidgetPins"/>).
    /// </summary>
    public List<string>? PinnedWidgets { get; set; }

    /// <summary>
    /// The widget launcher as the owner arranged it (dragged, in folders): <see cref="Widgets.LauncherLayout"/>. Empty
    /// until the first drag: every widget by name.
    /// </summary>
    public List<Widgets.LauncherEntry> LauncherLayout { get; set; } = [];

    /// <summary>The widget launcher's Auto group: widgets kept in a folder per kind (games, reports…).</summary>
    public bool LauncherAutoGroup { get; set; }

    /// <summary>Issues pinned on the Home board (right-click a row → Pin), in pin order: shown at the top whatever the filters.</summary>
    public List<string> PinnedIssues { get; set; } = [];

    /// <summary>The Home board's sections folded to their header ("pinned", "watching"): a click on the header folds or opens one.</summary>
    public List<string> FoldedSections { get; set; } = [];

    /// <summary>
    /// The tabs open when Crew last ran, besides the pinned ones, in order: the tab area's (OpenTabs), the bottom
    /// panel's (DockedTabs), and the one selected. Ids as in PinnedTabs, plus "compare:…", "prdiff:…", "pull_requests"
    /// and "widget:ID". Reopened at start. Terminals aren't kept: their programs end with Crew.
    /// </summary>
    public List<string> OpenTabs { get; set; } = [];
    public List<string> DockedTabs { get; set; } = [];
    public string? SelectedTab { get; set; }

    /// <summary>The bottom panel's height (tabs moved under the page), as last dragged.</summary>
    public double BottomPanelHeight { get; set; } = 300;

    /// <summary>Pull Requests page: the user's saved filters, shown under the built-in views.</summary>
    public List<Crew.Core.Git.SavedView> PrSavedFilters { get; set; } = [];

    private Dictionary<string, DateTimeOffset> _prSeen = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>When each PR ("repo#n") was last opened: newer updates show the unread dot.</summary>
    public Dictionary<string, DateTimeOffset> PrSeen
    {
        get => _prSeen;
        set => _prSeen = new(value ?? [], StringComparer.OrdinalIgnoreCase);
    }

    private HashSet<string> _prHidden = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Pull requests ("repo#n") hidden on this PC: only the Hidden view lists them. Never sent anywhere.</summary>
    public HashSet<string> PrHidden
    {
        get => _prHidden;
        set => _prHidden = new(value ?? [], StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>Pull Requests page: the repos to list; empty = every project's repo.</summary>
    public List<string> PrRepoScope { get; set; } = [];

    /// <summary>The Pull Requests page's current view name and filter.</summary>
    public string? PrView { get; set; }
    public Crew.Core.Git.PrFilter? PrFilter { get; set; }

    /// <summary>Target branches shown red / amber on the Pull Requests page; null = main, master / staging, uat.</summary>
    public List<string>? CriticalBranches { get; set; }
    public List<string>? WarningBranches { get; set; }

    public Dictionary<string, IssueBranch> IssueBranches { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Each project's status menu: this user's order and "Back to" per status, and the workflow copy (<see cref="StatusMenus"/>).</summary>
    public Dictionary<string, ProjectStatusMenu> StatusMenus { get; set; } = [];

    /// <summary>This user's icon per status name (<see cref="StatusMenus.MyStatusIcon"/>); a status not here is automatic.</summary>
    public Dictionary<string, string> StatusIconPicks { get; set; } = [];

    /// <summary>This user's status menu section per status name (<see cref="StatusMenus.MyStatusSection"/>).</summary>
    public Dictionary<string, string> StatusSections { get; set; } = [];

    /// <summary>Old separate git repo list, read from older settings files and merged into <see cref="ProjectPaths"/> on load.</summary>
    [System.Text.Json.Serialization.JsonPropertyName("gitRepos")]
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public List<string>? LegacyGitRepos { get; set; }

    /// <summary>The project folders that are git repos.</summary>
    public List<string> GitRepos() => ProjectPaths
        .Where(p => !string.IsNullOrWhiteSpace(p))
        .Where(p => { try { return System.IO.Directory.Exists(System.IO.Path.Combine(p, ".git")) || System.IO.File.Exists(System.IO.Path.Combine(p, ".git")); } catch (Exception) { return false; } })
        .ToList();

    /// <summary>Moves the old git repo list into the project folders.</summary>
    public void MigrateGitRepos()
    {
        if (LegacyGitRepos is null) return;
        foreach (var r in LegacyGitRepos.Where(r => !string.IsNullOrWhiteSpace(r)))
            if (!ProjectPaths.Contains(r, StringComparer.OrdinalIgnoreCase)) ProjectPaths.Add(r);
        LegacyGitRepos = null;
    }

    public int EffectivePollSeconds => Math.Max(30, PollSeconds);

    public string IssueUrl(string key) => $"{JiraBaseUrl.TrimEnd('/')}/browse/{key}";
}

/// <summary>A terminal the tab bar offers: a name, the command line it runs, where, and whether + opens it.</summary>
public class TerminalProfile
{
    public string Name { get; set; } = "";
    /// <summary>A program and its arguments (e.g. "pwsh -NoLogo", "wsl", "claude"); "{…}" inputs are asked first.</summary>
    public string Command { get; set; } = "";
    /// <summary>The folder it starts in; empty: the user's folder.</summary>
    public string Folder { get; set; } = "";
    public bool Default { get; set; }
    /// <summary>Starts with Crew's tools for agents: "--mcp-config &lt;Crew's file&gt;" after the command (Claude Code and its launchers).</summary>
    public bool CrewTools { get; set; }
}

/// <summary>
/// A saved command for a project. <see cref="Program"/> is an agent (claude, opencode, codex: the command is its
/// first message) or a shell (terminal, powershell: the command runs in the project folder).
/// </summary>
public class ProjectCommand : ISettingsItem, System.Text.Json.Serialization.IJsonOnDeserializing, System.Text.Json.Serialization.IJsonOnDeserialized
{
    /// <summary>Project for a command that runs in whichever project is at hand ("Any project").</summary>
    public const string CurrentProject = "*";

    /// <summary>
    /// The command's own id, the same however it's edited: the Settings page's save merges the list by it
    /// (<see cref="SettingsEdit"/>), so a ▶ set elsewhere meanwhile stays. A new command gets a new GUID; one from a
    /// settings file older than ids gets one from what it holds, the same at every load until it's saved.
    /// </summary>
    public string Id { get; set; } = NewId();

    public static string NewId() => Guid.NewGuid().ToString("N");

    // Read from JSON: the id it has there, else one from its contents (not the new GUID the constructor gave it).
    void System.Text.Json.Serialization.IJsonOnDeserializing.OnDeserializing() => Id = "";

    void System.Text.Json.Serialization.IJsonOnDeserialized.OnDeserialized()
    {
        if (string.IsNullOrWhiteSpace(Id))
            Id = IdFrom(string.Join('\n', "command", Program, Project, Title, Command, Merge ? "merge" : "", Run ? "run" : ""));
    }

    /// <summary>
    /// Every command its own id, in a list read from a file: one sharing another's (two alike in an older file, or a
    /// copy made by hand) gets a new one from its place, the same at every load.
    /// </summary>
    public static void UniqueIds(List<ProjectCommand> commands)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        for (var i = 0; i < commands.Count; i++)
            if (commands[i] is { } c)
                while (!seen.Add(c.Id)) c.Id = IdFrom(c.Id + "#" + i);
    }

    private static string IdFrom(string text) =>
        new Guid(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(text)).AsSpan(0, 16)).ToString("N");

    public string Program { get; set; } = "terminal";
    /// <summary>The project folder, or <see cref="CurrentProject"/>.</summary>
    public string Project { get; set; } = "";
    public string Title { get; set; } = "";
    public string Command { get; set; } = "";
    /// <summary>Also offered on the merge button for this project's pull requests (Git.MergeMethods).</summary>
    public bool Merge { get; set; }
    /// <summary>The project's Run: the ▶ in the Git tab's Files runs it, in a terminal in the bottom panel.</summary>
    public bool Run { get; set; }

    /// <summary>
    /// The command ▶ runs in <paramref name="project"/>: the one marked Run for that project, else one marked Run for
    /// any project; null when none is.
    /// </summary>
    public static ProjectCommand? RunFor(IEnumerable<ProjectCommand> commands, string project)
    {
        static string Norm(string path) => path.Trim().TrimEnd('\\', '/').Replace('/', '\\');
        var marked = commands.Where(c => c.Run && c.Runnable).ToList();
        return marked.FirstOrDefault(c => !c.ForCurrentProject && string.Equals(Norm(c.Project), Norm(project), StringComparison.OrdinalIgnoreCase))
            ?? marked.FirstOrDefault(c => c.ForCurrentProject);
    }

    [System.Text.Json.Serialization.JsonIgnore]
    public bool ForCurrentProject => Project == CurrentProject;

    /// <summary>The programs that run the command text in a shell; every other program is an agent (claude, opencode…).</summary>
    public static readonly IReadOnlyList<string> Shells = ["terminal", "powershell"];

    [System.Text.Json.Serialization.JsonIgnore]
    public bool IsAgent => !Shells.Contains(Program);

    /// <summary>
    /// Kept, listed and run: it has command text, or it's an agent with a title and no text ("Open with Claude":
    /// the agent starts in the project with no first message). A shell needs its command.
    /// </summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public bool Runnable => !string.IsNullOrWhiteSpace(Command) || (IsAgent && !string.IsNullOrWhiteSpace(Title));

    /// <summary>This command run in <paramref name="folder"/>, with <paramref name="command"/> as its text when given.</summary>
    public ProjectCommand In(string folder, string? command = null) =>
        new() { Id = Id, Program = Program, Project = folder, Title = Title, Command = command ?? Command, Merge = Merge, Run = Run };
}
