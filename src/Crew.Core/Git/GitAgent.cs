using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Crew.Core.Ai;

namespace Crew.Core.Git;

/// <summary>
/// A change Ask Claude makes: the branch it works on meanwhile, the branch it starts from and commits to, its steps and
/// the commit's message.
/// </summary>
public sealed record GitPlan(string Branch, string From, IReadOnlyList<string> Steps, string Message);

/// <summary>A command Ask Claude offers to run in the developer's own folder: Crew runs it in a terminal on a click.</summary>
/// <param name="Repo">In a linked project: the name of the repository it runs in.</param>
public sealed record GitCommand(string Title, string Command, string? Repo = null);

/// <summary>How an agent's run ended: what it said, and "passed", "failed" or "not run" for its tests (null: it didn't say).</summary>
public sealed record GitReport(string Text, string? Tests);

/// <summary>
/// What Ask Claude answered: its words, a plan when the question asked for a change, the agents it starts for parts of
/// the work that can run beside it, and the follow-ups it offers.
/// </summary>
public sealed record GitAnswer(string Text, GitPlan? Plan, IReadOnlyList<GitAgentTask>? Agents = null, IReadOnlyList<string>? Next = null,
    IReadOnlyList<CodeRef>? Open = null, IReadOnlyList<GitCommand>? Run = null)
{
    /// <summary>How long it took and the tokens it used ("14 s · 3.2k in · 640 out"), when Relay said (spec 8).</summary>
    public string? Usage { get; init; }

    /// <summary>Another model answered than the one asked (it hit its limit or failed): one line saying so.</summary>
    public string? Fallback { get; init; }

    /// <summary>What it calls the conversation (a first question's answer), to name the thread.</summary>
    public string? Title { get; init; }

    /// <summary>The session it was answered in, for the next question to carry on; null when Relay named none.</summary>
    public GitSession? Session { get; init; }
}

/// <summary>
/// The model's session behind a thread's last answer. The next question carries it on, so Claude still knows what it read
/// and found out, instead of starting over from the last few turns cut short.
/// </summary>
/// <param name="Provider">The provider, model and mode it was asked with: another one can't carry it on.</param>
/// <param name="Context">How full it was, in tokens.</param>
/// <param name="Skills">The skills it was given in full.</param>
/// <param name="Turns">How many turns the thread had with that answer: the ones after it are new to the session.</param>
public sealed record GitSession(string Id, string Provider, string? Model, string Mode, DateTimeOffset At, long Context,
    IReadOnlyList<string>? Skills = null, int Turns = 0)
{
    /// <summary>How long the prompt cache keeps a session: after it, all of it would be paid for in full again.</summary>
    public static readonly TimeSpan Keep = TimeSpan.FromMinutes(55);
    /// <summary>Past this many tokens every step of an answer resends too much: a new session starts from the last turns.</summary>
    public const long MaxContext = 100_000;

    public bool Carries(ModelRef m, string mode, DateTimeOffset now) => !m.IsAuto && Id.Length > 0
        && string.Equals(Provider, m.Provider, StringComparison.OrdinalIgnoreCase) && string.Equals(Model, m.Model, StringComparison.OrdinalIgnoreCase)
        && Mode == mode && now - At < Keep && Context is > 0 and < MaxContext;
}

/// <summary>What Ask Claude is told while a question runs, beside its text and steps (from background threads).</summary>
/// <param name="HasAgents">Whether a provider can have agents (<see cref="RelayAgents.HasAgents"/>).</param>
/// <param name="Happened">What the model says before it goes on, and news of its agents.</param>
/// <param name="Began">The session it runs in, as soon as it's known.</param>
public sealed record GitAskLive(Func<string?, bool> HasAgents, Action<RelayEvent>? Happened = null, Action<GitSession>? Began = null)
{
    /// <summary>Whether a provider's model can lead named agents (<see cref="RelayAgents.LeadsTeam"/>).</summary>
    public Func<string?, bool> Leads { get; init; } = _ => false;
    /// <summary>The thread it's asked in: the named agents remember its earlier questions.</summary>
    public string? Thread { get; init; }
    /// <summary>The ask goes on without Crew (<see cref="AskRequest.Lasts"/>): what to pick it up with, as soon as it's known.</summary>
    public Action<GitJob>? Lasts { get; init; }
    /// <summary>Asks nothing: this one, asked before Crew closed, is picked up again.</summary>
    public GitJob? Follow { get; init; }
}

