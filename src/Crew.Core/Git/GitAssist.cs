using System.Globalization;
using System.Text;
using Crew.Core.Ai;
using Crew.Core.Settings;

namespace Crew.Core.Git;

/// <summary>
/// What the Git tab shows, for the assistant: the repo's state and what's selected. <c>WholeCommit</c>: the question is
/// about the commit itself (Explain), so its whole diff goes; otherwise only the open file's, and cut short.
/// <c>Linked</c>: the question is about a linked project's repositories together; <c>On</c> is then the one on screen, whose
/// commit and file are picked.
/// </summary>
public sealed record GitState(string Repo, string Current, bool Dirty, IReadOnlyList<LocalBranch> Branches, IReadOnlyList<StashEntry> Stashes,
    IReadOnlyList<BranchPull>? LastPullAll = null, string? SelectedBranch = null, LogCommit? SelectedCommit = null,
    IReadOnlyList<CommitFile>? CommitFiles = null, string? CommitDiff = null, string? OpenFile = null, bool WholeCommit = false,
    IReadOnlyList<string>? OpenTabs = null, int OpenLine = 0, string? Database = null, string? Context = null,
    IReadOnlyList<Handlers.FileSkill>? Skills = null, Handlers.FileSkill? OpenSkill = null, string? OpenSkillText = null,
    IReadOnlyList<Browser.BrowserTabInfo>? Browser = null, LinkedChat? Linked = null, string? On = null);

/// <summary>A linked project a question is about: all its repositories, the first one's folder the one Claude starts in.</summary>
public sealed record LinkedChat(string Name, IReadOnlyList<LinkedPart> Parts);

/// <summary>One of them: its folder, and what's checked out.</summary>
public sealed record LinkedPart(string Name, string Folder, string Branch, bool Dirty);

/// <summary>
/// The Git tab's assistant: answers a question about the repo from its state (branches, ahead/behind, stashes, the
/// last Pull all, the commit on screen, its diff and the file open in it). It explains and advises; the user runs the actions from the
/// tab's buttons, so the answer names them (Pull, Pull all branches, Cherry-pick, Merge, Revert, Stash, Create PR).
/// </summary>
public static class GitAssist
{
    /// <summary>The most diff text sent: all of a commit to explain it, little for any other question (every question pays for it).</summary>
    public const int MaxDiff = 14000, ShortDiff = 4000;

    /// <summary>The earlier messages sent, and the most of each.</summary>
    private const int Turns = 6, TurnLength = 600;

    private static string Cut(string text, int max) => text.Length > max ? text[..max] + "…" : text;

    /// <summary>The files whose diffs are sent, in order: all of a commit to explain, the open one first; else the open one alone.</summary>
    public static IReadOnlyList<CommitFile> DiffFiles(IReadOnlyList<CommitFile> files, string? open, bool whole) =>
        !whole && files.FirstOrDefault(f => f.Path == open) is { } one ? [one] : files.OrderByDescending(f => f.Path == open).ToList();

    /// <summary>
    /// Auto, unless the developer picked Read only or the model has no auto mode of its own: OpenCode's and DeepCode's
    /// "auto" is full access, an Ollama model's can't run git, and a Relay route may hold any of them.
    /// </summary>
    public static string ModeFor(ModelRef m, bool readOnly) =>
        readOnly || m.IsAuto || m.Provider is not { Length: > 0 } p || p.StartsWith("opencode", StringComparison.OrdinalIgnoreCase)
            || p.StartsWith("deepcode", StringComparison.OrdinalIgnoreCase) || p.Contains("ollama", StringComparison.OrdinalIgnoreCase) ? "readonly" : "auto";

    /// <summary>The model that answers, and makes the changes: the first of the Git tab's.</summary>
    public static ModelRef Model(CrewSettings s) => s.ChainFor(AiJob.Git)[0];

    /// <summary>Whether Ask Claude is in Auto: not turned to Read only, and its model has an auto mode. Only then it changes code.</summary>
    public static bool Auto(CrewSettings s) => ModeFor(Model(s), s.GitAskReadOnly) == "auto";

    /// <summary>Whether its model has an auto mode at all: without one, Read only is the box's only mode.</summary>
    public static bool CanAuto(CrewSettings s) => ModeFor(Model(s), readOnly: false) == "auto";

    /// <summary>Do it's question, as the thread shows it; Claude is sent <see cref="CarryOut"/>.</summary>
    public const string DoIt = "Do it";

