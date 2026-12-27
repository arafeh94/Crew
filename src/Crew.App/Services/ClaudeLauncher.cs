using System.Diagnostics;
using System.IO;
using System.Text.RegularExpressions;

namespace Crew.App.Services;

/// <summary>
/// Starts a coding agent (Claude Code by default; the agent and runner set in Settings → Projects) in its own terminal
/// window, in a project folder, with a first message already sent. Programs run directly (no shell in between) so
/// the multi-line prompt reaches them intact; .cmd/.bat commands go through cmd.exe, which can't carry line breaks.
/// </summary>
public static partial class ClaudeLauncher
{
    public const string DefaultCli = "claude";

    private static List<string> SearchDirs()
    {
        var dirs = (Environment.GetEnvironmentVariable("PATH") ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
        dirs.Add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".local", "bin"));
        dirs.Add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "npm"));
        return dirs;
    }

    /// <summary>
    /// How to run a command name or path: a full path as is; a name searched on PATH as .exe, .com, .cmd, .bat.
    /// npm shims (.cmd) are skipped for what they call, so the multi-line prompt never passes through cmd.exe: the
    /// package's native exe (claude, opencode), or node with the package's script (codex). Null if not found.
    /// </summary>
    public static (string Program, List<string> Before)? Resolve(string command)
    {
        if (Path.IsPathRooted(command)) return File.Exists(command) ? (command, []) : null;
        var name = Path.GetFileNameWithoutExtension(command);
        var ext = Path.GetExtension(command);
        foreach (var dir in SearchDirs())
        {
            try
            {
                foreach (var e in ext.Length > 0 ? [ext] : new[] { ".exe", ".com", ".cmd", ".bat" })
                {
                    var path = Path.Combine(dir, name + e);
                    if (!File.Exists(path)) continue;
                    if (e.Equals(".cmd", StringComparison.OrdinalIgnoreCase) && NpmTarget(path) is { } target) return target;
                    return (path, []);
                }
            }
            catch (ArgumentException) { /* a malformed PATH entry */ }
        }
        return null;
    }

    /// <summary>What an npm shim runs: "%dp0%\node_modules\…\x.exe", or node with "%dp0%\node_modules\…\x.js".</summary>
    private static (string Program, List<string> Before)? NpmTarget(string cmd)
    {
        try
        {
            var text = File.ReadAllText(cmd);
            var folder = Path.GetDirectoryName(cmd)!;
            if (NpmFile().Match(text) is not { Success: true } m) return null;
            var file = Path.Combine(folder, m.Groups[1].Value.TrimStart('\\'));
            if (!File.Exists(file)) return null;
            if (file.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) return (file, []);
            var node = File.Exists(Path.Combine(folder, "node.exe")) ? Path.Combine(folder, "node.exe")
                : Resolve("node.exe") is { Program: var n } ? n : null;
            return node is null ? null : (node, [file]);
        }
        catch (Exception) { return null; }
    }

    [GeneratedRegex(@"""%dp0%([^""]+\.(?:exe|js|cjs|mjs))""", RegexOptions.IgnoreCase)]
    private static partial Regex NpmFile();

    /// <summary>Splits "cmd arg1 "arg 2"" into the command and its arguments (double quotes group).</summary>
    public static List<string> SplitCommand(string text) =>
        Words().Matches(text).Select(m => m.Groups[1].Success ? m.Groups[1].Value : m.Value).ToList();

    [GeneratedRegex(@"""([^""]*)""|\S+")]
    private static partial Regex Words();

    /// <summary>
    /// The agents Crew can start, with the label Settings shows. For the CLIs the id is also the default command; the
    /// others open an app (see <see cref="AgentApps"/>).
    /// </summary>
    public static readonly IReadOnlyList<(string Id, string Label)> Providers =
    [
        ("claude", "Claude CLI"), ("opencode", "OpenCode CLI"), ("codex", "Codex CLI"),
        (AgentApps.ClaudeVsCode, "Claude VS Code"), (AgentApps.VsCode, "VS Code"), (AgentApps.ClaudeApp, "Claude App"),
    ];

    public static string Label(string provider) => Providers.FirstOrDefault(p => p.Id == provider).Label ?? provider;

    /// <summary>A terminal agent (takes a runner); the others are apps.</summary>
    public static bool IsCli(string provider) => !AgentApps.Handles(provider);

    /// <summary>The first message for an app: the task, the guidance, and (planning) a plan first, since apps have no plan-mode switch.</summary>
    private static string AppMessage(string task, string guidance, bool plan) =>
        task + "\n\n---\n\n" + guidance + (plan ? "\n\n" + AgentApps.PlanFirst : "");

    /// <summary>
    /// The provider's own arguments for starting on the task. Claude Code gets plan mode, the guidance as an added
    /// system prompt, a session name and access to the downloaded attachments. OpenCode (--prompt) and Codex (the
    /// first argument) have no system-prompt option: the guidance follows the task in the first message.
    /// </summary>
    /// <param name="plan">Claude starts in plan mode (read-only until a plan is approved); off for a review, which switches branches.</param>
    public static List<string> ProviderArgs(string provider, string sessionName, string guidance, string task, IEnumerable<string>? extraFolders, bool plan = true)
    {
        var combined = task + "\n\n---\n\n" + guidance;
        switch (provider)
        {
            case "opencode": return ["--prompt", combined];
            case "codex": return [combined];
            default:
                var args = plan ? new List<string> { "--permission-mode", "plan" } : [];
                args.AddRange(["--name", sessionName, "--append-system-prompt", guidance]);
                foreach (var dir in extraFolders ?? []) args.AddRange(["--add-dir", dir]); // e.g. downloaded attachments
                args.Add("--"); // the prompt is never read as an option
                args.Add(task);
                return args;
        }
    }

    /// <summary>
    /// Opens a terminal in <paramref name="folder"/> running the runner (or the provider's own command when empty)
    /// with the provider's arguments after the runner's. Returns an error, or null.
    /// </summary>
    /// <param name="provider">An id from <see cref="Providers"/>.</param>
    /// <param name="runner">What to type to start it, e.g. "claude-work" or "ori claude". Empty: the provider's command.</param>
    public static string? Open(string provider, string? runner, string folder, string sessionName, string guidance, string task, IEnumerable<string>? extraFolders = null, bool plan = true)
    {
        if (Providers.All(p => p.Id != provider)) provider = DefaultCli;
        if (AgentApps.Handles(provider)) return AgentApps.Open(provider, Label(provider), folder, sessionName, AppMessage(task, guidance, plan));
        return Start(provider, runner, folder, sessionName, ProviderArgs(provider, sessionName, guidance, task, extraFolders, plan));
    }

    /// <summary>
    /// Starts an agent in <paramref name="folder"/> with <paramref name="command"/> as its first message (a saved
    /// project command): Claude Code named after the command, OpenCode with --prompt, Codex with it as the argument.
    /// A blank command starts the agent with no first message (an "Open with Claude" command).
    /// </summary>
    public static string? RunCommand(string provider, string? runner, string folder, string title, string command, string? terminal = null, bool show = true)
    {
        if (Providers.All(p => p.Id != provider)) provider = DefaultCli;
        if (AgentApps.Handles(provider)) return AgentApps.Open(provider, Label(provider), folder, title, command);
        var blank = string.IsNullOrWhiteSpace(command);
        List<string> args = provider switch
        {
            "opencode" => blank ? [] : ["--prompt", command],
            "codex" => blank ? [] : [command],
            _ => blank ? ["--name", title] : ["--name", title, "--", command],
        };
        return Start(provider, runner, folder, title, args, terminal: terminal, show: show);
    }

    /// <summary>
    /// Starts a Relay provider's CLI (claude, opencode, codex) in a terminal with that provider's environment (its
    /// profile folder, for one) and <paramref name="args"/>, under the id <paramref name="terminal"/>. Returns an error, or null.
    /// </summary>
    public static string? StartCli(string cli, IReadOnlyDictionary<string, string> env, List<string> args, string folder, string title, string terminal) =>
        Start(cli, null, folder, title, args, env, terminal);

    /// <summary>Starts the agent in a Terminal tab titled <paramref name="title"/>. Returns an error, or null.</summary>
    private static string? Start(string provider, string? runner, string folder, string title, List<string> providerArgs,
        IReadOnlyDictionary<string, string>? env = null, string? terminal = null, bool show = true)
    {
        if (!Directory.Exists(folder)) return $"The folder {folder} doesn't exist. Fix it in Settings → Projects.";
        var words = SplitCommand(string.IsNullOrWhiteSpace(runner) ? provider : runner.Trim());
        if (words.Count == 0) words = [provider];
        var args = words.Skip(1).Concat(providerArgs).ToList();
        // Claude Code gets Crew's tools (open issues and diffs in Crew, Jira, pull requests): CrewMcp, while the API
        // runs, naming its terminal (a diff it opens shows over it).
        var id = terminal ?? Terminals.NewId();
        if (provider == DefaultCli && LocalApi.McpConfigFor(id) is { } mcp)
            args.InsertRange(words.Count - 1, ["--mcp-config", mcp]);

        if (Resolve(words[0]) is not var (program, before))
        {
            if (string.IsNullOrWhiteSpace(runner))
                return $"{Label(provider)} isn't installed ({provider} wasn't found). Install it, or set a runner in Settings → Projects.";
            if (words[0].IndexOfAny(['\\', '/']) >= 0) return $"Couldn't find the runner \"{words[0]}\". Check Settings → Projects → Runner.";
            return ThroughPowerShell(words[0], args, folder, title, id, show);
        }
        args.InsertRange(0, before);

        var batch = Path.GetExtension(program).ToLowerInvariant() is ".cmd" or ".bat";
        var start = new ProcessStartInfo(batch ? Path.Combine(Environment.SystemDirectory, "cmd.exe") : program)
        {
            WorkingDirectory = folder,
            UseShellExecute = false, // a console program started from a window app gets its own terminal
            CreateNoWindow = false,
        };
        if (batch)
        {
            // cmd.exe ends the command at a line break and treats " specially: flatten both.
            start.Arguments = "/c \"\"" + program + "\" " + string.Join(" ", args.Select(a => "\"" + a.Replace("\r", "").Replace("\n", " ").Replace("\"", "'") + "\"")) + "\"";
        }
        else foreach (var a in args) start.ArgumentList.Add(a);
        foreach (var (k, v) in env ?? new Dictionary<string, string>()) start.Environment[k] = v;
        return Terminals.Open(title, () => start, id: id, show: show);
    }

    /// <summary>
    /// Runs a command that isn't a program (a function or alias from the user's PowerShell profile, e.g.
    /// "function claude-ultra { $env:CLAUDE_CONFIG_DIR = …; claude @args }") in Windows PowerShell with the profile
    /// loaded. The arguments go through a JSON file, not the command line. Inside, "claude" is pointed at claude.exe:
    /// npm's claude.cmd runs through cmd.exe, which would cut the prompt at its first line break.
    /// </summary>
    private static string? ThroughPowerShell(string command, List<string> args, string folder, string title, string? terminal = null, bool show = true)
    {
        // Written again for each run (Run again): the script deletes itself and its arguments once read.
        ProcessStartInfo Make()
        {
            var dir = Path.Combine(Path.GetTempPath(), "Crew", "agent");
            Directory.CreateDirectory(dir);
            var id = Guid.NewGuid().ToString("N")[..8];
            var json = Path.Combine(dir, id + ".json");
            // Windows PowerShell passes arguments to programs without escaping their quotes: escape them here.
            File.WriteAllText(json, System.Text.Json.JsonSerializer.Serialize(args.Select(EscapeForWindowsPowerShell)));
            static string Quote(string s) => "'" + s.Replace("'", "''") + "'";
            var claude = Resolve(DefaultCli) is ({ } exe, { Count: 0 }) && exe.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
                ? $"function claude {{ & {Quote(exe)} @args }}\r\n" : "";
            var script = Path.Combine(dir, id + ".ps1");
            File.WriteAllText(script, $$"""
                {{claude}}if (-not (Get-Command {{Quote(command)}} -ErrorAction SilentlyContinue)) {
                    Write-Host "Crew couldn't find the agent CLI {{command.Replace("\"", "")}}: it isn't a program on PATH or a command in your PowerShell profile. Check Settings -> Projects -> Agent CLI."
                    Read-Host 'Press Enter to close'
                    exit 1
                }
                $a = @([IO.File]::ReadAllText({{Quote(json)}}, [Text.Encoding]::UTF8) | ConvertFrom-Json)
                Remove-Item -LiteralPath {{Quote(json)}}, $PSCommandPath -ErrorAction SilentlyContinue
                & {{Quote(command)}} @a
                """, new System.Text.UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
            var start = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe"))
            {
                WorkingDirectory = folder,
                UseShellExecute = false,
                CreateNoWindow = false,
            };
            foreach (var a in new[] { "-NoLogo", "-ExecutionPolicy", "Bypass", "-File", script }) start.ArgumentList.Add(a);
            return start;
        }
        return Terminals.Open(title, Make, id: terminal, show: show) is { } error ? $"Couldn't start {command}: {error}" : null;
    }

    /// <summary>
    /// Windows PowerShell 5.1 wraps an argument with spaces in quotes but doesn't escape what is inside, so a
    /// program would split it at any quote. Pre-escaping (the C runtime's rules) makes it arrive intact.
    /// </summary>
    private static string EscapeForWindowsPowerShell(string s)
    {
        s = Regex.Replace(s, @"(\\*)""", m => m.Groups[1].Value + m.Groups[1].Value + "\\\"");
        return s.Any(char.IsWhiteSpace) ? Regex.Replace(s, @"(\\+)$", "$1$1") : s;
    }
}