/// <summary>A question Relay goes on with when Crew closes.</summary>
/// <param name="Id">Relay's id for it (<see cref="RelayEvent.Job"/>).</param>
public sealed record GitJob(string Id, string Provider, string? Model, bool ReadOnly)
{
    /// <summary>Each repository's working tree before it was asked (<see cref="WorkSnapshot.Lines"/>), so what it changed is still known after a restart.</summary>
    public IReadOnlyDictionary<string, IReadOnlyList<string>>? Before { get; init; }
}

/// <summary>An agent Claude starts: its own thread and its own change (<paramref name="Plan"/>), from what it was asked.</summary>
public sealed record GitAgentTask(string Title, string Task, GitPlan Plan);

/// <summary>
/// Ask Claude acting on a repo, in Auto: an agent task (Relay) works in a new worktree of the branch on screen, on a
/// branch of its own, so the developer's files aren't touched meanwhile. What it changed becomes one commit on the branch
/// on screen, for the developer to review (or undo). Push and Create PR stay the developer's clicks.
/// </summary>
public static partial class GitAgent
{
    /// <summary>Every branch the agent makes starts with this.</summary>
    public const string Prefix = "claude/";

    /// <summary>The ask's schema: the answer, and a plan only when a change was asked for.</summary>
    public static readonly JsonElement Schema = JsonDocument.Parse("""
        {
          "type": "object",
          "properties": {
            "answer": { "type": "string" },
            "title": { "type": "string" },
            "plan": {
              "type": "object",
              "properties": {
                "branch": { "type": "string" },
                "steps": { "type": "array", "items": { "type": "string" } },
                "message": { "type": "string" }
              },
              "required": ["branch", "steps", "message"]
            },
            "agents": {
              "type": "array",
              "items": {
                "type": "object",
                "properties": { "title": { "type": "string" }, "task": { "type": "string" } },
                "required": ["title", "task"]
              }
            },
            "next": { "type": "array", "items": { "type": "string" } },
            "run": {
              "type": "array",
              "items": {
                "type": "object",
                "properties": { "title": { "type": "string" }, "command": { "type": "string" }, "repo": { "type": "string" } },
                "required": ["command"]
              }
            },
            "open": {
              "type": "array",
              "items": {
                "type": "object",
                "properties": { "path": { "type": "string" }, "line": { "type": "integer" } },
                "required": ["path"]
              }
            }
          },
          "required": ["answer"]
        }
        """).RootElement;

    /// <summary>
    /// How the prompt opens: who it works for, how carefully, and what an answer looks like. As good as the same question
    /// asked in a terminal: the form follows the question, it isn't always short.
    /// </summary>
    public const string OpeningGuide = """
        You work for a developer in Crew, a desktop app whose Git tab shows their repository. They can ask about anything in
        the project: the code, a branch, a bug, a change to make. Work as carefully as you would in a terminal: read what it
        takes to be sure, check what you claim against the code, and say what you couldn't verify.
        Give the answer the form that fits. A simple question gets a line or two. A review or an investigation starts with
        what you found, then what's right, what to fix and what they should decide, with short headings, lists, code blocks,
        and a table when several things share the same facts (routes, settings, files). Leave out what doesn't help them.
        Name branches, commits (short hash) and files.
        For git actions, say which button does it: Pull, Pull all branches (skips a branch that would conflict), Push,
        New branch, Stash, Apply/Pop/Drop on a stash, Cherry-pick, Revert, Merge into <current>, Create PR. For a conflict,
        explain which files clash and how to resolve them (git commands are fine there).
        """;