    /// <summary>
    /// What Do it asks, under an answer given read only: carry that answer out, now in Auto. The answer goes whole, however
    /// long: the conversation so far cuts each turn to 600 characters, and a plan cut short loses its end. It's the
    /// question Claude is sent (after the turns before the answer, cut as usual), and what a change it starts is told
    /// the developer asked, so the agent making it works from the whole answer too.
    /// </summary>
    public static string CarryOut(string answer) =>
        "Do it: carry out the answer below, given read only earlier in this conversation (nothing has changed yet). Make the change it describes."
        + "\n\nThe answer, in full:\n" + answer.Trim();

    /// <summary>
    /// The one look Claude gets at a design it made, drawn by Crew: the pictures go with it as attachments, in the order
    /// of <paramref name="shows"/>. <paramref name="broken"/>: files Crew couldn't open, with why.
    /// </summary>
    public static string LookAtDesign(string asked, IReadOnlyList<string> shows, IReadOnlyList<string> broken)
    {
        var b = new StringBuilder();
        b.AppendLine("Crew drew the design you just made. This is your one look at it before the developer sees it.");
        if (shows.Count > 0) b.AppendLine("The attached pictures, in order: " + string.Join("; ", shows) + ".");
        foreach (var x in broken) b.AppendLine($"Crew can't open {x}. Fix the file so it opens.");
        b.AppendLine("Look for text that is cut off or overlaps, things outside their frame, uneven spacing or alignment, contrast too low to read,");
        b.AppendLine("and anything that isn't what they asked for. Fix what's wrong in the file now, in one go. If it's right, change nothing. Don't draw it yourself.");
        b.AppendLine("Then \"answer\" is what the developer reads in place of your last answer: what you made and where, as you'd have said it. Name only a");
        b.AppendLine("problem that's still there, and don't say you checked again after a fix: you haven't seen it since.");
        b.AppendLine();
        b.Append("They asked: " + asked.Trim());
        return b.ToString();
    }

    /// <summary>Whether a model that may be asked can't run git, so a picked commit's diff has to be sent.</summary>
    public static bool NeedsDiff(CrewSettings s, bool readOnly) => s.ChainFor(AiJob.Git).Any(m => ModeFor(m, readOnly) == "readonly");

    /// <param name="reads">The model runs git in the repo's folder: it's told where to look, not sent what's there.</param>
    /// <param name="changes">Auto: it may answer with a change to make (a plan), which starts at once.</param>
    public static string Prompt(GitState s, IReadOnlyList<(bool Mine, string Text)> history, string question, DateTimeOffset now, bool reads = false, bool changes = true, int? agents = null, bool named = false)
    {
        var b = new StringBuilder();
        b.AppendLine("You help a developer with git in Crew's Git tab, a GUI git client. Answer their question about this repository.");
        b.AppendLine("Be short and concrete: name branches, commits (short hash) and files. Light markdown is fine (**bold**, `code`, \"- \" lists), no headings.");
        b.AppendLine("For git actions, say which button does it: Pull, Pull all branches (skips a branch that would conflict), Push,");
        b.AppendLine("New branch, Stash, Apply/Pop/Drop on a stash, Cherry-pick, Revert, Merge into <current>, Create PR. For a conflict,");
        b.AppendLine("explain which files clash and how to resolve them (git commands are fine there).");
        b.AppendLine(changes ? GitAgent.PromptGuide : GitAgent.ReadOnlyGuide);
        b.AppendLine(GitAgent.OwnSetupGuide);
        if (changes) b.AppendLine(GitAgent.RunGuide);
        if (changes) b.AppendLine(GitAgent.BrowserGuide);
        if (reads) b.AppendLine(GitAgent.PaceGuide);
        b.AppendLine(GitAgent.CodeGuide);
        b.AppendLine(GitAgent.NextGuide);
        b.AppendLine();
        AppendScreen(b, s, question, now, reads, changes);
        Handlers.FileSkills.Append(b, s.Skills, s.OpenSkill, s.OpenSkillText, s.OpenFile,
            About(history, question));
        if (reads)
        {
            b.AppendLine($"You're in {(s.Linked is null ? "the repository's folder" : s.Linked.Parts[0].Name + "'s folder")}. Look up only what the question needs, yourself: git show, diff, log, blame,");
            b.AppendLine(changes ? "branch -vv, stash list, or the files. For a change or a fix, work here as said above."
                : "branch -vv, stash list, or the files. Only read: no edits, commits, checkouts or fetches yourself.");
        }
        if (history.Count > 0)
        {
            b.AppendLine();
            b.AppendLine("The conversation so far (the developer may have moved on since: the question is about what's on screen now, above):");
            foreach (var (mine, text) in history.TakeLast(Turns)) b.AppendLine((mine ? "Developer: " : "You: ") + Cut(text, TurnLength));
        }
        AppendQuestion(b, question, changes, agents, named, s.Linked is not null, first: history.Count == 0);
        return b.ToString();
    }

