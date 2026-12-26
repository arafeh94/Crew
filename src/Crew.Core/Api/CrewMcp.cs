using System.Collections.Specialized;
using System.ComponentModel;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using Crew.Core.Browser;

namespace Crew.Core.Api;

/// <summary>What Crew's agent tools need from the running app, beyond the local API's.</summary>
public interface ICrewMcpHost : ICrewApiHost
{
    Jira.IJiraClient Jira { get; }

    // The Diff viewer: asked from a Crew terminal (terminal: its id, see CrewMcp.HandlePostAsync), it shows over that
    // terminal; otherwise in a Diff tab.

    /// <summary>The Diff viewer for the issue's branches. An error to show the agent, or null.</summary>
    Task<string?> OpenDiffAsync(string issueKey, string? terminal, CancellationToken ct);

    /// <summary>The Diff viewer for one pull request. An error, or null.</summary>
    Task<string?> OpenPrDiffAsync(string repo, int number, string? terminal, CancellationToken ct);
    /// <summary>Two branches of a repo in the Diff viewer, no pull request needed (base: the branch it left, when null).</summary>
    Task<string?> OpenCompareAsync(string repo, string branch, string? baseBranch, string? terminal, CancellationToken ct);

    /// <summary>The tab open in Crew's main area (when that is a terminal, the last other one) and what it shows.</summary>
    Task<CrewTab> CurrentTabAsync(CancellationToken ct);

    /// <summary>Opens inbox, pull_requests, reports or settings. False: no such page.</summary>
    bool OpenTab(string name);

    /// <summary>Pull requests of one project (folder or name) or all of them, in a state (open, closed, merged, all).</summary>
    Task<object> PullRequestsAsync(string? repo, string state, CancellationToken ct);

    /// <summary>Merges on GitHub (merge, squash, rebase), then Crew's usual follow-up. What happened, for the agent.</summary>
    Task<string> MergePrAsync(string repo, int number, string method, CancellationToken ct);

    /// <summary>A project's run settings (project_run): read, or set then read. JSON-able, or an error string.</summary>
    Task<object> ProjectRunAsync(Projects.ProjectRunCall call, CancellationToken ct);
    /// <summary>The terminals open in Crew (▶ runs, commands, agents' terminals), each with its project.</summary>
    IReadOnlyList<Terminal.TerminalInfo> Terminals();
    /// <summary>The end of a terminal's output as plain text (about <paramref name="chars"/> characters); null when it's gone.</summary>
    string? TerminalTail(string id, int chars);

    /// <summary>
    /// The database a project's .sql file runs on (its run configuration; no file: the project's one used last): where it is,
    /// and its tables. An error to show the agent when there is none or it couldn't be read.
    /// </summary>
    Task<(string? Where, Sql.SqlSchemaInfo? Schema, string? Error)> DatabaseAsync(string project, string? file, CancellationToken ct);

    /// <summary>The file handlers installed from the Marketplace, for their skills (get_file_skill).</summary>
    IReadOnlyList<Handlers.FileHandler> InstalledHandlers { get; }

    /// <summary>Carries out one action in Crew's Browser tab (opened when needed): the tool "browser".</summary>
    Task<Browser.BrowserReply> BrowserAsync(Browser.BrowserCall call, CancellationToken ct);
}

/// <summary>
/// The tab the user has open in Crew, for current_tab. Kind: issue, diff, terminal, widget, board, settings, page.
/// Place: "main" (the tab area) or "bottom" (the bottom panel). Text: what it shows (a diff's changes, a terminal's
/// screen, a page's text), cut at a limit (Cut). Settings never give their text.
/// </summary>
public sealed record CrewTab(string Kind, string Title, string Place, string? IssueKey = null, string? Text = null, bool Cut = false, object? Details = null);

/// <summary>
/// Crew's tools for agents, served as MCP at /mcp on the local API (ApiServer), for the agents Crew starts. 30 tools,
/// kept few on purpose (each one's schema costs context in every session; a new need is an option on a tool before it
/// is a tool): show in Crew, Jira read and write (full rights, as the user Crew signs in as; history, workflow, many
/// issues at once), what Crew knows, pull requests. A failure answers with its own text (Jira's words), not the SDK's
/// "An error occurred invoking". Stateless: each POST gets its own server.
/// </summary>
public sealed class CrewMcp(ICrewMcpHost host, CrewApi api)
{
    public const string Instructions =
        "Crew is the user's Jira and git companion app, running on this PC. Use these tools instead of printing or " +
        "describing things the user would rather see in Crew: open_issue to show an issue, open_diff to show code changes " +
        "(an issue's branches or a pull request) in Crew's Diff viewer instead of printing a diff, open_tab for Crew's pages. " +
        "Jira tools act as the user, with their full rights (they can edit and delete): use the Jira tools here rather than " +
        "a browser or curl. projects lists the user's projects (their code folders, where the work happens, and the Jira " +
        "projects Crew watches); board, activity and team are what Crew already knows about the team, without a Jira search. " +
        "current_tab is what the user has open in Crew: use it when they say \"this issue\", \"this tab\" or \"what I'm looking at\". " +
        "browser drives Crew's own browser, which the user watches: open their app (a dev server's address), click and type, read its " +
        "console and network (bodies too), run and inject scripts, mock requests, set cookies and storage, emulate devices, take screenshots. " +
        "Use it to test and debug web pages instead of guessing; tabs lists its pages (a project's run is one). " +
        "terminal_output reads a project's terminals in Crew: its ▶ run's server log (requests, errors, stack traces), to debug the backend. " +
        "Run from a Crew terminal, open_diff shows the diff over that terminal; the user closes it to come back.";