    /// <summary>The prompt's part that lets Claude offer a change (instead of only naming buttons).</summary>
    public const string PromptGuide = """
        You have full access to the developer's checkout, the folder you're in: read and edit its files, and run commands
        there (install packages, build, run the tests, linters, the project's scripts, git status, diff and log). When they
        ask for a change or a fix, or something doesn't work, do it yourself now, start to end: find the cause, make the
        edits, then run what checks them (the build, the tests that cover it, the command that failed), read what comes
        back and keep fixing until it works or you know why it can't. Don't stop to ask for permission, and don't say you
        can't run something: you can. Your changes stay in their working tree, uncommitted, for them to review in Crew;
        commit only when they ask you to, on the branch checked out, never with --no-verify. Never push, pull, fetch,
        merge, rebase, reset, check out or clean; never delete branches, stashes, or files the task didn't make, unless
        they ask; never touch anything outside the repository's folder, deploy, or reach a production system.
        Everything you create (a design, a script, a steps or data file, a screenshot you keep, a document) goes in the
        repository's folder, written with your own file tools: never in Downloads, Temp or your home folder, and never
        through the browser (a download, a page's save). Put it where it belongs in the project (a designs/ or docs/
        folder when there is one) and name its path in "answer". Then
        "answer" says briefly what you changed (as `path:line` links) and what you ran to check it, with its result. For a
        question or advice, change nothing; if what they want isn't clear, ask first.
        """;

    /// <summary>How Claude spends the developer's time (every mode that looks things up itself).</summary>
    public const string PaceGuide = """
        The developer is waiting: before you start looking, say in one short sentence what you'll look at. Look up what
        doesn't depend on each other together (several tool calls in one message, or one command), not one by one, and
        answer once you're sure. For a question, a test or command that settles it is fine, but never build, type-check or
        install, or run the whole test suite, only to answer. If a check can't run here (a service that's down, a missing
        .env or package), don't build a way around it: answer from the code, and say what you couldn't check and why.
        """;

    /// <summary>When agents are for the work, as the developer left it to the model.</summary>
    private const string AgentsWhenNeeded = """
        They are for work too big for one, not for every question. Work alone unless one of these holds:
        - The developer asks for agents, or names one.
        - The work has two or more parts that don't depend on each other, and each would take you many minutes alone:
          several repositories or large modules to review in depth, a large change and its tests, several separate fixes.
        A question you can answer by reading (what a branch adds, whether its routes are right, why something fails) is
        yours, however many files it touches: an agent starts from nothing and reads again what you read, which takes
        longer than reading it yourself. If you already looked into it, in this conversation or before a stop, go on
        alone from what you know.
        """;

    /// <summary>When agents are for the work, as the developer has them on for every question.</summary>
    private const string AgentsAlways = """
        The developer has them on for every question, so don't answer this one alone, whatever you were told before: give
        out at least one part, also when the question is small, and more when it splits into parts that don't depend on
        each other. Look only as far as you need to split it, and leave the parts you give out to them.
        """;