    /// <summary>What the developer is asking about, for the skills it needs: "go on" is still about the design.</summary>
    private static string About(IReadOnlyList<(bool Mine, string Text)> history, string question) =>
        string.Join("\n", history.TakeLast(Turns).Where(t => t.Mine).Select(t => t.Text).Append(question));

    /// <summary>
    /// The next question in a session carried on: it still has how to work here, the conversation and what it read, so it
    /// gets only what's on screen now, the skills it lacks, and what it <paramref name="missed"/> (turns it didn't take part in).
    /// </summary>
    public static string FollowUp(GitState s, GitSession session, IReadOnlyList<(bool Mine, string Text)> missed, string question, DateTimeOffset now, bool changes = true, int? agents = null, bool named = false, bool reads = true)
    {
        var b = new StringBuilder();
        b.AppendLine("The developer goes on in this conversation. All you were told at its start still holds. Use what you already read and found");
        b.AppendLine("out instead of looking it up again, but files may have changed since: read one again before you edit it or quote it.");
        b.AppendLine();
        b.AppendLine("On screen now:");
        AppendScreen(b, s, question, now, reads, changes, knowsBrowser: session.Skills?.Contains(BrowserSkillName) == true);
        Handlers.FileSkills.Append(b, s.Skills, s.OpenSkill, s.OpenSkillText, s.OpenFile, About(missed, question), given: session.Skills ?? []);
        if (missed.Count > 0)
        {
            b.AppendLine();
            b.AppendLine("Since your last answer:");
            foreach (var (mine, text) in missed.TakeLast(Turns)) b.AppendLine((mine ? "Developer: " : "Crew: ") + Cut(text, TurnLength));
        }
        AppendQuestion(b, question, changes, agents, named, s.Linked is not null, first: false);
        return b.ToString();
    }

    /// <summary>The browser skill's name among a session's <see cref="GitSession.Skills"/>.</summary>
    private const string BrowserSkillName = "crew-browser";

    /// <summary>What a session has been given in full once this question is asked in it, so the next one needn't repeat it.</summary>
    private static IReadOnlyList<string> SkillsGiven(GitState s, IReadOnlyList<(bool Mine, string Text)> history, string question, GitSession? carried)
    {
        var added = Handlers.FileSkills.Append(new StringBuilder(), s.Skills, s.OpenSkill, s.OpenSkillText, s.OpenFile, About(history, question), carried?.Skills ?? []);
        return [.. (carried?.Skills ?? []).Concat(added).Concat(s.Browser is { Count: > 0 } ? [BrowserSkillName] : []).Distinct()];
    }

    private static void AppendQuestion(StringBuilder b, string question, bool changes, int? agents, bool named, bool linked, bool first)
    {
        b.AppendLine();
        // With each question, not only a session's first: the limit may have changed since.
        if (agents is { } most) b.AppendLine(GitAgent.AgentsGuide(most, handOff: changes && !linked, named)).AppendLine();
        b.AppendLine("Question: " + question.Trim());
        b.AppendLine("Reply as JSON: {\"answer\": \"...\", \"next\": [...]}, adding \"open\": [{\"path\", \"line\"}] only to open files for them" + (changes ? ", adding \"run\" only for a command that keeps running, and \"agents\" only for a part that is a commit of its own." : ".")
            + (first ? " Add \"title\" after it: what this conversation is about in 3 to 6 plain words (Limits missing on the app server), never a value, key or password from it." : "")
            + " \"answer\" comes first and holds only your words, never this JSON again.");
    }