    /// <summary>
    /// The Crew terminal whose agent sent the request being answered (its X-Crew-Terminal header), or null. Set for
    /// each request by <see cref="HandlePostAsync"/> before its server starts, so the tools run inside it.
    /// </summary>
    private static readonly AsyncLocal<string?> CallerTerminal = new();

    private McpServerOptions? _options;
    private readonly Jira.ProjectNames _jiraNames = new(() => host.Jira);

    private McpServerOptions Options => _options ??= new McpServerOptions
    {
        ServerInfo = new Implementation { Name = "crew", Version = "1" },
        ServerInstructions = Instructions,
        ToolCollection = [.. Tools()],
    };

    // ---- The entry point (/mcp/entry) ---------------------------------------------------------------------------
    // Three small tools instead of every tool's description and arguments in the agent's context: it finds the tool it
    // needs, reads that one's arguments, and calls it. A call goes through the same tools as /mcp.

    private const string EntryStart =
        "Crew is the user's Jira and git companion app, running on this PC. Its tools load when you need them: " +
        "crew_find_tools (a few words: the tools that fit, each with one line), crew_describe_tool (one tool's description " +
        "and arguments), crew_call_tool (runs it with those arguments). They cover: Jira (search, read, create, edit, " +
        "comment, attach files, move, assign issues), the team's board and activity, the user's projects and pull requests (list, merge), " +
        "what the user has open in Crew, showing an issue or a diff in Crew, a file kind's skill, each project's run " +
        "settings (what ▶ runs, tests, commands), each project's terminals (a ▶ run's server log), its database's tables and columns, and Crew's own browser, which the user watches: open their app, click, " +
        "type, read its console and network, run scripts, set cookies, take screenshots. Use them instead of guessing. " +
        "crew_find_tools shows each tool's " +
        "arguments (? marks optional ones), so call it with crew_call_tool at once; describe only when an argument's meaning isn't clear.";

    public static readonly string EntryInstructions = EntryStart +
        " browser, terminal_output, database_schema and the usual Jira tools (search_issues, get_issue, create_issue, open_issue, " +
        "attach_files) are here as they are: call them directly, without finding them first.";

    /// <summary>The entry point's tool names (for tests).</summary>
    public static readonly IReadOnlyList<string> EntryToolNames = ["crew_find_tools", "crew_describe_tool", "crew_call_tool"];

    /// <summary>
    /// The tools the entry offers as they are, beside the three: the ones an agent in Ask Claude uses again and again,
    /// where a find and a describe before every call cost a whole round trip each (the conversation sent again).
    /// </summary>
    public static readonly IReadOnlyList<string> DirectTools =
        ["browser", "terminal_output", "database_schema", "search_issues", "get_issue", "create_issue", "open_issue", "attach_files"];

    /// <summary>
    /// The tools that only read (/mcp/entry/read, for an agent in a read-only mode): Jira reads, what Crew knows, pull
    /// requests, the open tab, file skills. Not the browser (a click can submit a form), nor anything that edits or opens.
    /// </summary>
    public static readonly IReadOnlySet<string> ReadTools = new HashSet<string>(StringComparer.Ordinal)
    {
        "search_issues", "get_issue", "get_changelog", "get_workflow", "get_transitions", "get_editable_fields",
        "team", "board", "activity", "projects", "list_prs", "current_tab", "get_file_skill", "terminal_output", "database_schema",
    };

    private McpServerOptions? _entryOptions, _readEntryOptions;

    private McpServerOptions EntryOptions(bool readOnly) => readOnly
        ? _readEntryOptions ??= new McpServerOptions
        {
            ServerInfo = new Implementation { Name = "crew", Version = "1" },
            ServerInstructions = EntryStart + " Here you can only read: tools that change things aren't offered.",
            ToolCollection = [.. EntryTools(true)],
        }
        : _entryOptions ??= new McpServerOptions
        {
            ServerInfo = new Implementation { Name = "crew", Version = "1" },
            ServerInstructions = EntryInstructions,
            ToolCollection = [.. EntryTools(false)],
        };

    private IEnumerable<McpServerTool> EntryTools(bool readOnly)
    {
        yield return Tool("crew_find_tools", "Crew's tools that fit a few words (empty: all of them), each with one line. Then " +
            "crew_describe_tool for one's arguments.",
            ([Description("Words for what you want to do: \"jira comment\", \"browser console\", \"run settings\"")] string? query = null) => FindTools(query, readOnly));
        yield return Tool("crew_describe_tool", "One Crew tool: what it does and its arguments (a JSON schema), for crew_call_tool.",
            ([Description("The tool's name, from crew_find_tools")] string name) => DescribeTool(name, readOnly));
        yield return Tool("crew_call_tool", "Runs one Crew tool with its arguments (see crew_describe_tool) and returns what it returns.",
            async ([Description("The tool's name")] string name,
                   [Description("Its arguments, as an object")] JsonElement? arguments = null,
                   CancellationToken ct = default) => await CallToolAsync(name, arguments, readOnly, ct));
        // A read-only agent is let use the three above and no other: a tool offered beside them would only be refused.
        if (readOnly) yield break;
        foreach (var direct in Options.ToolCollection!.Where(t => DirectTools.Contains(t.ProtocolTool.Name)))
            yield return direct;
    }

    /// <summary>A tool's arguments in one line ("action, url?, tab?"): with them, crew_call_tool needs no describe first.</summary>
    private static string ArgsOf(Tool t)
    {
        if (t.InputSchema.ValueKind != JsonValueKind.Object || !t.InputSchema.TryGetProperty("properties", out var props) || props.ValueKind != JsonValueKind.Object)
            return "";
        var required = t.InputSchema.TryGetProperty("required", out var r) && r.ValueKind == JsonValueKind.Array
            ? r.EnumerateArray().Select(x => x.GetString()).ToHashSet() : [];
        return string.Join(", ", props.EnumerateObject().Select(p => p.Name + (required.Contains(p.Name) ? "" : "?")));
    }