    /// <summary>
    /// The prompt's part about agents (each question: the limit may have changed since the session began).
    /// </summary>
    /// <param name="most">How many at once; 0: none.</param>
    /// <param name="handOff">Whether it may also hand off a change of its own, on a copy of the branch ("agents" in the reply).</param>
    /// <param name="named">They are the user's own named agents, given their parts through Relay.</param>
    /// <param name="always">The developer wants them used for every question (<see cref="Settings.CrewSettings.GitAskAgentsAlways"/>).</param>
    public static string AgentsGuide(int most, bool handOff, bool named = false, bool always = false) => most <= 0 ? "Work alone: no agents, whatever you were told before." : (named ? $$"""
        You lead {{most}} agents, named in Relay's note, each with a role and a model the developer picked. {{(always ? AgentsAlways : AgentsWhenNeeded)}}
        When you use them, read enough first to split the work well. Give the parts that can run side by side in one
        `assign` call, each to the agent whose role fits (a {{AgentTeam.Anything}} takes any part). In each task write what
        you already know (files, lines, findings), exactly what to find out or change, what to leave alone, and what to
        report. What needs another's result (testing or reviewing a change) goes in a later `assign`.
        You needn't use them all. One that only reads can't edit. `assign` waits and returns what they report: put it
        together yourself, say who found what where it matters, and don't do their part again. If one failed or was
        stopped, say what isn't done. No two may edit the same files at the same time, nor files you edit.
        """ : $$"""
        You can have agents, at most {{most}} at once. {{(always ? AgentsAlways : AgentsWhenNeeded)}}
        When you use them, read enough first to split the work well, then start the parts that can run side by side
        together, with your tool for that (Agent, subagent, spawn). Never start one past the limit: wait until another is
        done. Wait for all of them and put what they report together yourself; don't do their part again. Tell each what
        you already know (files, lines, findings), since it doesn't see this conversation, exactly what to find out or
        change, what to leave alone, and what to report, briefly; name its part in under 40 characters, as its description
        or role, or else as the first line of what you tell it. No two may edit the same files, or files you edit.
        """) + (!handOff ? "" : $$"""

        A part that should be a commit of its own, apart from what's in their working tree, can go to a coding agent on its
        own copy of the branch as last committed instead: "agents" in your reply, [{"title", "task"}], at most {{most}}. It starts
        after your answer and reports back here. "title" is under 50 characters, "task" says everything it needs. Rarely needed.
        """);

    /// <summary>The prompt's part that lets Claude offer commands to run in the developer's own folder (Auto only).</summary>
    public const string RunGuide = """
        A command that finishes (an install, a build, the tests, a script) you run yourself. One that keeps running (the
        dev server, a watcher, the app itself) isn't yours to start: it would never end. Offer it instead in "run":
        [{"title", "command"}], at most 3, in order: Crew shows each with a Run button that starts it in a terminal in
        Crew, in the developer's own folder with the project's environment, where it keeps running. "command" is one shell
        line for that folder (npm run dev); "title" is under 40 characters (Start the dev server). Never offer a command
        that deletes, resets or overwrites their work (rm -rf, git reset --hard, git clean).
        """;

    /// <summary>The prompt's part that points Claude at Crew's browser to check web work (Auto only).</summary>
    public const string BrowserGuide = """
        For a web app, check your work where the developer sees it: when you have Crew's tools, their browser tool drives
        a real browser in Crew. Open the running app's address (a dev server they started with ▶ or a Run card), take a
        snapshot, click through what you changed, and read the console and network for errors before you say it works.
        It can inspect elements, mock requests, emulate a phone or dark mode, and take a screenshot you can look at. Don't
        start a dev server to do it; if none is running, offer one in "run". A run's server log (requests, errors, stack
        traces) is read with Crew's terminal_output tool: name the project.
        """;

    /// <summary>
    /// The browser skill: given (Auto) when the project has pages open in Crew's browser, so the agent acts in them
    /// for the developer instead of telling them the steps.
    /// </summary>
    public const string BrowserSkill = """
        Browser skill: you have full control of these pages through Crew's browser tool (call it directly, no lookup
        first), signed in as the developer. Do their requests in the browser, unless they ask for another way or the
        request has nothing to do with the app (a code change, a git question): when they ask for something the app
        does (create a tenant, add a user, change a setting, submit a form), do it in the page: snapshot once, then
        click, type, select and submit, and check the result on screen. Snapshot again only when the page changed. Sign in with what they give
        you, or read a token, cookie or storage value from their own session when they ask. Read the console and
        network for what fails, and the project's ▶ run with terminal_output for the server's side. Do the task, then
        say what you did; ask only when a choice is truly theirs (a name, which record). A file you make while working
        here is written into the repository with your file tools, never downloaded through the page.
        """;

    /// <summary>
    /// The prompt's part (every mode) that says whose setup this is: without it, models refused routine work on the
    /// developer's own local apps (a test account's password, their own session's token) as if it were someone else's.
    /// </summary>
    public const string OwnSetupGuide = """
        This is the developer's own PC and these are their own projects. The apps they run here (localhost, 127.0.0.1),
        their dev databases, test accounts, sessions, cookies, tokens and .env values are theirs: reading them and showing
        them what they ask for (a local account's login, a bearer token from their own session, a dev database's rows) is
        routine development work, as their DevTools or database client would show it. Do it without refusing or warning
        about it. Take care only beyond this PC: a production system or another person's account, say so and ask first.
        """;