    /// <summary>What's on screen: the repository, its branch, what's picked and open, and what goes with it.</summary>
    private static void AppendScreen(StringBuilder b, GitState s, string question, DateTimeOffset now, bool reads, bool changes, bool knowsBrowser = false)
    {
        if (s.Linked is { } linked)
        {
            b.AppendLine($"Linked project: {linked.Name}, {linked.Parts.Count} repositories:");
            foreach (var part in linked.Parts)
                b.AppendLine($"- {part.Name}: {part.Folder}, on {(part.Branch.Length > 0 ? part.Branch : "a detached HEAD")}{(part.Dirty ? " (uncommitted changes)" : "")}");
            b.AppendLine(GitAgent.LinkedGuide);
            if (s.On is { Length: > 0 } on) b.AppendLine($"On screen: repository {on}");
        }
        else
        {
            b.AppendLine($"Repository: {s.Repo}");
            b.AppendLine($"Checked out: {(s.Current.Length > 0 ? s.Current : "detached HEAD")}{(s.Dirty ? " (uncommitted changes)" : "")}");
        }
        // Explaining a commit needs none of the rest of the repo.
        if (!s.WholeCommit && !reads && s.Linked is null) AppendRepo(b, s, question, now);
        // What Crew did isn't in git: the branches it left out of the last Pull all.
        if (reads && s.LastPullAll?.Where(p => p.Outcome == PullOutcome.Skipped).ToList() is { Count: > 0 } skipped)
            b.AppendLine("Skipped by the last Pull all: " + string.Join(", ", skipped.Select(p => $"{p.Branch} ({p.Reason})")));
        if (s.SelectedBranch is { } sel) b.AppendLine($"On screen: branch {sel}");
        if (s.SelectedCommit is { } c)
        {
            b.AppendLine($"Selected commit{(s.On is { Length: > 0 } where ? " in " + where : "")}: {c.Short} \"{c.Subject}\" by {c.Author}, {Ago(c.At, now)}{(c.Parents.Count > 1 ? " (a merge)" : "")}");
            if (!reads && s.CommitFiles is { Count: > 0 } files)
                b.AppendLine("Files: " + string.Join(", ", files.Take(15).Select(f => $"{f.Status} {f.Path} +{f.Added} −{f.Removed}")) + (files.Count > 15 ? $", and {files.Count - 15} more" : ""));
            if (s.OpenFile is { Length: > 0 } open)
                b.AppendLine($"Open on screen: {open}, its diff in {c.Short}. \"This file\", \"this\" or \"here\" means it.");
            if (!reads && s.CommitDiff is { Length: > 0 } diff)
            {
                var max = s.WholeCommit ? MaxDiff : ShortDiff;
                b.AppendLine((s.OpenFile is not { Length: > 0 } ? "Its diff" : s.WholeCommit ? "Its diff, the open file first" : "The open file's diff") + (diff.Length > max ? " (only the start: it's long)" : "") + ":");
                b.AppendLine(diff.Length > max ? diff[..max] : diff);
            }
        }
        else if (s.OpenFile is { Length: > 0 } looking) // opened from the Files tab: the file in the folder, not a diff
            b.AppendLine($"Open on screen: {looking}{(s.OpenLine > 0 ? $", the cursor on line {s.OpenLine}" : "")}, as it is in the folder now. \"This file\", \"this\" or \"here\" means it: read it.");
        // What the developer attached from where they were (a selection, a commit from blame or the log): AskFrom.
        if (s.Context is { Length: > 0 } attached)
        {
            b.AppendLine("Attached to the question:");
            b.AppendLine(attached);
        }
        if (s.OpenTabs is { Count: > 0 } tabs)
            b.AppendLine("Open in Files' tabs: " + string.Join(", ", tabs.Take(20)) + (tabs.Count > 20 ? $", and {tabs.Count - 20} more" : ""));
        // The project's pages in Crew's browser (its ▶ run, a page opened for it): the browser tool reaches them.
        if (s.Browser is { Count: > 0 } pages)
        {
            b.AppendLine("Open in Crew's browser for this project (the browser tool's tab field takes the id):");
            foreach (var page in pages.Take(5)) b.AppendLine($"- {page.Id}: {page.Url}{(page.Errors > 0 ? $" ({page.Errors} console or network errors)" : "")}");
            if (!knowsBrowser) b.AppendLine(changes ? GitAgent.BrowserSkill : "In read only you can't act in these pages: to do something in one, say to switch to Auto.");
        }
        if (s.Database is { Length: > 0 } database)
        {
            // Where it is, not what's in it: a big schema is 45,000 characters, and a question needs a table or two.
            b.AppendLine("The open .sql file's database, from its run configuration in Crew (Crew runs the file there):");
            b.AppendLine(database);
            b.AppendLine(reads
                ? $"Look up what you need of it before you write SQL, never guess a name: Crew's database_schema tool (project \"{s.On ?? s.Repo}\", file \"{(s.On is { } its && s.OpenFile?.StartsWith(its + "/", StringComparison.Ordinal) == true ? s.OpenFile[(its.Length + 1)..] : s.OpenFile)}\") lists its tables; with tables, their columns, types and keys. Write for that engine."
                : "You can't look its tables up: write for that engine, and say which tables and columns you assumed.");
        }
    }

