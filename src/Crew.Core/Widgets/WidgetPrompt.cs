namespace Crew.Core.Widgets;

/// <summary>What the agent is told: the preamble for a round, and WIDGET.md (the crew bridge reference).</summary>
public static class WidgetPrompt
{
    private const string Preamble = """
        You are building a widget for Crew, a Windows app for a team that works in Jira. The widget is a web page shown
        full-size in a Crew tab (WebView2, Chromium). Rules:
        - The current folder is the widget. Its entry is index.html. Write plain HTML, CSS and JavaScript files here:
          no build step, no npm, no frameworks that need compiling (loading libraries from a CDN is fine).
        - Read ../WIDGET.md first: it documents the `crew` object Crew puts on the page (context, events, Jira, AI).
          Use crew.jira and crew.ask for Jira and AI: never call Jira or Relay directly.
        - Anything else goes: the internet, CDNs, iframes of any site (Crew lifts sites' framing blocks), popups,
          downloads, microphone and camera.
        - Fill the whole page and follow its size as it changes (the window can be resized or made compact).
        - Use Crew's theme: the CSS variables --crew-page, --crew-text1, --crew-accent and the others listed in
          ../WIDGET.md are set on :root, so the widget matches the light or dark theme the user picked.
        - Call crew.ready() once the first view has drawn: Crew shows a loading animation until then.
        - Write meta.json in this folder: {"name": "<short name, at most 24 characters>", "icon": "<one Segoe Fluent
          Icons glyph, e.g. \uE916>"}. It names the widget's tab.
        - Design the widget's icon: icon.svg in this folder, as "The icon" in ../WIDGET.md says. Every widget has one, drawn
          for it.
        - Don't ask questions: make sensible choices and build it. Reply with one or two short sentences saying what
          you built or changed, in plain words for the user.
        """;

    /// <summary>The most turns, and the most characters of one, a transcript carries (the latest ones).</summary>
    private const int TranscriptTurns = 30, TurnChars = 3000;

    public static string First(string request) => Preamble + "\nBuild this widget:\n" + request.Trim();

    /// <summary>
    /// A chat turn: the agent talks the widget through with the user, read-only (it may read the widget's files in
    /// current/ and WIDGET.md, never change them): building waits for the user's Build. It runs from the widget's
    /// folder, so both are inside it.
    /// </summary>
    public static string Chat(IReadOnlyList<ChatTurn> turns, bool built, WidgetScreen? screen = null) => $"""
        You are helping the user plan a widget for Crew, a Windows app for a team that works in Jira. A widget is a web
        page (HTML, CSS and JavaScript) shown full-size in a Crew tab; WIDGET.md in this folder documents the `crew`
        object it can use (Jira, Microsoft Graph and Teams, AI, Crew's board, events and buttons). Read it before you
        say what Crew can or can't do, and answer from it, not from guesses.
        {(built ? "The widget built so far is in current/: read its files when the user asks about it." : "Nothing is built yet.")}
        {Screen(screen)}Files the user attached to their last message come with it: images are shown to you, text files are
        in this prompt. Don't try to open their paths.
        Talk it through with the user: answer their questions, suggest what would work well, and ask about anything
        unclear. Don't create or change any files: the user presses Build when they are ready, and the widget is built
        from this conversation then. Keep replies short: a few sentences, with **bold** or "- " lists only where they
        help, no headings. The user sees your words as you write them: read what you need without saying so, and write
        only the reply itself.

        The conversation so far:
        {Transcript(turns)}

        Reply to the user's last message.
        """;

    /// <summary>What the widget shows now, for the chat: its screenshot (the first image) and its visible text.</summary>
    private static string Screen(WidgetScreen? screen)
    {
        if (screen is null) return "";
        var text = (screen.Text ?? "").Trim();
        if (text.Length > 6000) text = text[..6000] + "\n…";
        var lines = new List<string>();
        if (screen.Image is not null) lines.Add("The first image with this message is a screenshot of the widget as the user sees it right now.");
        if (text.Length > 0) lines.Add("The text the widget shows right now:\n<<<\n" + text + "\n>>>");
        return lines.Count == 0 ? "" : string.Join("\n", lines) + "\n";
    }