    private McpServerTool? Find(string name, bool readOnly) =>
        Options.ToolCollection!.FirstOrDefault(t => string.Equals(t.ProtocolTool.Name, name.Trim(), StringComparison.OrdinalIgnoreCase)
            && (!readOnly || ReadTools.Contains(t.ProtocolTool.Name)));

    private static string NoTool(string name, bool readOnly) =>
        readOnly ? $"No Crew tool {name} here: this agent can only read. crew_find_tools lists what it can use."
                 : $"No Crew tool {name}. crew_find_tools lists them.";

    /// <summary>The tools whose name or description has the words (the most matches first); every tool for none.</summary>
    internal string FindTools(string? query, bool readOnly = false)
    {
        static string FirstLine(string? d)
        {
            var text = (d ?? "").Trim();
            var end = text.IndexOf(". ", StringComparison.Ordinal);
            return end > 0 ? text[..(end + 1)] : text;
        }
        var words = (query ?? "").ToLowerInvariant().Split([' ', ',', '_', '-'], StringSplitOptions.RemoveEmptyEntries);
        var tools = Options.ToolCollection!.Select(t => t.ProtocolTool).Where(t => !readOnly || ReadTools.Contains(t.Name))
            .Select(t => (Tool: t, Score: words.Sum(w => t.Name.Contains(w, StringComparison.OrdinalIgnoreCase) ? 2
                : (t.Description ?? "").Contains(w, StringComparison.OrdinalIgnoreCase) ? 1 : 0)))
            .Where(x => words.Length == 0 || x.Score > 0)
            .OrderByDescending(x => x.Score)
            .ToList();
        if (tools.Count == 0) return $"No Crew tool fits \"{query}\". Every tool:\n" + FindTools(null, readOnly);
        return string.Join("\n", tools.Select(x => $"{x.Tool.Name}({ArgsOf(x.Tool)}): {FirstLine(x.Tool.Description)}"));
    }

    internal string DescribeTool(string name, bool readOnly = false)
    {
        if (Find(name, readOnly) is not { } tool) return NoTool(name, readOnly);
        var t = tool.ProtocolTool;
        return $"{t.Name}: {t.Description}\n\nArguments (JSON schema):\n{JsonSerializer.Serialize(t.InputSchema)}";
    }

    /// <summary>The arguments as an object: models also send them as a JSON string, which used to run the tool with none.</summary>
    private static JsonElement ArgumentsOf(string name, JsonElement? given)
    {
        if (given is { ValueKind: JsonValueKind.Object } o) return o;
        if (given is { ValueKind: JsonValueKind.String } s && s.GetString() is { } text && text.Trim().Length > 0)
        {
            try
            {
                using var doc = JsonDocument.Parse(text);
                if (doc.RootElement.ValueKind == JsonValueKind.Object) return doc.RootElement.Clone();
            }
            catch (JsonException) { }
            throw new McpException($"{name}: arguments must be an object, like {{\"key\": \"PROJ-1\"}}.");
        }
        return JsonDocument.Parse("{}").RootElement;
    }

    /// <summary>Every tool in one line each, for a prompt (Ask Crew); the ones that only read are marked.</summary>
    public string ToolLines(int chars = 170) => string.Join("\n", FindTools(null).Split('\n')
        .Select(l => (ReadTools.Contains(l.Split('(')[0]) ? "[reads] " : "") + (l.Length <= chars ? l : l[..chars] + "\u2026")));

    /// <summary>A tool's description and arguments, in full.</summary>
    public string ToolHelp(string name) => DescribeTool(name);

    public bool HasTool(string name) => Find(name, false) is not null;

    /// <summary>Runs a tool from inside Crew and gives its words. Throws with what the tool said when it failed.</summary>
    /// <param name="readOnly">Refuses any tool that isn't in <see cref="ReadTools"/>.</param>
    public async Task<string> RunToolAsync(string name, string arguments, bool readOnly, CancellationToken ct)
    {
        using var args = JsonDocument.Parse(string.IsNullOrWhiteSpace(arguments) ? "{}" : arguments);
        var result = await CallToolAsync(name, args.RootElement.Clone(), readOnly, ct);
        var text = string.Join("\n", result.Content.Select(c => c is TextContentBlock t ? t.Text : $"({c.Type})"));
        return result.IsError == true ? throw new InvalidOperationException(text) : text;
    }

    /// <summary>Runs a tool through the full server, as a tools/call to /mcp would, and hands back its result.</summary>
    private async Task<CallToolResult> CallToolAsync(string name, JsonElement? arguments, bool readOnly, CancellationToken ct)
    {
        if (Find(name, readOnly) is not { } tool) throw new McpException(NoTool(name, readOnly));
        var args = ArgumentsOf(name, arguments);
        var request = JsonSerializer.Serialize(new
        {
            jsonrpc = "2.0", id = 1, method = "tools/call",
            @params = new { name = tool.ProtocolTool.Name, arguments = args },
        });
        var message = JsonSerializer.Deserialize<JsonRpcMessage>(request, McpJsonUtilities.DefaultOptions)!;
        using var output = new MemoryStream();
        await HandlePostAsync(message, output, ct, CallerTerminal.Value);
        var data = System.Text.Encoding.UTF8.GetString(output.ToArray()).Split('\n')
            .Select(l => l.TrimEnd('\r')).LastOrDefault(l => l.StartsWith("data:", StringComparison.Ordinal));
        if (data is null) throw new McpException($"{name} gave no answer.");
        using var doc = JsonDocument.Parse(data[5..].Trim());
        if (doc.RootElement.TryGetProperty("error", out var error))
            throw new McpException(error.TryGetProperty("message", out var m) ? m.GetString() ?? "failed" : "failed");
        return doc.RootElement.GetProperty("result").Deserialize<CallToolResult>(McpJsonUtilities.DefaultOptions)
            ?? throw new McpException($"{name} gave no answer.");
    }