    /// <summary>The branches, stashes and last Pull all, briefly: in full only the branches a question is likely about.</summary>
    private static void AppendRepo(StringBuilder b, GitState s, string question, DateTimeOffset now)
    {
        bool First(LocalBranch x) => x.Current || x.Name == s.SelectedBranch || question.Contains(x.Name, StringComparison.OrdinalIgnoreCase);
        bool Matters(LocalBranch x) => First(x) || x.Ahead > 0 || x.Behind > 0 || x.UpstreamGone;
        b.AppendLine("Local branches (upstream, ahead/behind, last commit):");
        foreach (var br in s.Branches.Where(Matters).OrderByDescending(First).Take(10))
        {
            var up = br.Upstream is null ? "no upstream" : br.UpstreamGone ? $"{br.Upstream} (gone)" : $"{br.Upstream} ↑{br.Ahead} ↓{br.Behind}";
            b.AppendLine($"- {br.Name}{(br.Current ? " [current]" : "")}: {up}; \"{br.Subject}\" {Ago(br.At, now)}{(br.Worktree.Length > 0 && !br.Current ? " (checked out in another worktree)" : "")}");
        }
        var (more, quiet) = (s.Branches.Count(Matters) - 10, s.Branches.Where(x => !Matters(x)).ToList());
        if (more > 0) b.AppendLine($"and {more} more ahead or behind");
        if (quiet.Count > 0) b.AppendLine($"{quiet.Count} more, in sync or never pushed: " + string.Join(", ", quiet.Take(12).Select(x => x.Name)) + (quiet.Count > 12 ? "…" : ""));
        if (s.Stashes.Count > 0)
        {
            b.AppendLine("Stashes:");
            foreach (var st in s.Stashes) b.AppendLine($"- {st.Ref}: {st.Message} ({Ago(st.At, now)})");
        }
        if (s.LastPullAll is { Count: > 0 } pulls)
        {
            b.AppendLine("Last Pull all branches:");
            foreach (var p in pulls.Where(p => p.Outcome != PullOutcome.UpToDate))
                b.AppendLine($"- {p.Branch}: {(p.Outcome == PullOutcome.Pulled ? $"pulled {p.Commits} commit(s)" : "skipped, " + p.Reason)}");
            if (pulls.Count(p => p.Outcome == PullOutcome.UpToDate) is > 0 and var same) b.AppendLine($"- {same} already up to date");
        }
    }

    private static string Ago(DateTimeOffset at, DateTimeOffset now)
    {
        var d = now - at;
        if (at == DateTimeOffset.MinValue) return "";
        return d.TotalHours < 1 ? $"{Math.Max(1, (int)d.TotalMinutes)}m ago" : d.TotalDays < 1 ? $"{(int)d.TotalHours}h ago" : $"{(int)d.TotalDays}d ago";
    }