    /// <summary>Build was pressed: the plan for the next build, from the conversation, as a few one-line steps.</summary>
    public static string Plan(IReadOnlyList<ChatTurn> turns, bool built) => $"""
        Below is a conversation between a user and you about a widget for Crew, a Windows app for a team that works in
        Jira{(built ? " (the widget built so far is in current/, and WIDGET.md documents what Crew offers it)" : "")}. The user pressed Build. Turn what they asked
        for since the last build into the plan for this build: 1 to 6 short steps, one line each, concrete and in plain
        words. Leave out what is already built and anything the user turned down. Don't change any files.

        The conversation:
        {Transcript(turns)}

        Answer with JSON: {"{"}"steps": ["..."]{"}"}.
        """;

    /// <summary>A build round's request from the chat: what was said, and the plan made from it.</summary>
    public static string FromChat(IReadOnlyList<ChatTurn> turns, IReadOnlyList<string> plan)
    {
        var text = "What you and the user said about it:\n" + Transcript(turns);
        if (plan.Count > 0) text += "\n\nThe plan for this build:\n" + string.Join("\n", plan.Select((s, i) => $"{i + 1}. {s}"));
        return text + "\n\nBuild it now.";
    }

    /// <summary>The conversation as lines ("User: …", "You: …", "[Built: …]"), the latest turns only.</summary>
    public static string Transcript(IReadOnlyList<ChatTurn> turns)
    {
        static string Cut(string s) => s.Length <= TurnChars ? s : s[..TurnChars] + "…";
        var lines = turns.TakeLast(TranscriptTurns).Select(t => t.Role switch
        {
            ChatTurn.User => "User: " + Cut(t.Text),
            ChatTurn.Claude when t.Error is null => "You: " + Cut(t.Text),
            ChatTurn.Build when t.Built => "[Built" + (t.Plan is { Count: > 0 } p ? ": " + string.Join("; ", p) : "") + "]",
            ChatTurn.Build when t.Done => "[A build didn't finish: " + t.Error + "]",
            _ => null,
        }).OfType<string>().ToList();
        return lines.Count == 0 ? "(nothing yet)" : string.Join("\n", lines);
    }

    public static string Edit(string request) => "Change the widget in this folder: " + request.Trim()
        + "\n(If it has no icon.svg yet, or the change makes it about something else, draw one as \"The icon\" in ../WIDGET.md says.)";

    public static string Fresh(string request) =>
        "The widget in this folder was built earlier. " + Preamble + "\nChange it: " + request.Trim();