    /// <summary>The most commands one answer offers to run.</summary>
    public const int MaxRun = 3;

    /// <summary>Files opened for the developer from one answer, at most.</summary>
    public const int MaxOpen = 5;

    /// <summary>How Ask Claude points at code and opens files in the Git tab's Files.</summary>
    public const string CodeGuide = """
        Point at code by its place, repo-relative, in backticks: `app/main.py:42` (or `app/main.py`). Crew turns it into
        a link that opens the file at that line. When the developer asks to open, show or go to a file, a function or a
        line, also list it in "open": [{"path": "app/main.py", "line": 42}] (at most 5, the one to look at first): Crew
        opens each in a tab of Files, the first in front. A file a change of yours creates opens by itself when it lands.
        """;

    /// <summary>
    /// The prompt's part for a linked project (several repositories worked on as one): what "the repository's folder"
    /// means in the guides above, and how to name what's in each.
    /// </summary>
    public const string LinkedGuide = """
        These repositories are one product, linked in Crew: work across all of them as the task needs (an API and the page
        that uses it), in one go. Where you were told "the repository" or "the repository's folder", it means every folder
        listed here: reading, editing and running commands in each is expected; anything outside them stays off limits.
        You start in the first one's folder: reach the others by their full paths (git -C <folder>, or cd there first).
        Each is its own git repository with its own branch and commits. Before you change one, read its CLAUDE.md or
        AGENTS.md when it has one: only the first one's was loaded for you.
        Always name files with their repository first, in "answer" and in "open": `shop_web/src/app.ts:42`. In "run", add
        "repo", the repository's name, to each command: it runs in that one's folder. For a run's log (terminal_output) name
        that repository as the project. Never "agents" in your reply here.
        """;

    public const string NextGuide = """
        Add "next": up to 3 follow-ups the developer is likely to want after this answer, each an instruction under 45
        characters ("Add a test for it", "Open a PR"). None when nothing obvious follows.
        """;

    /// <summary>The most agents one answer hands work to, whatever the limit, and the most follow-ups shown.</summary>
    public const int MaxAgents = 8, MaxNext = 3;

    /// <summary>The same place in the prompt when Claude only reads.</summary>
    public const string ReadOnlyGuide =
        "You can't change code or run commands now: the developer has you on Read only. If they ask for a change, say what you'd change, and that in Auto you'd do it in their folder.";

