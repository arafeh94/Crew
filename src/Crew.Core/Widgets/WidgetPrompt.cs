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
        - Don't ask questions: make sensible choices and build it. Reply with one line saying what you built or changed.
        """;

    public static string First(string request) => Preamble + "\nBuild this widget:\n" + request.Trim();

    public static string Edit(string request) => "Change the widget in this folder: " + request.Trim();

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
        | `clock` | `{state: "in" \| "out" \| "break", since, todayHours}` from the Teams time clock, or null if not set up |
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
        | `tabButton` | `{id}` | the user clicked one of the widget's tab buttons (see `crew.tabButtons`) |
        | `window` | `window` | resized, minimized, maximized, restored, or compact mode on or off |

        The page also gets the browser's normal `resize` event.

        ## Actions

        | Call | What |
        |---|---|
        | `crew.jira(method, path, body?)` | Any Jira Cloud REST call as the user, e.g. `crew.jira("GET", "/rest/api/3/search/jql?jql=assignee=currentUser()")`. Returns `{status, body}`; body is parsed JSON when it is JSON. Path starts with /rest/. This acts on the real Jira. |
        | `crew.ask(prompt, {schema?, provider?, model?})` | Ask an AI model through Relay. Returns `{answer, json, error}`; give a JSON schema to get `json`. |
        | `crew.openIssue(key)` | Open the issue in a Crew tab. |
        | `crew.focusIssue(key)` | Show the issue in Home's side panel. |
        | `crew.clock("in" \| "out" \| "break")` | Clock in, out, or start/end a break on the Teams time clock. |
        | `crew.notify(title, text)` | Show a Windows notification from Crew. |
        | `crew.ready()` | The widget has drawn: hide Crew's loading animation. |
        | `crew.comment(key, text, {files?, mentions?})` | Post a comment as the user, the way Crew does: `@handle` mentions, images shown inline, other files linked. `files`: `[{name, type, data}]`, data base64. `@handle` is the name lower-cased with only letters and digits ("Sam Astor" → `@samastor`); team members resolve on their own, add anyone else as `mentions: [{accountId, displayName}]`. Returns `{issueKey, url}`. |
        | `crew.attachment(id)` | A Jira attachment's content as a `data:` URL, for `<img src>` or download links (Jira's own file URLs need the user's login). |
        | `crew.tabButtons([{id, icon, label}])` | Put up to 3 small buttons on the widget's own tab, before Crew's Refresh, Edit and Uninstall: `icon` is one Segoe Fluent Icons glyph (e.g. `"\uE768"` play, `"\uE769"` pause), `label` its name for screen readers. Clicks arrive as the `tabButton` event with the button's `id`, even while another tab is open. Call it again to change them (e.g. play ↔ pause); `[]` removes them. They reset when the page reloads. |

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
        """;
}