    /// <summary>Answers one POSTed JSON-RPC message into <paramref name="response"/> (SSE). False: nothing to answer (202).</summary>
    /// <param name="terminal">The Crew terminal that asked (its id), or null.</param>
    /// <param name="entry">The entry point's three tools (/mcp/entry), not every tool.</param>
    /// <param name="readOnly">With <paramref name="entry"/>: only <see cref="ReadTools"/> (/mcp/entry/read).</param>
    public async Task<bool> HandlePostAsync(JsonRpcMessage message, Stream response, CancellationToken ct, string? terminal = null, bool entry = false, bool readOnly = false)
    {
        CallerTerminal.Value = string.IsNullOrWhiteSpace(terminal) ? null : terminal.Trim();
        var transport = new StreamableHttpServerTransport(NullLoggerFactory.Instance) { Stateless = true };
        await using var server = McpServer.Create(transport, entry ? EntryOptions(readOnly) : Options, NullLoggerFactory.Instance);
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var run = server.RunAsync(stop.Token);
        try { return await transport.HandlePostRequestAsync(message, response, ct); }
        finally
        {
            stop.Cancel();
            try { await run; } catch (OperationCanceledException) { }
            await transport.DisposeAsync();
        }
    }

    /// <summary>The tool names, in order (for tests and docs).</summary>
    public IReadOnlyList<string> ToolNames => [.. Tools().Select(t => t.ProtocolTool.Name)];

    private static McpServerTool Tool(string name, string description, Delegate run) =>
        new SaysWhy(McpServerTool.Create(run, new McpServerToolCreateOptions { Name = name, Description = description }));

    /// <summary>
    /// A tool whose failure tells the agent why (Jira's error text, a missing argument): the SDK answers any other
    /// exception with only "An error occurred invoking 'tool'", which left agents guessing.
    /// </summary>
    private sealed class SaysWhy(McpServerTool inner) : DelegatingMcpServerTool(inner)
    {
        public override async ValueTask<CallToolResult> InvokeAsync(RequestContext<CallToolRequestParams> request, CancellationToken cancellationToken = default)
        {
            try { return await base.InvokeAsync(request, cancellationToken); }
            catch (Exception ex) when (ex is not OperationCanceledException and not ModelContextProtocol.McpException)
            {
                throw new ModelContextProtocol.McpException(ex.Message, ex);
            }
        }
    }