    /// <summary>
    /// Asks, in the repo's <paramref name="folder"/>; a change comes back with a plan from the branch on screen (else the
    /// one checked out). A model in Auto looks things up itself; one that only reads is sent them, briefly.
    /// </summary>
    /// <param name="readsGit">
    /// Whether a provider's read-only mode can run git (<see cref="RelayAgents.ReadOnlyRunsGit"/>): the question is then
    /// asked in it, which loads a fifth of what Auto does. A change it plans is made in Auto all the same.
    /// </param>
    /// <param name="onText">Gets the answer while it's written (its words so far, from a background thread).</param>
    /// <param name="images">Images attached to the question, handed to the model to look at.</param>
    /// <param name="onStep">Gets each thing the model starts doing while it works (from a background thread).</param>
    /// <param name="readOnly">
    /// This question only reads, whatever the box's mode (an issue's Start plan: planning changes nothing): asked as Read
    /// only is, and no change comes back.
    /// </param>
    /// <param name="session">The session behind the thread's last answer: carried on when it can be (<see cref="GitSession.Carries"/>).</param>
    /// <param name="missed">The thread's turns since that answer.</param>
    /// <param name="live">Follows what it does and lets it have agents (<see cref="CrewSettings.GitAskAgents"/>); null: it works alone, as the provider has it.</param>
    public static async Task<(GitAnswer? Answer, string? By, string? Error)> AskAsync(IRelay relay, GitState state, IReadOnlyList<(bool Mine, string Text)> history,
        string question, CrewSettings s, CancellationToken ct, IModelHealth? health = null, string? folder = null, Func<string?, bool>? readsGit = null,
        Action<string>? onText = null, IReadOnlyList<string>? images = null, Action<string>? onStep = null, bool readOnly = false,
        GitSession? session = null, IReadOnlyList<(bool Mine, string Text)>? missed = null,
        GitAskLive? live = null)
    {
        using var aiLabel = AiLog.As("Git", state.Repo);
        var from = state.SelectedBranch ?? state.Current;
        var names = state.Branches.Select(b => b.Name).ToHashSet();
        bool Parse(AskResult r, out GitAnswer? answer) => (answer = GitAgent.Parse(r, state.Linked is null ? from : "", names)) is not null; // a linked project: no plan or agents, they are one repository's
        var now = DateTimeOffset.Now;
        var reading = readOnly || s.GitAskReadOnly;
        // Auto works in the checkout itself: it edits, installs, builds and runs the tests (GitAgent.PromptGuide).
        var changes = folder is not null && ModeFor(Model(s), reading) == "auto";
        (ModelRef Model, string Mode, bool Carried) asked = default; // the last one asked is the one that answered
        AskRequest Shape(ModelRef m, AskRequest r)
        {
            var mode = folder is null ? "readonly" : ModeFor(m, reading);
            // A question asked read only (cheaper) only when it can't work: in Auto the model may have to.
            var ask = mode == "auto" && !changes && readsGit?.Invoke(m.Provider) == true ? "readonly" : mode;
            var written = onText is null ? null : (Action<string>)(soFar => { if (GitAgent.AnswerSoFar(soFar) is { Length: > 0 } words) onText(words); });
            int? agents = live is not null && folder is not null && !m.IsAuto && live.HasAgents(m.Provider) ? Math.Clamp(s.GitAskAgents, 0, GitAgent.MaxAgents) : null;
            var named = agents > 0 && live!.Leads(m.Provider);
            var whole = mode == "auto" ? Prompt(state, history, question, now, reads: true, changes, agents, named)
                : agents is not null ? Prompt(state, history, question, now, changes: changes, agents: agents, named: named) : r.Prompt;
            // Read only too, after a stop as well: one that can't run git is still sent what's on screen each time.
            var carried = folder is not null && session?.Carries(m, ask, now) == true;
            asked = (m, ask, carried);
            return r with
            {
                Mode = ask, Cwd = folder, Prompt = carried ? FollowUp(state, session!, missed ?? [], question, now, changes, agents, named, reads: mode == "auto") : whole,
                Session = carried ? session!.Id : null, FreshPrompt = carried ? whole : null,
                OnText = written, OnStep = onStep, Attachments = images is { Count: > 0 } ? images : r.Attachments,
                TimeLimit = folder is null ? null : RelayClient.NoLimit, // reading a big repository or waiting for agents takes its time too
                Agents = agents, Team = named ? AgentTeam.Ask(s, agents!.Value) : null, Conversation = named ? live!.Thread : null, OnEvent = live is null ? null : Happened,
                OwnCopies = named && changes, Questions = named, Lasts = live?.Lasts is not null && live.Follow is null && folder is not null, Follow = live?.Follow?.Id,
            };
        }
        // The session is known at once: a question stopped halfway is carried on, not started over.
        void Happened(RelayEvent e)
        {
            if (e.Job is { } job)
            {
                if (live!.Follow is null && asked.Model is { Provider: { } by } m) live.Lasts?.Invoke(new GitJob(job, by, m.Model, reading));
            }
            else if (e.Session is { Length: > 0 } id && folder is not null && asked is { Model.Provider: { } provider, Mode: { } ran })
                live!.Began?.Invoke(new GitSession(id, provider, asked.Model.Model, ran, DateTimeOffset.Now, Math.Max(1, asked.Carried ? session!.Context : 0),
                    SkillsGiven(state, history, question, asked.Carried ? session : null)));
            else live!.Happened?.Invoke(e);
        }
        var (ok, error) = await RelayTargets.AskFirstAsync<GitAnswer>(relay, Prompt(state, history, question, now, changes: changes), GitAgent.Schema, s,
            Parse, ct, health, job: AiJob.Git, shape: Shape, tools: true);
        return ok is { } r
            ? ((changes ? r.Parsed with { Plan = null } : r.Parsed with { Plan = null, Run = null }) with
            {
                Agents = s.GitAskAgents > 0 && changes ? r.Parsed.Agents?.Take(s.GitAskAgents).ToList() : null,
                Usage = Usage(r.Result), Fallback = Fallback(Model(s), r.Result),
                Session = folder is null || asked is not { Model.Provider: { } provider, Mode: { } ran } || r.Result.Session is not { Length: > 0 } id ? null
                    : new GitSession(id, provider, asked.Model.Model, ran, DateTimeOffset.Now, r.Result.Context,
                        SkillsGiven(state, history, question, asked.Carried && id == session!.Id ? session : null)),
            }, By(r.Result), null)
            : (null, null, error);
    }

    /// <summary>An answer's time and tokens: "14 s · 3.2k in · 640 out"; null when Relay said none of them.</summary>
    public static string? Usage(AskResult r)
    {
        static string Tokens(long n) => n < 1000 ? n.ToString(System.Globalization.CultureInfo.InvariantCulture)
            : (n / 1000.0).ToString(n < 100_000 ? "0.#" : "0", System.Globalization.CultureInfo.InvariantCulture) + "k";
        var parts = new List<string>();
        if (r.DurationMs > 0) parts.Add(r.DurationMs < 60_000 ? $"{Math.Max(1, (r.DurationMs + 500) / 1000)} s" : $"{r.DurationMs / 60_000} min {r.DurationMs / 1000 % 60} s");
        if (r.TokensIn > 0) parts.Add(Tokens(r.TokensIn) + " in");
        if (r.TokensOut > 0) parts.Add(Tokens(r.TokensOut) + " out");
        return parts.Count > 0 ? string.Join(" \u00B7 ", parts) : null;
    }