    public static string Reference() => """
        # The `crew` object

        Crew adds `window.crew` before your scripts run. Every call returns a Promise. Errors reject with a message.

        ## Context

        `await crew.context()` returns a snapshot of what Crew knows now:

        | Key | What |
        |---|---|
        | `user` | `{accountId, name, siteUrl}`: the signed-in Jira user and the Jira site |
        | `clock` | `{state: "in" \| "out" \| "break", since, todayHours}` from the Teams time clock, or null if not set up. `todayHours`: hours worked today, every session of the day with breaks left out (still there after clocking out); it counts up while clocked in, so add the time since you read it |
        | `workHours` | `{month: "2026-12", hours}`: hours worked this month, or null until loaded |
        | `board` | `{filter: {member, group, status, type, mineOnly, unassigned, search}, issues: [issue]}`: the issues on Crew's Home board as currently filtered |
        | `statusFilters` | `[{name, statuses: [string]}]`: the custom status filters from Settings → Jira (a name for a set of Jira statuses) |
        | `focusedIssue` | the issue open in Home's side panel (the user clicked it on the board), or null |
        | `team` | `[{accountId, name, inProgress: [issue]}]`: the people Crew watches |
        | `actions` | the AI action cards (what to follow up on), as Crew's /api/actions returns them, or null |
        | `notifications` | `[{id, title, text, issueKey, at}]`: Crew's open notifications |
        | `repos` | `["C:\\path\\to\\repo"]`: the project folders configured in Crew |
        | `theme` | `{name, dark, colors: {page, text1, accent, ...}}` |
        | `window` | `{width, height, state: "normal" \| "maximized" \| "minimized" \| "compact"}` |

        An `issue` is `{key, summary, status, assignee, priority, type, url}`.

        ## Events

        `crew.on(name, handler)` / `crew.off(name, handler)`. The widget runs all the time, also while its tab is
        hidden or the window is minimized, so it gets every event as it happens.

        | Event | Payload | When |
        |---|---|---|
        | `clockIn`, `clockOut`, `break` | `clock` | the user's Teams clock changes |
        | `issueAssigned` | `{issue}` | a new issue is assigned to the user |
        | `issueChanged` | `{key, status, from, to, by}` | a watched issue changed (status, assignee, fields) |
        | `comment` | `{key, author, text, mentionsMe}` | a comment on a watched issue; mentionsMe when it replies to or @mentions the user |
        | `notification` | a notification | Crew shows a new notification |
        | `focusChanged` | issue or null | the side-panel issue changes or closes |
        | `boardChanged` | `board` | the board filter or its issues change |
        | `actionsChanged` | `actions` | new AI action cards |
        | `issueCreated` | `{key, url}` | an issue was created from Crew |
        | `polled` | `{at}` | Crew finished checking Jira |
        | `themeChanged` | `theme` | the user switched theme (the CSS variables update too) |
        | `shown`, `hidden` | none | the widget's tab was selected or left |
        | `button` | `{id, place, payload}` | the user clicked one of the widget's buttons (see Buttons below) |
        | `window` | `window` | resized, minimized, maximized, restored, or compact mode on or off |

        The page also gets the browser's normal `resize` event.

        ## Actions

        | Call | What |
        |---|---|
        | `crew.jira(method, path, body?)` | Any Jira Cloud REST call as the user, e.g. `crew.jira("GET", "/rest/api/3/search/jql?jql=assignee=currentUser()")`. Returns `{status, body}`; body is parsed JSON when it is JSON. Path starts with /rest/. This acts on the real Jira. |
        | `crew.microsoft(method, path, body?, {scope?})` | Any Microsoft Graph call as the user, through the Microsoft account they connected in Crew's Settings (no sign-in of the widget's own: never use MSAL or a popup). Returns `{status, body}` like `crew.jira`. Path starts with /v1.0/ or /beta/. The user's own access applies: a team owner or admin reads the whole team, e.g. `crew.microsoft("GET", "/v1.0/me/joinedTeams")`, then `/v1.0/teams/{id}/schedule/timeCards?$filter=clockInEvent/dateTime ge 2026-12-01T00:00:00Z` (every member's time cards with their breaks) and `/v1.0/teams/{id}/members` (their names); without access Graph answers 403 with its error, which the widget shows. It rejects (throws) when no Microsoft account is connected in Crew. Crew's account has User.Read, Team.ReadBasic.All, Schedule.ReadWrite.All, TeamMember.Read.All and User.ReadBasic.All. A 4th argument `{scope: "chat"}` uses Crew's Teams-chat permission instead (Chat.ReadWrite, ChatMessage.Send: list the user's chats, post as them), `{scope: "files"}` its OneDrive one (Files.ReadWrite.AppFolder: the user's Crew folder, e.g. a sharing link with `POST /v1.0/me/drive/special/approot:/<name>:/createLink`); Microsoft may ask the user to allow it the first time. This acts on the real Teams. |
        | `crew.shareFile(name, text, userIds)` | Puts a text file (e.g. an .html page) in the user's OneDrive, as Teams does with chat files, and lets those people (Microsoft user ids) read it. Returns `{id, url, name}`; to send it in a chat, post a message with `attachments: [{id, contentType: "reference", contentUrl: url, name}]` and `<attachment id="…"></attachment>` in its HTML. Microsoft asks the user to allow it the first time; it rejects when they don't. |
        | `crew.ask(prompt, {schema?, provider?, model?})` | Ask an AI model through Relay. Returns `{answer, json, error}`; give a JSON schema to get `json`. |
        | `crew.openIssue(key)` | Open the issue in a Crew tab. |
        | `crew.focusIssue(key)` | Show the issue in Home's side panel. |
        | `crew.clock("in" \| "out" \| "break")` | Clock in, out, or start/end a break on the Teams time clock. |
        | `crew.notify(title, text)` | Show a Windows notification from Crew. |
        | `crew.ready()` | The widget has drawn: hide Crew's loading animation. |
        | `crew.show()` | Bring the widget's own tab to the front (e.g. when one of its buttons elsewhere was clicked). |
        | `crew.comment(key, text, {files?, mentions?})` | Post a comment as the user, the way Crew does: `@handle` mentions, images shown inline, other files linked. `files`: `[{name, type, data}]`, data base64. `@handle` is the name lower-cased with only letters and digits ("Sam Astor" → `@samastor`); team members resolve on their own, add anyone else as `mentions: [{accountId, displayName}]`. Returns `{issueKey, url}`. |
        | `crew.attachment(id)` | A Jira attachment's content as a `data:` URL, for `<img src>` or download links (Jira's own file URLs need the user's login). |
        | `crew.download(id, name)` | Saves a Jira attachment in Downloads and opens it; resolves `{path, name}`. While it runs, `downloadProgress` events `{id, received, total}` come (total null if unknown). Use it for files to download (big ones too): it shows progress, a `data:` URL doesn't. |
        | `crew.jiraProjects()` | The Jira projects ("spaces") Crew is set up with, in Settings order: `[{key, name}]`. `name` is the key when Jira can't be read. |
        | `crew.reportBug({project, summary, description, labels?, files?})` | Opens Crew's New issue panel with this bug filled in (type Bug, unassigned) and brings Crew to the front; the user can edit the title, description and assignee, then presses Create. Nothing is created without that click. Resolves `{key, url}` once the issue is created, or `null` when the user cancels or starts another issue. `project`: a key from `crew.jiraProjects()`, else it rejects. `summary`: required, at most 120 characters. `description`: plain text; blank lines split paragraphs, "- " lines are bullets, a block fenced with ``` (e.g. ```json) stays a code block. `labels`: Jira labels, strings without spaces. `files`: `[{name, type, data}]`, data base64, at most 25 MB each: attached to the issue (images shown in the description, other files linked). One report per widget at a time: a second call while one is open rejects. |

        ## The icon

        `icon.svg` beside index.html is the widget's icon in Crew: on its tab, in the launcher and in Settings, from 16 to
        60 pixels, in the widget's own colour, light or dark. Draw one picture of what this widget is about, one a user
        would tell apart from other widgets' at 16 pixels: the thing itself (a lantern, a chess knight, a cloud over log
        lines), not a general sign (a gear, a star, a grid, a lightning bolt), and no words.

        - `viewBox="0 0 24 24"`, the picture between 2.5 and 21.5 and centred, using most of that room.
        - Line art: `fill="none" stroke="currentColor" stroke-width="1.6" stroke-linecap="round" stroke-linejoin="round"`
          on the `<svg>`. At most one or two small parts solid (`fill="currentColor" stroke="none"`).
        - Few shapes, and 2 units or more between lines: closer ones run together when small.
        - One colour, which Crew picks: no other colours, gradients or opacity.
        - Only `path`, `circle`, `ellipse`, `rect`, `line`, `polyline`, `polygon` and `g`, with their attributes. Crew
          refuses a file with `transform`, `style`, `class`, `text`, `defs`, `use` or `image`, and shows meta.json's glyph.

        A sticky note, for example:

        ```svg
        <svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.6" stroke-linecap="round" stroke-linejoin="round">
          <path d="M5.5 3.5h13a2 2 0 0 1 2 2V14L14 20.5H5.5a2 2 0 0 1-2-2v-13a2 2 0 0 1 2-2z"/>
          <path d="M20.5 14H16a2 2 0 0 0-2 2v4.5M7.5 8.3h9M7.5 12.3h4.5"/>
        </svg>
        ```

        ## Buttons

        `crew.buttons([{id, place, icon, label, path?, kinds?}])` puts small icon buttons on Crew's own components. `icon` is
        one Segoe Fluent Icons glyph (e.g. `"\uE768"` play, `"\uE769"` pause, `"\uE916"` stopwatch), `label` its name:
        shown as the button's text in the Inbox and the clock's menus, read out by screen readers elsewhere. `path` draws an icon of your own
        instead of the glyph: SVG path data (`d`) in a 16×16 box, filled even-odd in the button's colour (shapes
        inside shapes become holes), at most 4000 characters; keep `icon` as the fallback. `kinds` is for `inbox` buttons
        only: the notification kinds the button shows on, any of `comment` (a comment or a reply on an issue),
        `status`, `assigned`, `unassigned`, `started`, `other`; leave it out to show on every notification. At most 3
        per place. Each call replaces all of the widget's buttons: call it again to change
        them (e.g. play ↔ pause); `[]` removes them all. Set them on start: Crew keeps the last ones while the widget
        isn't running (no tab open, asleep, after a restart), and a click on one then opens the widget; the `button`
        event arrives once the page has called `crew.buttons` again.

        A click arrives as the `button` event `{id, place, payload}`, also while another tab is open. The same `id` can
        be used in several places; `place` tells them apart. `payload` depends on the place:

        | Place | Where | `payload` |
        |---|---|---|
        | `tab` | the widget's own tab, before Crew's Refresh, Edit and Uninstall | `{}` |
        | `titlebar` | the window's title bar, left of Settings; on every tab | `{tab: "home" \| "issue" \| "widget" \| "other", issue}`: the selected tab, and the issue on screen (the issue tab's, or Home's side-panel issue), or null |
        | `issue` | an issue's header, in its own tab and in Home's side panel | `{issue, view: "tab" \| "panel"}`: the issue shown there |
        | `card` | each issue row on Home's board, left of its "move to the next status" button | `{issue, hoursInStatus, stale, subtasks: {done, total} \| null}`: the row's issue and what the row shows |
        | `comments` | an issue's Comments card, left of its "write a comment" button, in the issue's tab and in Home's side panel | `{issue, view: "tab" \| "panel"}`: the issue whose comments these are |
        | `inbox` | each notification in the Inbox, next to READ (only on the `kinds` it names) | `{notification: {id, title, text, issueKey, at, kind}, issue}`: the notification, and the issue it is about or null |
        | `clock` | the clock panel's ⌄ menus, as items with their label: Clock in's (under Office / Remote) while clocked out, Clock out's while clocked in | `{state: "out" \| "in" \| "break", place: "office" \| "remote" \| null, since}`: the user's clock now; `place` is where they clocked in (null without one), or when out where Clock in would put them; `since` is when the state began, null when out |

        ```js
        crew.buttons([{ id: "log", place: "issue", icon: "\uE916", label: "Log time" }]);
        crew.on("button", b => { if (b.id === "log") logTime(b.payload.issue.key); });
        ```

        ## Theme

        CSS variables on `:root`, updated when the theme changes: `--crew-strip`, `--crew-page`, `--crew-card`,
        `--crew-card2`, `--crew-border`, `--crew-text1`, `--crew-text2`, `--crew-text3`, `--crew-accent`,
        `--crew-accent-hover`, `--crew-accent-pressed`, `--crew-accent-text`, `--crew-on-accent`, `--crew-success`,
        `--crew-warning`, `--crew-critical`, `--crew-info`, `--crew-review`. Use the page colour as the background.

        ## Folders on this PC

        The widget asks for folders itself (e.g. its own "+ Folder" button); each belongs to this widget only and is
        remembered across restarts, so the user is asked once.

        | Call | What |
        |---|---|
        | `crew.pickFolder()` | Opens the Windows folder picker. Returns `{id, name, path}`, or null if the user cancelled. |
        | `crew.folders()` | The folders this widget was given: `[{id, name, path}]`. |
        | `crew.listFiles(folderId, {extensions?})` | Every file under the folder: `[{path, folder, name, size, url}]`. `path` is relative ("Lo-fi/01 Rain.mp3"), `folder` its first subfolder ("" for files at the top), `url` loads the file (e.g. `<audio src=url>`, `<img src=url>`, `fetch(url)`). `extensions` like `["mp3","flac"]`. |
        | `crew.forgetFolder(folderId)` | Removes access. |

        ## Storage

        `crew.storage.get(key)`, `crew.storage.set(key, value)`, `crew.storage.remove(key)`, `crew.storage.keys()`: any
        JSON value, kept in a file outside the widget's code, so it survives changes to the widget, Undo and restarts.
        Use it for the widget's settings and state. `localStorage` and IndexedDB work too.

        ## Files

        The widget's own folder of files on this PC, which only it can see. Like storage, the files survive changes to the
        widget and restarts, and are deleted with it. Names use "/" between folders ("exports/2026-12.csv").
        Each file comes back as `{name, size, modified, url}`, where `url` loads it (`<img src=url>`, `<video src=url>`,
        `fetch(url)`).

        | Call | What |
        |---|---|
        | `crew.files.save(name, data)` | Writes text, or a data URL (`data:…;base64,…`) as its bytes. Replaces a file of that name. |
        | `crew.files.get(name)` | The file, or null if there is none. |
        | `crew.files.list(folder?)` | Every file (in a folder, if given). |
        | `crew.files.remove(name)` | Deletes a file or a folder of them. |
        | `crew.files.download(attachmentId, name)` | Saves a Jira attachment as `name`, sending `downloadProgress` events `{id, received, total}`. |
        | `crew.files.open(name)` | Opens it in its app. |
        | `crew.files.reveal(name)` | Shows it in File Explorer. |
        | `crew.files.export(name)` | Saves a copy in Downloads. |

        ## Git

        Reads the project folders set up in Crew (`crew.context().repos`), never any other. It only reads: nothing here
        changes a branch or a file. Branches are the remote's (named without "origin/"), as last fetched.

        | Call | What |
        |---|---|
        | `crew.git.branches(repo, {fetch?})` | `{fetched, branches: [{name, sha, at, author, subject}]}`, the newest first. `fetch: true` asks the remote for news first (seconds on a big project; `fetched` is false when it couldn't, and the branches are as they were). |
        | `crew.git.log(repo, {on, missingFrom?, limit?})` | The newest commits on the branch `on`: `[{sha, parents, at, author, subject, body, applied}]`. With `missingFrom`, only those that branch doesn't have; `applied` marks one it does have under another id (a cherry-pick). At most 1000. |

        ## Terminals

        Runs a command on this PC in a Crew Terminal tab, as the user: to start a local server or a script the widget
        works with. The first time, Crew shows the user the exact command and folder and asks; a yes is remembered for
        that command in that folder. Run one only when the user clicks something, never by itself. The tab keeps the
        output; closing it (or quitting Crew) ends the program.

        | Call | What |
        |---|---|
        | `crew.terminal.run(command, {folder?, title?, id?, show?})` | Starts it and returns `{id, title, running, exitCode}`, or null when the user said no. `folder`: a full path (the user's folder when left out). `title`: the tab's name (the widget's when left out). `id`: one of this widget's terminals, to run it there again (what still runs in it ends first) instead of in a new tab. `show: true` goes to the tab; else the widget stays in front. |
        | `crew.terminal.list()` | The widget's terminals still open: `[{id, title, running, exitCode}]`. Read it when the page starts: they outlive it. |
        | `crew.terminal.show(id)` | Goes to the terminal's tab. False when it was closed. |

        When a program ends or its tab is closed, a running widget gets the `terminalEnded` event `{id, exitCode}`
        (`exitCode` null when the tab was closed).

        ## Reminders

        Notifications at a time, kept by Crew: they fire while the widget's page sleeps or its tab is closed, and one
        missed while Crew was closed fires when it starts (unless its `until` has passed). A click on the notification opens the widget. Each widget has
        its own ids; setting an id again moves that reminder. Set them from the widget's own data each time it starts
        (and remove the ones it no longer has), since only the widget knows which are still wanted. A page asleep sets
        nothing, so set repeating ones days ahead, each with an `until`.

        | Call | What |
        |---|---|
        | `crew.reminders.set(id, {at, title, text?, until?, stay?})` | Shows `title` and `text` as a Windows notification at `at` (a Date, `Date.now() + ms`, or an ISO date). Returns `{id, at, title, text, until, stay}` (times in ms). A time already past fires within 15 seconds. `until`: a time after `at` from which it's out of date and never shown. `stay: true` keeps it on screen until dismissed. |
        | `crew.reminders.remove(id)` | Cancels it. True if there was one. |
        | `crew.reminders.list()` | The widget's reminders still to come, soonest first. |

        When one fires, a running widget gets the `reminder` event `{id, title, text, at}`.

        ## Cloud storage

        The widget's own folder in the user's OneDrive (Crew's private folder there, which only this user can see). Unlike
        `crew.storage` and `crew.files`, which stay on this PC, it follows the user to every PC they use Crew on, and the
        same gallery widget finds the same files there. Any kind of file: text, JSON, images, PDFs, zips. Names use "/"
        between folders ("notes/2026-12.json"); folders are made as needed. It needs the user's Microsoft account
        connected and OneDrive storage allowed (Settings → Microsoft): until then every call except `status` rejects
        with what to do, so check `crew.cloud.status()` first and keep working locally (`crew.storage`) when it isn't
        ready. Calls go over the internet: save after a pause in typing or on a button, not on every keystroke.
        Each file comes back as `{name, size, modified, type, etag, folder}` (`folder`: true for a folder).

        | Call | What |
        |---|---|
        | `crew.cloud.status()` | `{ready, folder, error}`: `ready` when the widget can use it, `folder` its place in OneDrive, `error` what the user has to do. |
        | `crew.cloud.save(name, data, {etag}?)` | Writes text, an object or array (as JSON), a Blob, File, ArrayBuffer or typed array, or a data URL. Replaces a file of that name; up to 100 MB. With `etag` (from an earlier get, read or save), saves only if nobody changed it since, else rejects: read it again and merge. |
        | `crew.cloud.read(name, as?)` | The file's content, or null if there is none. `as`: "text" (default), "json", "blob", "bytes" (Uint8Array) or "dataUrl" (for `<img src>`). |
        | `crew.cloud.get(name)` | The file's details (no content), or null. |
        | `crew.cloud.list(folder?)` | What a folder holds, files and folders, one level (the widget's top folder when none). |
        | `crew.cloud.remove(name)` | Deletes a file or a folder with everything in it (to the user's OneDrive recycle bin). True if there was one. |

        ## The team's shared store

        Values every teammate with this gallery widget sees, online, on Crew's own server: scores, shared boards, game
        progress. Everyone on the team can read, change and delete them, so never put secrets or private data there,
        and give each person their own names ("players/<accountId>", from `crew.context()`), written only by them: two
        people saving one name overwrite each other, the last one wins. A widget sees only its own names. Up to 16 MB a
        value. It needs the team store set up (Settings → Jira → Team store): check `crew.kv.status()` first, and keep
        working locally (`crew.storage`) when it isn't ready. Save after a pause, not on every click or frame.

        | Call | What |
        |---|---|
        | `crew.kv.status()` | `{ready, error}`: `error` is what the user has to do. |
        | `crew.kv.get(name, as?)` | The value, or null if there is none. `as`: "json" (default), "text", "blob", "bytes" or "dataUrl". |
        | `crew.kv.set(name, value, {ttl}?)` | Saves an object or array (as JSON), text, or a Blob, ArrayBuffer or typed array. Read text back with "text". `ttl`: seconds until it expires (never, when left out). |
        | `crew.kv.remove(name)` | Deletes it. True if there was one. |
        | `crew.kv.list(prefix?)` | The names starting with `prefix`, at most 5000. |
        | `crew.kv.watch(prefix, fn)` | Calls `fn({kind, name})` as names starting with `prefix` change on any PC: "put" (read it for the new value), "delete", "expire", and "ready" or "reset" (load everything again). Resolves to a function that stops it. |
        """;
}