    private IEnumerable<McpServerTool> Tools()
    {
        var jira = () => host.Jira;
        string Key(string key) => key.Trim().ToUpperInvariant();

        // Show in Crew
        yield return Tool("open_issue", "Open a Jira issue in a Crew tab (Crew comes to the front).",
            ([Description("Issue key, e.g. PROJ-12")] string key) => { host.OpenIssue(Key(key)); return "opened " + Key(key); });
        yield return Tool("open_diff", "Show code changes in Crew's Diff viewer, in the side panel of the Pull Requests tab (its Open in tab makes it a tab): an issue's branches (issue_key), one pull request (repo and pr), " +
            "or any two branches, no pull request needed (repo, branch and base: what branch adds since it left base, as a PR from branch into base would show).",
            async ([Description("Issue key: shows its branches")] string? issue_key = null,
                   [Description("Project folder or repo name, with pr or branch")] string? repo = null,
                   [Description("Pull request number, with repo")] int? pr = null,
                   [Description("Branch to show, with repo (e.g. uat)")] string? branch = null,
                   [Description("Branch it's compared with (e.g. app); default: the base branch it left")] string? @base = null,
                   CancellationToken ct = default) =>
            {
                var term = CallerTerminal.Value;
                var where = term is null ? "" : " over this terminal";
                if (pr is { } n && repo is { Length: > 0 } r) return await host.OpenPrDiffAsync(r, n, term, ct) ?? $"opened #{n}{where}";
                if (branch is { Length: > 0 } br && repo is { Length: > 0 } rb)
                    return await host.OpenCompareAsync(rb, br, string.IsNullOrWhiteSpace(@base) ? null : @base.Trim(), term, ct) ?? $"opened {@base ?? "its base"} ← {br}{where}";
                if (issue_key is { Length: > 0 } k) return await host.OpenDiffAsync(Key(k), term, ct) ?? "opened the diff of " + Key(k) + where;
                return "Give issue_key, repo and pr, or repo and branch (and base).";
            });
        yield return Tool("open_tab", "Open one of Crew's pages: inbox, pull_requests, git, reports, settings or browser.",
            ([Description("inbox, pull_requests, git, reports, settings or browser")] string name) => host.OpenTab(name) ? "opened " + name : $"No page {name}: inbox, pull_requests, git, reports, settings or browser.");
        yield return Tool("get_file_skill", "How to read, create or change a kind of file, from the Crew file handler that " +
            "takes it (FigCraft designs, the SQL viewer's database …). Read it before making or editing such a file: a format guessed " +
            "from the name won't open in Crew. With no file: the kinds that have a skill.",
            ([Description("A file's name or path, an extension (.figcraft) or a handler's name; leave out to list them")] string? file = null) =>
            {
                var installed = host.InstalledHandlers;
                if (file is not { Length: > 0 })
                {
                    var all = Handlers.FileSkills.List(installed);
                    return all.Count == 0 ? "No installed file handler has a skill."
                        : string.Join("\n", all.Select(s => $"{s.Name}: {string.Join(", ", s.Takes)}"));
                }
                if (Handlers.FileSkills.Find(installed, file) is not { } skill)
                    return $"No installed file handler has a skill for {file}. Kinds with one: " +
                        (string.Join(", ", Handlers.FileSkills.List(installed).Select(s => s.Name)) is { Length: > 0 } names ? names : "none");
                return Handlers.FileSkills.Text(skill) is { } text ? $"{skill.Name} ({string.Join(", ", skill.Takes)}):\n\n{text}" : $"{skill.Name}'s skill couldn't be read.";
            });
        yield return Tool("browser", "Crew's browser: a real Chromium in Crew the developer sees, with a profile kept between runs " +
            "(cookies, storage, IndexedDB, sign-ins), in tabs: Crew's Browser tabs, and a project's run (▶) beside the Git tab's files. Use it " +
            "to open, test and debug their app (a dev server's localhost address) and to do anything a person can. Every action takes tab (t2; " +
            "default: the one in front); a reply says when a tab, a dialog or errors appeared. Elements (target, to): a ref from snapshot (e12), " +
            "a CSS selector, or text=Label. action: " +
            "open (url) · snapshot (address, title, the elements in view with refs, text; take one before acting, again only when the page changed; full: every element) · click, double_click, right_click " +
            "(target, or x and y; key holds Shift/Control) · type (target, text: replaces; submit: Enter) · press (key: Enter, Control+A…) · " +
            "select (target, value: an option's value or label) · check, uncheck (target) · upload (target, files: paths) · drag (target, to) · " +
            "scroll (y px, negative up) · hover (target) · wait (target to appear, text on the page, url to contain, idle: network quiet, " +
            "else ms; up to 30 s) · find (text: count, scroll to it) · eval (script: JavaScript in the page, awaited; returns JSON) · inspect " +
            "(target: attributes, box, computed styles, HTML; name: styles, comma separated) · console (levels, places, stacks; text: filter; " +
            "clear) · network (requests with ids, status, time, size; full: false only failures; text: filter by address; clear) · request " +
            "(id: headers both ways, the body sent and the response's) · route (url pattern with *; block: true, or status/body/headers to " +
            "answer it yourself, or headers alone to add to the request; returns its id) · unroute (id; none: all) · routes · add_script " +
            "(script: runs first in every new document of the tab; returns its id) · remove_script (id; none: all) · storage (name: a key; " +
            "session: sessionStorage) · set_storage (name, value; no value removes) · cookies (url or domain) · set_cookie (name, value, " +
            "url or domain, path, http_only, secure, expires: Unix s) · delete_cookies (name, url or domain; none: all) · clear_storage (url's " +
            "origin: all its data) · dialog (accept: true or false, text: a prompt's answer) · emulate (options: {device: iphone|pixel|ipad…, " +
            "width, height, scale, mobile, touch, user_agent, color_scheme: dark|light, reduced_motion, media: print, timezone, locale, " +
            "geolocation: {latitude, longitude}, network: offline|slow-3g|fast-3g|4g|none, cpu: 4, reset: true}; none: what's on) · " +
            "performance (timings, paints, slow resources, heap) · downloads · screenshot (full: whole page; target: one element; you " +
            "see it in the reply, and its PNG's path is there too) · tabs · new_tab (url) · switch_tab (tab) · close_tab (tab) · back · forward · reload · devtools.",
            async ([Description(BrowserCall.Actions)] string action,
                   [Description("The tab to act on (t2, from tabs); default: the one in front")] string? tab = null,
                   [Description("open, new_tab, cookies…: the address; route: a pattern (* any); wait: text the address should contain")] string? url = null,
                   [Description("The element: a ref from snapshot (e12), a CSS selector, or text=Label")] string? target = null,
                   [Description("drag: where to drop it (as target)")] string? to = null,
                   [Description("click at a point of the page (CSS pixels), with y")] double? x = null,
                   [Description("click at a point, with x; scroll: pixels down (negative: up)")] double? y = null,
                   [Description("type: the text; wait, find: text on the page; console, network: a filter; dialog: a prompt's answer")] string? text = null,
                   [Description("press: a key or a chord (Enter, Control+A); click: a modifier to hold")] string? key = null,
                   [Description("eval, add_script: JavaScript")] string? script = null,
                   [Description("type: press Enter after")] bool submit = false,
                   [Description("wait: milliseconds (or the longest to wait for a target, text, url or idle)")] int? ms = null,
                   [Description("cookie or storage key; inspect: style names, comma separated")] string? name = null,
                   [Description("set_cookie, set_storage: the value; select: the option")] string? value = null,
                   [Description("cookies, set_cookie, delete_cookies: the domain")] string? domain = null,
                   [Description("set_cookie: its path (default /)")] string? path = null,
                   [Description("set_cookie: HttpOnly")] bool http_only = false,
                   [Description("set_cookie: Secure")] bool secure = false,
                   [Description("set_cookie: when it expires, Unix seconds (default: the session)")] double? expires = null,
                   [Description("console, network: empty it after reading")] bool clear = false,
                   [Description("screenshot: the whole page; network: every request, not only failures (default true)")] bool? full = null,
                   [Description("request: a request's id; unroute, remove_script: a route's or script's id")] string? id = null,
                   [Description("upload: the files' full paths")] string[]? files = null,
                   [Description("dialog: true accepts (OK), false dismisses (Cancel)")] bool? accept = null,
                   [Description("route: the HTTP status to answer with")] int? status = null,
                   [Description("route: the body to answer with")] string? body = null,
                   [Description("route: headers, {\"name\": \"value\"}: the answer's, or added to the request when it isn't answered")] JsonElement? headers = null,
                   [Description("route: fail the requests")] bool block = false,
                   [Description("emulate: what to pretend, e.g. {\"device\": \"iphone\", \"color_scheme\": \"dark\"}")] JsonElement? options = null,
                   [Description("storage, set_storage: sessionStorage instead of localStorage")] bool session = false,
                   [Description("wait: until the network is quiet")] bool idle = false,
                   CancellationToken ct = default) =>
            {
                var act = action.Trim().ToLowerInvariant();
                var call = new BrowserCall(act)
                {
                    Tab = tab, Url = url, Target = target, To = to, X = x, Y = y, Text = text, Key = key, Script = script, Submit = submit, Ms = ms,
                    Name = name, Value = value, Domain = domain, Path = path, HttpOnly = http_only, Secure = secure, Expires = expires, Clear = clear,
                    Full = full ?? act == "network", Id = id, Files = files, Accept = accept, Status = status, Body = body, Headers = headers,
                    Block = block, Options = options, Session = session, Idle = idle,
                };
                var reply = await host.BrowserAsync(call, ct);
                var said = reply.Image is not { } png ? reply.Text
                    : reply.Picture is null ? $"{reply.Text}\nScreenshot: {png} (too long a page to show here: read the file, or screenshot one element)"
                    : $"{reply.Text}\nScreenshot: {png}";
                var content = new List<ContentBlock> { new TextContentBlock { Text = said } };
                if (reply.Picture is { } picture) content.Add(ImageContentBlock.FromBytes(picture, "image/jpeg"));
                return new CallToolResult { Content = content };
            });
        yield return Tool("current_tab", "What the user has open in Crew: the tab in its main area (above the bottom panel; when that is a " +
            "terminal, the tab they had open before it) and what it shows: an issue with its fields and comments, a diff's changed lines, " +
            "a terminal's screen, or the page's text. Read only.",
            async (CancellationToken ct = default) => await CurrentTabAsync(ct));

        // Jira read
        yield return Tool("search_issues", "Search Jira with JQL, one page at a time. Returns each issue's key and the fields asked " +
            "(default: summary, status, assignee, issuetype), values made short, and next_page_token while there are more. " +
            "count_only: only how many issues match.",
            async ([Description("JQL, e.g. project = PROJ AND status = \"In Progress\"")] string jql,
                   [Description("Field ids to return, e.g. [\"status\", \"assignee\", \"customfield_10050\"]")] string[]? fields = null,
                   [Description("Issues per page, at most 100 (default 50)")] int max = 50,
                   [Description("next_page_token from the page before")] string? page_token = null,
                   [Description("Only count the matching issues")] bool count_only = false, CancellationToken ct = default) =>
                await JiraTools.SearchAsync(jira(), jql, fields, max, page_token, count_only, ct));
        yield return Tool("get_issue", "An issue: its fields, description, status, assignee, and its comments with their ids. " +
            "properties: issue properties to read too (values apps and automations keep on it, e.g. statusBeforePause; \"*\" for all).",
            async ([Description("Issue key")] string key, [Description("Issue property names, or [\"*\"] for every one")] string[]? properties = null,
                   CancellationToken ct = default) =>
                (object)new
                {
                    issue = await jira().GetIssueAsync(Key(key), ct),
                    comments = await jira().CommentsAsync(Key(key), ct),
                    properties = properties is { Length: > 0 } names ? await JiraTools.PropertiesAsync(jira(), Key(key), names, ct) : null,
                });
        yield return Tool("get_changelog", "An issue's change history, oldest first: when, who (name and account id), and each field's " +
            "change from → to (status moves, assignee and people fields, any edit).",
            async ([Description("Issue key")] string key, [Description("Only these fields, e.g. [\"status\", \"assignee\"]")] string[]? fields = null,
                   CancellationToken ct = default) =>
                await JiraTools.ChangelogAsync(jira(), Key(key), fields, ct));
        yield return Tool("get_workflow", "A project's whole workflow, per workflow its issue types use: every status (with its category) " +
            "and every move with the statuses it starts from (\"any status\" for a global move). Needs Jira admin rights.",
            async ([Description("Project key, e.g. PROJ")] string project, [Description("Only this issue type's workflow, e.g. Task")] string? issue_type = null,
                   CancellationToken ct = default) =>
                await JiraTools.WorkflowAsync(jira(), project, issue_type, ct));
        yield return Tool("get_transitions", "The moves the issue allows now: each transition's name and the status it leads to.",
            async ([Description("Issue key")] string key, CancellationToken ct = default) => (object)await jira().TransitionsAsync(Key(key), ct));
        yield return Tool("get_editable_fields", "The fields update_issue may change on this issue, by field id: name, type (e.g. " +
            "\"array of user\"), allowed values, and set_as: the value shape update_issue takes (e.g. [{\"accountId\": \"…\"}]).",
            async ([Description("Issue key")] string key, CancellationToken ct = default) => await JiraTools.EditableFieldsAsync(jira(), Key(key), ct));

        // Jira write
        yield return Tool("create_issue", "Create a Jira issue. Returns its key.",
            async ([Description("Project key, e.g. PROJ")] string project, [Description("Issue type name, e.g. Task, Bug")] string type,
                   string summary, [Description("Jira wiki markup")] string? description = null,
                   [Description("Assignee's account id (see team)")] string? assignee = null,
                   [Description("Other fields, by field id, as Jira's REST API takes them")] JsonElement? fields = null, CancellationToken ct = default) =>
            {
                var f = Fields(fields);
                f["project"] = new { key = project.Trim().ToUpperInvariant() };
                f["issuetype"] = new { name = type };
                f["summary"] = summary;
                if (description is not null) f["description"] = description;
                if (assignee is not null) f["assignee"] = new { accountId = assignee };
                return await RawAsync("POST", "/rest/api/2/issue", new { fields = f }, ct);
            });
        yield return Tool("update_issue", "Edit an issue's fields (by field id, as Jira's REST API takes them; see get_editable_fields for " +
            "each one's shape) and/or its description (wiki markup). keys: the same change on many issues (up to 100), a result each.",
            async ([Description("Issue key")] string? key = null, [Description("Many issue keys: the same change on each")] string[]? keys = null,
                   [Description("Fields to set, e.g. {\"summary\": \"…\", \"priority\": {\"name\": \"High\"}}")] JsonElement? fields = null,
                   [Description("New description, Jira wiki markup")] string? description = null, CancellationToken ct = default) =>
            {
                var f = Fields(fields);
                if (f.Count == 0 && description is null) return "Nothing to change: give fields or description.";
                return await JiraTools.EachAsync(key, keys, async k =>
                {
                    if (f.Count > 0) await jira().UpdateFieldsAsync(k, f, ct);
                    if (description is not null) await jira().SetWikiDescriptionAsync(k, description, ct);
                    return "updated " + k;
                });
            });
        yield return Tool("add_comment", "Comment on an issue as the user. @handle of a team member becomes a real mention.",
            async ([Description("Issue key")] string key, string text, CancellationToken ct = default) => (object)await host.PostCommentAsync(Key(key), text, ct));
        yield return Tool("attach_files", "Attach files from this PC to an issue (screenshots, logs, documents), as the user. With comment, " +
            "they're posted in a comment, pictures shown in it. Returns the attachments' names.",
            async ([Description("Issue key")] string key, [Description("The files' full paths")] string[] files,
                   [Description("A comment to show them in; @handle mentions a team member")] string? comment = null, CancellationToken ct = default) =>
                await JiraTools.AttachAsync(jira(), host.Settings.Team, Key(key), files, comment, ct));
        yield return Tool("edit_comment", "Replace a comment's text (wiki markup). Ids come from get_issue.",
            async ([Description("Issue key")] string key, [Description("Comment id")] string id, string text, CancellationToken ct = default) =>
                await RawAsync("PUT", $"/rest/api/2/issue/{Uri.EscapeDataString(Key(key))}/comment/{Uri.EscapeDataString(id)}", new { body = text }, ct));
        yield return Tool("delete_comment", "Delete a comment. Ids come from get_issue.",
            async ([Description("Issue key")] string key, [Description("Comment id")] string id, CancellationToken ct = default) =>
                await RawAsync("DELETE", $"/rest/api/3/issue/{Uri.EscapeDataString(Key(key))}/comment/{Uri.EscapeDataString(id)}", null, ct));
        yield return Tool("transition", "Move an issue: a transition name or the status to reach (see get_transitions). keys: move many " +
            "issues the same way (up to 100), a result each.",
            async ([Description("Transition or target status, e.g. In Review")] string status, [Description("Issue key")] string? key = null,
                   [Description("Many issue keys, each moved the same way")] string[]? keys = null, CancellationToken ct = default) =>
                await JiraTools.EachAsync(key, keys, async k => (object)await host.TransitionAsync(k, status, ct)));
        yield return Tool("assign", "Assign an issue to an account id (see team); null unassigns.",
            async ([Description("Issue key")] string key, [Description("Account id, or null to unassign")] string? account_id, CancellationToken ct = default) =>
            {
                await jira().AssignAsync(Key(key), string.IsNullOrWhiteSpace(account_id) ? null : account_id, ct);
                return account_id is null ? "unassigned " + Key(key) : "assigned " + Key(key);
            });
        yield return Tool("delete_issue", "Delete an issue. With subtasks, set delete_subtasks or Jira refuses.",
            async ([Description("Issue key")] string key, bool delete_subtasks = false, CancellationToken ct = default) =>
                await RawAsync("DELETE", $"/rest/api/3/issue/{Uri.EscapeDataString(Key(key))}?deleteSubtasks={(delete_subtasks ? "true" : "false")}", null, ct));

        // What Crew knows (the same answers as /api/*)
        yield return Tool("team", "The people Crew watches, with their account ids.",
            async (CancellationToken ct) => await ApiAsync("/api/team", new NameValueCollection(), ct));
        yield return Tool("board", "The board Crew shows: each person's issues, with what is in progress.",
            async ([Description("Only this person (name or account id)")] string? member = null, CancellationToken ct = default) =>
                await ApiAsync("/api/board", new NameValueCollection { ["member"] = member }, ct));
        yield return Tool("activity", "Crew's activity feed: changes on the team's issues, newest first.",
            async ([Description("ISO date-time: only after this")] string? since = null, [Description("Only this person")] string? member = null, CancellationToken ct = default) =>
            {
                var q = new NameValueCollection();
                if (since is not null) q["since"] = since;
                if (member is not null) q["member"] = member;
                return await ApiAsync("/api/events", q, ct);
            });

        yield return Tool("projects", "The user's projects: their code projects (name, folder, whether it's a git repo) with the base branches, and the Jira projects Crew watches (key, name).",
            async (CancellationToken ct) =>
            {
                var s = host.Settings;
                return (object)new
                {
                    code = s.ProjectPaths.Where(p => !string.IsNullOrWhiteSpace(p)).Select(p => new
                    {
                        name = Path.GetFileName(p.TrimEnd('\\', '/')),
                        folder = p,
                        git = Directory.Exists(Path.Combine(p, ".git")) || File.Exists(Path.Combine(p, ".git")),
                    }),
                    baseBranches = s.BaseBranches,
                    jira = await _jiraNames.ForAsync(s.ProjectKeys, ct),
                };
            });

        // Git
        yield return Tool("list_prs", "Pull requests across the user's projects (or one): number, title, branches, author, reviews, whether it can merge.",
            async ([Description("Project folder or repo name; all when empty")] string? repo = null, [Description("open (default), closed, merged or all")] string state = "open", CancellationToken ct = default) =>
                (object)await host.PullRequestsAsync(repo, state, ct));
        yield return Tool("merge_pr", "Merge a pull request on GitHub with merge, squash or rebase; Crew then does its usual follow-up (task to QA, notification).",
            async ([Description("Project folder or repo name")] string repo, int number, [Description("merge, squash or rebase")] string method = "merge", CancellationToken ct = default) =>
                await host.MergePrAsync(repo, number, method, ct));

        // Projects' run settings
        yield return Tool("database_schema", "The tables of the database a project's .sql files run on (its run configuration in Crew, which " +
            "keeps the password). Without tables: where it is and every table's name. With tables: their columns, types, primary and foreign keys. Read only.",
            async ([Description("The project's folder or name")] string project,
                   [Description("The .sql file, from the project's top; default: the database used last")] string? file = null,
                   [Description("Tables to describe: names, or parts of names")] string[]? tables = null, CancellationToken ct = default) =>
                await host.DatabaseAsync(project, file, ct) is var (where, schema, error) && schema is not null
                    ? $"{where}\n{Sql.SqlSchemaText.Of(schema, tables)}" : error ?? "Its tables couldn't be read.");
        yield return Tool("terminal_output", "Reads the terminals of the user's projects in Crew: a project's ▶ run (its server's " +
            "log: requests, errors, stack traces), its commands, its agents. Name the project: its terminal is read (or, with " +
            "several, they're listed). Nothing named: every terminal, by project. filter keeps only the lines holding those words " +
            "(\"error\", \"404\", \"Traceback\"); lines are numbered.",
            ([Description("The project (its folder name, as projects lists it)")] string? project = null,
             [Description("One terminal: its id, or words of its name (\"run\"); needed when the project has several")] string? terminal = null,
             [Description("How many lines, the last ones (default 200, at most 2000)")] int lines = Terminal.TerminalOutput.DefaultLines,
             [Description("Only the lines holding this (any case)")] string? filter = null) =>
            {
                var all = host.Terminals();
                var mine = Terminal.TerminalOutput.OfProject(all, project);
                if (!string.IsNullOrWhiteSpace(project) && mine.Count == 0)
                    return $"No terminal of {project.Trim()} is open in Crew.\n" + Terminal.TerminalOutput.List(all);
                var t = !string.IsNullOrWhiteSpace(terminal) ? Terminal.TerminalOutput.Find(mine, terminal)
                    : !string.IsNullOrWhiteSpace(project) ? Terminal.TerminalOutput.Only(mine) : null;
                if (t is null)
                    return (string.IsNullOrWhiteSpace(terminal) ? "" : $"No terminal fits \"{terminal.Trim()}\".\n") + Terminal.TerminalOutput.List(mine, project?.Trim());
                return host.TerminalTail(t.Id, 400_000) is { } output ? Terminal.TerminalOutput.Read(t, output, lines, filter) : $"{t.Title} closed.";
            });
        yield return Tool("project_run", "A project's run settings in Crew (its Project settings → Run): what ▶ runs and where it opens, " +
            "and the test command. get: them, with what Crew found in the project (framework, its run and test guesses). set: change " +
            "only the fields given. Help the developer set them up: read the project, then set what fits.",
            async ([Description("get or set")] string action,
                   [Description("Project folder or name")] string repo,
                   [Description("set: what ▶ runs (empty: what Crew found)")] string? run_command = null,
                   [Description("set: where ▶ runs: terminal, powershell or an agent")] string? runs_in = null,
                   [Description("set: where ▶ opens a web app: " + Projects.ProjectRunCall.Browsers)] string? browser = null,
                   [Description("set: the address the browser opens (empty: the first local one the run prints)")] string? address = null,
                   [Description("set: what Run tests runs (empty: what Crew found)")] string? test_command = null,
                   CancellationToken ct = default) =>
                await host.ProjectRunAsync(new Projects.ProjectRunCall(action, repo, run_command, runs_in, browser, address, test_command), ct));
    }