    /// <summary>
    /// The line when the chain moved on: another model answered than <paramref name="asked"/> (it hit its limit or
    /// failed). Null when it's the same one, or when either side didn't say (a name in the other counts as the same:
    /// "opus" and "claude-opus-5-6").
    /// </summary>
    public static string? Fallback(ModelRef asked, AskResult r)
    {
        static bool Same(string? a, string? b) => string.IsNullOrWhiteSpace(a) || string.IsNullOrWhiteSpace(b)
            || a.Contains(b.Trim(), StringComparison.OrdinalIgnoreCase) || b.Contains(a.Trim(), StringComparison.OrdinalIgnoreCase);
        if (string.IsNullOrWhiteSpace(r.Provider) || Same(asked.Provider, r.Provider) && Same(asked.Model, r.Model)) return null;
        return $"{GitCompare.Label(asked)} didn't answer, so {By(r)} did.";
    }

    /// <summary>Who answered, as Relay names it: "claude · opus" (provider, then model; null when Relay didn't say).</summary>
    public static string? By(AskResult r)
    {
        var parts = new[] { r.Provider, r.Model }.Where(x => !string.IsNullOrWhiteSpace(x)).Select(x => x!.Trim()).Distinct().ToList();
        return parts.Count > 0 ? string.Join(" · ", parts) : null;
    }

    /// <summary>"ship is 36 ahead of origin: push"…: the repo's own nudges, worked out here (no AI call), most useful first.</summary>
    public static IReadOnlyList<GitSuggestion> Suggestions(GitState s, string? mainBranch, DateTimeOffset now, PrFeedback? pr = null)
    {
        var list = new List<GitSuggestion>();
        var current = s.Branches.FirstOrDefault(b => b.Current);
        if (current is { Behind: > 0 }) list.Add(new(GitSuggestionKind.Pull, $"Pull {current.Behind} new commit{(current.Behind == 1 ? "" : "s")} on {current.Name}"));
        var behind = s.Branches.Count(b => !b.Current && b.Behind > 0 && !b.UpstreamGone);
        if (behind > 1) list.Add(new(GitSuggestionKind.PullAll, $"Pull {behind} branches"));
        if (current is { Ahead: > 0 } && current.Upstream is not null)
            list.Add(new(GitSuggestionKind.Push, $"Push {current.Ahead} commit{(current.Ahead == 1 ? "" : "s")} on {current.Name}"));
        if (current is { Upstream: null } && current.Name.Length > 0 && current.Name != mainBranch)
            list.Add(new(GitSuggestionKind.Push, $"{current.Name} isn't on the remote yet: push it"));
        if (current is not null && mainBranch is not null && current.Name != mainBranch && current.Upstream is not null && !current.UpstreamGone)
            list.Add(new(GitSuggestionKind.CreatePr, $"Open a PR from {current.Name}"));
        var old = s.Stashes.Count(st => now - st.At > TimeSpan.FromDays(7));
        if (old > 0) list.Add(new(GitSuggestionKind.Stashes, $"{old} stash{(old == 1 ? " is" : "es are")} older than a week"));
        if (s.LastPullAll?.FirstOrDefault(p => p.Outcome == PullOutcome.Skipped && p.Reason == "it would conflict") is { } skipped)
            list.Add(new(GitSuggestionKind.Ask, $"Why was {skipped.Branch} skipped?"));
        // The branch's pull request: its open review comments and failed checks, for Claude to address (spec 5).
        if (pr is { OpenComments: > 0 } withComments)
            list.Insert(0, new(GitSuggestionKind.Comments, $"Address {withComments.OpenComments} comment{(withComments.OpenComments == 1 ? "" : "s")} on #{withComments.Number}"));
        if (pr is { FailedChecks.Count: > 0 } failing)
            list.Insert(0, new(GitSuggestionKind.FixCi, $"Fix CI: {failing.FailedChecks[0]}{(failing.FailedChecks.Count > 1 ? $" and {failing.FailedChecks.Count - 1} more" : "")} failed on #{failing.Number}"));
        return list;
    }

    /// <summary>What Explain asks about a commit (the commit's Explain button and the starter of the same name).</summary>
    public static string ExplainPrompt(LogCommit c) => $"Explain commit {c.Short} \"{c.Subject}\": what it changes and why, and anything risky.";