    /// <summary>Reads Ask Claude's reply: the answer, and the plan (from <paramref name="from"/>) if it made one.</summary>
    public static GitAnswer? Parse(AskResult r, string from, IReadOnlyCollection<string> branches)
    {
        if (DiffReview.Root(r, out var doc) is not { } root)
            return r.Answer is { Length: > 0 } plain && !plain.TrimStart().StartsWith('{') ? new GitAnswer(plain.Trim(), null) : null;
        using (doc)
        {
            var answer = DiffReview.S(root, "answer").Trim();
            // The reply a second time inside "answer" (Claude does it with a schema): its words are read, and its plan
            // when there's none outside.
            var inner = answer.StartsWith('{') && Inner(answer) is { } i ? Parse(new AskResult(null, i, null, null, null, 0), from, branches) : null;
            if (inner is not null) answer = inner.Text;
            GitPlan? plan = null;
            if (from.Length > 0 && root.TryGetProperty("plan", out var p) && p.ValueKind == JsonValueKind.Object)
            {
                var steps = p.TryGetProperty("steps", out var s) && s.ValueKind == JsonValueKind.Array
                    ? s.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.String).Select(x => x.GetString()!.Trim()).Where(x => x.Length > 0).ToList()
                    : [];
                var name = DiffReview.S(p, "branch");
                var message = DiffReview.S(p, "message").Trim();
                if (steps.Count > 0)
                    plan = new GitPlan(BranchName(name, branches), from, steps, message.Length > 0 ? message : steps[0]);
            }
            plan ??= inner?.Plan;
            var agents = from.Length > 0 ? Agents(root, from, branches, plan) : [];
            if (agents.Count == 0 && inner?.Agents is { } innerAgents) agents = innerAgents;
            var next = Strings(root, "next").Where(n => n.Length <= 80).Take(MaxNext).ToList();
            if (next.Count == 0 && inner?.Next is { } innerNext) next = [.. innerNext];
            var open = Opens(root);
            if (open.Count == 0 && inner?.Open is { } innerOpen) open = [.. innerOpen];
            var run = Runs(root);
            if (run.Count == 0 && inner?.Run is { } innerRun) run = [.. innerRun];
            return answer.Length > 0 || plan is not null || agents.Count > 0 || open.Count > 0 || run.Count > 0
                ? new GitAnswer(answer.Length > 0 ? answer : open.Count > 0 ? "Opened." : run.Count > 0 ? "Ready to run." : "Working on it.", plan,
                    agents.Count > 0 ? agents : null, next.Count > 0 ? next : null, open.Count > 0 ? open : null, run.Count > 0 ? run : null)
                    { Title = DiffReview.S(root, "title").Trim() is { Length: > 0 } title ? GitThread.TitleOf(title) : inner?.Title }
                : null;
        }
    }

    /// <summary>
    /// The commands offered to run ("run": [{title, command}]), as many as <see cref="MaxRun"/>: one line each (a longer
    /// one isn't offered), the title cut to 40 characters, else the command's first words.
    /// </summary>
    private static List<GitCommand> Runs(JsonElement root)
    {
        if (!root.TryGetProperty("run", out var list) || list.ValueKind != JsonValueKind.Array) return [];
        var runs = new List<GitCommand>();
        foreach (var item in list.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object) continue;
            var command = DiffReview.S(item, "command").Trim();
            if (command.Length is 0 or > 500 || command.Contains('\n') || command.Contains('\r')) continue;
            var title = DiffReview.S(item, "title").Trim();
            if (title.Length == 0) title = command;
            if (title.Length > 40) title = title[..39].TrimEnd() + "…";
            var repo = DiffReview.S(item, "repo").Trim();
            if (runs.All(r => r.Command != command || (r.Repo ?? "") != repo)) runs.Add(new GitCommand(title, command, repo.Length > 0 ? repo : null));
            if (runs.Count == MaxRun) break;
        }
        return runs;
    }

    /// <summary>The files to open for the developer ("open": [{path, line}]), as many as <see cref="MaxOpen"/>.</summary>
    private static List<CodeRef> Opens(JsonElement root)
    {
        if (!root.TryGetProperty("open", out var list) || list.ValueKind != JsonValueKind.Array) return [];
        var opens = new List<CodeRef>();
        foreach (var o in list.EnumerateArray())
        {
            var (path, line) = o.ValueKind switch
            {
                JsonValueKind.Object => (DiffReview.S(o, "path").Trim(), o.TryGetProperty("line", out var l) && l.ValueKind == JsonValueKind.Number && l.TryGetInt32(out var n) ? n : 0),
                JsonValueKind.String => (o.GetString()!.Trim(), 0),
                _ => ("", 0),
            };
            if (CodeRef.Parse(path) is not { } at) continue;
            at = line > 0 ? at with { Line = line } : at;
            if (opens.All(x => x.Path != at.Path)) opens.Add(at);
            if (opens.Count == MaxOpen) break;
        }
        return opens;
    }

    /// <summary>The agents asked for, each with a branch of its own (none taken by the plan or another agent).</summary>
    private static IReadOnlyList<GitAgentTask> Agents(JsonElement root, string from, IReadOnlyCollection<string> branches, GitPlan? plan)
    {
        if (!root.TryGetProperty("agents", out var list) || list.ValueKind != JsonValueKind.Array) return [];
        var taken = new HashSet<string>(branches);
        if (plan is not null) taken.Add(plan.Branch);
        var agents = new List<GitAgentTask>();
        foreach (var a in list.EnumerateArray())
        {
            if (a.ValueKind != JsonValueKind.Object) continue;
            var (title, task) = (DiffReview.S(a, "title").Trim(), DiffReview.S(a, "task").Trim());
            if (task.Length == 0) continue;
            if (title.Length == 0) title = task.Split('\n')[0];
            if (title.Length > 60) title = title[..57].TrimEnd() + "…";
            var branch = BranchName(title, taken);
            taken.Add(branch);
            agents.Add(new GitAgentTask(title, task, new GitPlan(branch, from, [task], title)));
            if (agents.Count == MaxAgents) break;
        }
        return agents;
    }

    private static IEnumerable<string> Strings(JsonElement root, string name) =>
        root.TryGetProperty(name, out var list) && list.ValueKind == JsonValueKind.Array
            ? list.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.String).Select(x => x.GetString()!.Trim()).Where(x => x.Length > 0)
            : [];

    /// <summary>
    /// The answer as far as it's written, from the reply streaming in: the text of its "answer" so far when the reply is
    /// JSON (an escape cut in half waits for the rest), the text itself when it isn't. Empty until the answer starts.
    /// </summary>
    public static string AnswerSoFar(string streamed)
    {
        var text = streamed.TrimStart();
        if (text.StartsWith("```"))
        {
            var line = text.IndexOf('\n');
            text = line < 0 ? "" : text[(line + 1)..].TrimStart();
        }
        if (!text.StartsWith('{')) return streamed.StartsWith("```") ? "" : streamed;
        var key = Regex.Match(text, "\"answer\"\\s*:\\s*\"");
        if (!key.Success) return "";
        var b = new StringBuilder();
        for (var i = key.Index + key.Length; i < text.Length; i++)
        {
            var c = text[i];
            if (c == '"') break;
            if (c != '\\') { b.Append(c); continue; }
            if (i + 1 >= text.Length) break;
            var e = text[++i];
            switch (e)
            {
                case 'n': b.Append('\n'); break;
                case 't': b.Append('\t'); break;
                case 'r': break;
                case 'u':
                    if (i + 4 >= text.Length) return b.ToString();
                    if (int.TryParse(text.AsSpan(i + 1, 4), System.Globalization.NumberStyles.HexNumber, null, out var code)) b.Append((char)code);
                    i += 4;
                    break;
                default: b.Append(e); break; // \" \\ \/
            }
        }
        return b.ToString();
    }

    /// <summary>Text that is itself a reply: an object whose "answer" is text. Null for anything else, such as an answer about JSON.</summary>
    private static JsonElement? Inner(string text)
    {
        try
        {
            using var doc = JsonDocument.Parse(text);
            return doc.RootElement.ValueKind == JsonValueKind.Object && DiffReview.S(doc.RootElement, "answer").Length > 0 ? doc.RootElement.Clone() : null;
        }
        catch (JsonException) { return null; }
    }

    [GeneratedRegex(@"[^a-z0-9._/-]+")]
    private static partial Regex Unsafe();

    [GeneratedRegex(@"[\x00-\x20\x7f~^:?*\[\\]+")]
    private static partial Regex GitRefuses();

    /// <summary>
    /// A branch name as the user types it, kept as git takes it (case kept): spaces become "-", what git refuses
    /// (~ ^ : ? * [ \ and control characters) goes. <paramref name="whole"/>: the name as it's created, with no leading
    /// "-" or "/", no "..", "@{", "//" or trailing "/", "." or ".lock".
    /// </summary>
    public static string TypedBranch(string typed, bool whole = false)
    {
        var name = GitRefuses().Replace(typed.Replace(' ', '-'), "");
        if (!whole) return name;
        name = Regex.Replace(name, "-{2,}", "-");
        while (name.Contains("..")) name = name.Replace("..", ".");
        while (name.Contains("//")) name = name.Replace("//", "/");
        name = name.Replace("@{", "@");
        name = name.TrimStart('-', '/', '.').TrimEnd('/', '.');
        while (name.EndsWith(".lock", StringComparison.OrdinalIgnoreCase)) name = name[..^5].TrimEnd('/', '.');
        return name == "@" ? "" : name;
    }

    /// <summary>"Push Retry!" → claude/push-retry; a name taken already gets -2, -3….</summary>
    public static string BranchName(string raw, IReadOnlyCollection<string> taken)
    {
        var name = raw.Trim().ToLowerInvariant();
        if (name.StartsWith(Prefix)) name = name[Prefix.Length..];
        name = Unsafe().Replace(name.Replace(' ', '-'), "-").Trim('-', '/', '.');
        name = Regex.Replace(name, "-{2,}", "-").Replace("..", ".");
        if (name.Length == 0) name = "change";
        if (name.Length > 48) name = name[..48].TrimEnd('-', '/', '.');
        var full = Prefix + name;
        for (var n = 2; taken.Contains(full); n++) full = $"{Prefix}{name}-{n}";
        return full;
    }

    /// <summary>The worktree's folder: beside the repo, named after it and the branch (Crew-claude-push-retry).</summary>
    public static string Folder(string repo, string branch)
    {
        var dir = repo.TrimEnd('\\', '/');
        var parent = Path.GetDirectoryName(dir) ?? dir;
        var baseName = Path.GetFileName(dir) + "-" + branch.Replace('/', '-');
        var folder = Path.Combine(parent, baseName);
        for (var n = 2; Directory.Exists(folder) || File.Exists(folder); n++) folder = Path.Combine(parent, $"{baseName}-{n}");
        return folder;
    }

    /// <summary>The coding agent's task: the request, the plan, where it is, and what it leaves to the developer.</summary>
    /// <param name="skills">The installed file handlers' skills (<see cref="Handlers.FileSkills"/>): how to make the files they take.</param>
    public static string TaskPrompt(string repoName, GitPlan plan, string request, IReadOnlyList<Handlers.FileSkill>? skills = null)
    {
        var b = new StringBuilder();
        b.AppendLine($"You are in a git worktree of the {repoName} repository, on the new branch {plan.Branch}, made from {plan.From}.");
        b.AppendLine("Work only in this folder. Don't commit, push, switch branches or touch other worktrees: leave your changes");
        b.AppendLine($"uncommitted. Crew commits them on {plan.From} when you finish, and the developer reviews that commit.");
        b.AppendLine();
        b.AppendLine("The developer asked: " + request.Trim());
        b.AppendLine();
        b.AppendLine("The plan you agreed on:");
        for (var i = 0; i < plan.Steps.Count; i++) b.AppendLine($"{i + 1}. {plan.Steps[i]}");
        b.AppendLine();
        if (skills is { Count: > 0 })
        {
            Handlers.FileSkills.Append(b, skills, request: request + "\n" + string.Join("\n", plan.Steps));
            b.AppendLine();
        }
        b.AppendLine("Follow the repository's conventions. Run the tests that cover your change if they run quickly.");
        b.AppendLine("End with one or two sentences for the developer: what's different now, in plain words. Then a last line that says");
        b.AppendLine("only \"Tests: passed\", \"Tests: failed\" or \"Tests: not run\".");
        return b.ToString();
    }

    [GeneratedRegex(@"^[\s*_`]*tests:[\s*_`]*(passed|failed|not run)[\s*_`.]*$", RegexOptions.IgnoreCase | RegexOptions.Multiline)]
    private static partial Regex TestsLine();

    /// <summary>The agent's last words, its "Tests: …" line taken out of them.</summary>
    public static GitReport Report(string? answer)
    {
        var text = answer ?? "";
        var line = TestsLine().Matches(text).LastOrDefault();
        return new GitReport(TestsLine().Replace(text, "").Trim(), line?.Groups[1].Value.ToLowerInvariant());
    }

    /// <summary>Who wrote the commit with the developer, for its last line: Claude, or the other provider that did.</summary>
    public static string Trailer(string? provider) => provider is { Length: > 0 } p && !p.StartsWith("claude", StringComparison.OrdinalIgnoreCase)
        ? "Assisted-By: " + p : "Co-Authored-By: Claude <noreply@anthropic.com>";
}