    /// <summary>current_tab: the host's answer, with the issue read from Jira when the tab is one.</summary>
    private async Task<object> CurrentTabAsync(CancellationToken ct)
    {
        var tab = await host.CurrentTabAsync(ct);
        if (tab.Kind == "settings")
            return new { tab = tab.Title, kind = tab.Kind, place = tab.Place, note = "Crew's Settings aren't shared with agents." };
        object? issue = null;
        if (tab.IssueKey is { Length: > 0 } key)
        {
            try { issue = new { fields = await host.Jira.GetIssueAsync(key, ct), comments = await host.Jira.CommentsAsync(key, ct) }; }
            catch (Exception ex) when (ex is not OperationCanceledException) { issue = new { error = ex.Message }; }
        }
        return new { tab = tab.Title, kind = tab.Kind, place = tab.Place, issue_key = tab.IssueKey, issue, details = tab.Details, text = tab.Text, cut = tab.Cut };
    }

    private static Dictionary<string, object?> Fields(JsonElement? fields) =>
        fields is { ValueKind: JsonValueKind.Object } f
            ? f.EnumerateObject().ToDictionary(p => p.Name, p => (object?)p.Value.Clone())
            : [];

    private async Task<object> RawAsync(string method, string path, object? body, CancellationToken ct)
    {
        var (status, text) = await host.Jira.RawAsync(method, path, body is null ? null : JsonSerializer.Serialize(body), ct);
        if (status is < 200 or >= 300) throw new InvalidOperationException($"Jira answered {status}: {text}");
        return string.IsNullOrWhiteSpace(text) ? new { ok = true, status } : JsonDocument.Parse(text).RootElement.Clone();
    }

    private async Task<object> ApiAsync(string path, NameValueCollection query, CancellationToken ct)
    {
        foreach (var k in query.AllKeys.Where(k => k is not null && query[k] is null).ToList()) query.Remove(k);
        var r = await api.HandleAsync("GET", path, query, ct);
        if (r.Status is < 200 or >= 300) throw new InvalidOperationException(JsonSerializer.Serialize(r.Body, ApiServer.Json));
        return r.Body;
    }
}