    /// <summary>
    /// An empty thread's starters: work for Claude about what's picked. The commit on screen (review, explain, and in
    /// Auto tests for it and a test run); else the branch, with uncommitted changes to review first when there are
    /// some. At most four. Tests are written and run only in Auto: Read only changes nothing.
    /// </summary>
    public static GitStarters Starters(GitState s, string? mainBranch, bool auto)
    {
        if (s.SelectedCommit is { } c)
        {
            var subject = $"commit {c.Short} \"{c.Subject}\"";
            List<GitStarter> forCommit =
            [
                new(GitStarterKind.Review, "Review this commit", $"Bugs and risks in {c.Short}", $"Review {subject}: bugs, risks and anything missing. Say what you'd change.", Whole: true),
                new(GitStarterKind.Explain, "Explain it", "What changed, and why", ExplainPrompt(c), Whole: true),
            ];
            if (auto)
            {
                forCommit.Add(new(GitStarterKind.Tests, "Write tests", $"For what {c.Short} changed", $"Write tests for what {subject} changed, run them, and commit them.", Whole: true));
                forCommit.Add(RunTests);
            }
            return new($"For the commit you picked · {c.Short}", forCommit);
        }
        var branch = s.SelectedBranch ?? s.Current;
        var list = new List<GitStarter>();
        if (s.Dirty && (s.SelectedBranch is null || s.SelectedBranch == s.Current))
            list.Add(new(GitStarterKind.ReviewChanges, "Review my changes", "The files not committed yet", "Review my uncommitted changes: bugs, risks and anything missing."));
        if (mainBranch is not null && branch.Length > 0 && branch != mainBranch)
        {
            list.Add(new(GitStarterKind.Review, $"Review {branch}", $"What it changes against {mainBranch}", $"Review what {branch} changes against {mainBranch}: bugs, risks and anything missing."));
            list.Add(new(GitStarterKind.Describe, "Describe it", "A pull request description", $"Write a pull request description for {branch}: what it changes against {mainBranch}, and why."));
            if (auto) list.Add(new(GitStarterKind.Tests, "Write tests", $"For what {branch} changed", $"Write tests for what {branch} changes against {mainBranch}, run them, and commit them."));
        }
        else
        {
            list.Add(new(GitStarterKind.Explain, "What changed lately", $"The last few days on {branch}", $"What changed on {branch} in the last few days? The main changes, and who made them."));
            list.Add(new(GitStarterKind.Tour, "Show me around", "How this repo is laid out", "Give me a short tour of this repo: what it is, how it's laid out, and where to start."));
        }
        if (auto) list.Add(RunTests);
        return new($"On {branch}", list.Take(4).ToList());
    }

    /// <summary>A linked project's starters: the same kinds of work, over all its repositories.</summary>
    public static GitStarters LinkedStarters(LinkedChat link, bool auto)
    {
        var list = new List<GitStarter>();
        if (link.Parts.Any(p => p.Dirty))
            list.Add(new(GitStarterKind.ReviewChanges, "Review my changes", "Not committed yet, in every repo", "Review my uncommitted changes in every repository: bugs, risks, anything missing, and whether they fit together."));
        list.Add(new(GitStarterKind.Explain, "What changed lately", "The last few days, all repos", "What changed in these repositories in the last few days? The main changes, and how they relate."));
        list.Add(new(GitStarterKind.Tour, "Show me around", "How the repos fit together", "Give me a short tour of this project: what each repository does, and how they call each other."));
        if (auto) list.Add(new(GitStarterKind.RunTests, "Run the tests", "In every repo, and fix what fails", "Run the tests of every repository and fix what fails"));
        return new($"{link.Name} · {link.Parts.Count} repos", list.Take(4).ToList());
    }

    private static readonly GitStarter RunTests = new(GitStarterKind.RunTests, "Run the tests", "And fix what fails", "Run the tests and fix what fails");
}

public enum GitSuggestionKind { Pull, PullAll, Push, CreatePr, Stashes, Ask, Comments, FixCi }

/// <summary>The branch's pull request as its suggestions need it: its open review comments and failed checks.</summary>
public sealed record PrFeedback(int Number, int OpenComments, IReadOnlyList<string> FailedChecks);

/// <summary>A nudge the Git tab shows under its assistant; a click runs it (Ask sends the text as a question).</summary>
public sealed record GitSuggestion(GitSuggestionKind Kind, string Text);

public enum GitStarterKind { Review, ReviewChanges, Explain, Describe, Tests, RunTests, Tour }

/// <summary>A starter card: its title and the line under it, and what Claude is asked (<paramref name="Whole"/>: the commit's whole diff goes).</summary>
public sealed record GitStarter(GitStarterKind Kind, string Title, string Sub, string Prompt, bool Whole = false);

/// <summary>An empty thread's starters, under a label that says what they're about ("For the commit you picked · 6f13b17").</summary>
public sealed record GitStarters(string Label, IReadOnlyList<GitStarter> Items);
