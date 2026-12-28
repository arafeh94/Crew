using System.Text.RegularExpressions;

namespace Crew.Core.Ai;

/// <summary>
/// A Relay model as an agent to run in a terminal: the CLI its provider runs (claude, opencode, codex, agy), the
/// provider's environment (e.g. CLAUDE_CONFIG_DIR for a Claude Code profile) and the arguments that pick the model.
/// </summary>
public sealed record RelayAgentCli(string Provider, string? Model, string Cli, IReadOnlyDictionary<string, string> Env, IReadOnlyList<string> ModelArgs)
{
    /// <summary>"claude-work · claude-opus-5-5", or the provider alone when it runs its default model.</summary>
    public string Label => Model is { Length: > 0 } m ? $"{Provider} · {m}" : Provider;

    /// <summary>"claude-work · opus 5.5": the model's short name (Claude ids lose "claude-" and read as a version).</summary>
    public string Short => Model is { Length: > 0 } m ? $"{Provider} · {ShortModel(m)}" : Provider;

    public static string ShortModel(string model) =>
        Regex.Match(model, @"^claude-([a-z]+)-(\d+)-(\d+)$") is { Success: true } x ? $"{x.Groups[1].Value} {x.Groups[2].Value}.{x.Groups[3].Value}" : model;

    /// <summary>
    /// The model as people read it ("Opus 5.5"), from a model id or from who answered ("claude · claude-opus-5-5"): the
    /// model alone, a Claude id as its name and version, a Claude family name capitalised; anything else as it is.
    /// </summary>
    public static string ModelName(string modelOrBy)
    {
        var model = modelOrBy.Split(" · ")[^1].Trim();
        var shortName = ShortModel(model);
        return shortName != model || Regex.IsMatch(model, "^(opus|sonnet|haiku|fable)$") ? char.ToUpperInvariant(shortName[0]) + shortName[1..] : model;
    }

    /// <summary><see cref="ModelName"/> without the maker before it: "opencode/deepseek-v4.1-flash-free" is the model's own name alone.</summary>
    public static string PlainName(string model) => ModelName(model) is var name && name.LastIndexOf('/') is >= 0 and var slash ? name[(slash + 1)..] : name;

    /// <summary>
    /// Who answered, as an answer's header says it: "Claude" and its model ("Opus 5.5") for a Claude model or provider;
    /// another model by its own name, alone. Nobody named (Relay didn't say): Crew AI.
    /// </summary>
    public static (string Name, string? Model, bool IsClaude) Speaker(string? by)
    {
        if (string.IsNullOrWhiteSpace(by)) return ("Crew AI", null, true);
        var model = ModelName(by);
        var claude = by.Contains("claude", StringComparison.OrdinalIgnoreCase) || Regex.IsMatch(model, @"^(Opus|Sonnet|Haiku|Fable)\b");
        if (!claude) return (model, null, false);
        return ("Claude", model.Equals("claude", StringComparison.OrdinalIgnoreCase) ? null : model, true);
    }

    /// <summary>The arguments that start it in a terminal on <paramref name="prompt"/>, as its first message.</summary>
    public List<string> InteractiveArgs(string title, string prompt) => Cli switch
    {
        "opencode" => [.. ModelArgs, "--prompt", prompt],
        "codex" => [.. ModelArgs, prompt],
        "agy" => [.. ModelArgs, "--prompt-interactive", prompt], // Antigravity: runs the prompt, then stays in the session
        _ =>[.. ModelArgs, "--name", title, "--", prompt], // the prompt is never read as an option
    };
}

/// <summary>
/// Reads Relay's provider files (%LOCALAPPDATA%\Relay\providers\&lt;name&gt;.toml) far enough to run the same CLI, profile
/// and model by hand: <c>run</c>'s first word, the <c>[env]</c> table and <c>[model] args</c>. A provider that
/// <c>extends</c> another takes what it doesn't set from it.
/// </summary>
public static partial class RelayAgents
{
    /// <summary>CLIs that can be started in a terminal with a first message.</summary>
    public static readonly IReadOnlyList<string> Interactive = ["claude", "opencode", "codex", "agy"];

    /// <summary>Relay's providers, in its own folder (RELAY_HOME moves it, as it does for Relay).</summary>
    public static string Folder => Path.Combine(Environment.GetEnvironmentVariable("RELAY_HOME") is { Length: > 0 } home ? home
        : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Relay"), "providers");

    /// <summary>The first model of <paramref name="chain"/> (the review's order) whose provider runs an interactive CLI; null when none does.</summary>
    public static RelayAgentCli? First(IEnumerable<ModelRef> chain, Func<string, string?>? read = null)
    {
        read ??= ReadFile;
        foreach (var m in chain)
            if (!m.IsAuto && For(m.Provider!, m.Model, read) is { } cli) return cli;
        return null;
    }

    /// <summary>The provider as a terminal agent, or null when it has no file or doesn't run claude, opencode or codex.</summary>
    public static RelayAgentCli? For(string provider, string? model, Func<string, string?>? read = null)
    {
        read ??= ReadFile;
        var file = Load(provider, read, 0);
        if (file?.Run is not { Count: > 0 } run) return null;
        var cli = Path.GetFileNameWithoutExtension(run[0]).ToLowerInvariant();
        if (!Interactive.Contains(cli)) return null;
        var env = file.Env.ToDictionary(e => e.Key, e => Fill(e.Value, file.Top), StringComparer.OrdinalIgnoreCase);
        var args = model is { Length: > 0 } && file.ModelArgs is { } a ? a.Select(x => x.Replace("{model}", model)).ToList() : [];
        return new RelayAgentCli(provider, model, cli, env, args);
    }

    /// <summary>
    /// The provider's read-only mode has a shell ("--tools" "…,Bash"), so it can look things up with git by itself.
    /// Relay's own Claude provider has none: a question that needs git goes to it in another mode.
    /// </summary>
    public static bool ReadOnlyRunsGit(string? provider, Func<string, string?>? read = null)
    {
        read ??= ReadFile;
        for (var depth = 0; depth <= 4 && provider is { Length: > 0 } && read(provider) is { } text; depth++)
        {
            var file = Parse(text);
            if (file.GetValueOrDefault("permissions")?.GetValueOrDefault("readonly") is { } own)
            {
                var args = Strings(own);
                var at = args.IndexOf("--tools");
                return at >= 0 && at + 1 < args.Count && args[at + 1].Split(',').Contains("Bash");
            }
            provider = file[""].TryGetValue("extends", out var parent) ? Unquote(parent) : null;
        }
        return false;
    }

    /// <summary>
    /// The provider can have agents, and a cap on them: its file, or the one it extends, has an [agents] section. An
    /// installed Relay that knows none has no such section in its files either.
    /// </summary>
    public static bool HasAgents(string? provider, Func<string, string?>? read = null) => Agents(provider, null, read);

    /// <summary>
    /// The provider's model can lead named agents, each on a model of its own (<see cref="AskRequest.Team"/>): its
    /// [agents] section, or that of the one it extends, says how it reaches Relay's tools.
    /// </summary>
    public static bool LeadsTeam(string? provider, Func<string, string?>? read = null) => Agents(provider, "team", read);

    private static bool Agents(string? provider, string? with, Func<string, string?>? read)
    {
        read ??= ReadFile;
        for (var depth = 0; depth <= 4 && provider is { Length: > 0 } && read(provider) is { } text; depth++)
        {
            var file = Parse(text);
            if (file.TryGetValue("agents", out var agents) && (with is null || agents.ContainsKey(with))) return true;
            provider = file.GetValueOrDefault("")?.GetValueOrDefault("extends") is { } parent ? Unquote(parent) : null;
        }
        return false;
    }

    private static string? ReadFile(string provider)
    {
        try
        {
            var path = Path.Combine(Folder, provider + ".toml");
            return File.Exists(path) ? File.ReadAllText(path) : null;
        }
        catch (Exception) { return null; }
    }

    private sealed record ProviderFile(List<string>? Run, Dictionary<string, string> Env, List<string>? ModelArgs, Dictionary<string, string> Top);

    private static ProviderFile? Load(string provider, Func<string, string?> read, int depth)
    {
        if (depth > 4 || read(provider) is not { } text) return null;
        var sections = Parse(text);
        var top = sections.GetValueOrDefault("") ?? [];
        var run = top.TryGetValue("run", out var r) ? Strings(r) : null;
        var env = (sections.GetValueOrDefault("env") ?? []).ToDictionary(e => e.Key, e => Unquote(e.Value), StringComparer.OrdinalIgnoreCase);
        var model = sections.GetValueOrDefault("model") is { } ms && ms.TryGetValue("args", out var ma) ? Strings(ma) : null;
        var topStrings = top.Where(t => t.Value.StartsWith('"')).ToDictionary(t => t.Key, t => Unquote(t.Value));
        if (top.TryGetValue("extends", out var ext) && Load(Unquote(ext), read, depth + 1) is { } parent)
        {
            run ??= parent.Run;
            model ??= parent.ModelArgs;
            foreach (var (k, v) in parent.Env) env.TryAdd(k, v);
            foreach (var (k, v) in parent.Top) topStrings.TryAdd(k, v);
        }
        return new ProviderFile(run, env, model, topStrings);
    }

    /// <summary>Each [section]'s key = value pairs (the top level is ""), values raw; arrays may span lines.</summary>
    public static Dictionary<string, Dictionary<string, string>> Parse(string toml)
    {
        var result = new Dictionary<string, Dictionary<string, string>>(StringComparer.OrdinalIgnoreCase) { [""] = [] };
        var current = result[""];
        string? key = null;
        var value = new System.Text.StringBuilder();
        var depth = 0;
        foreach (var raw in toml.Replace("\r", "").Split('\n'))
        {
            var line = StripComment(raw).Trim();
            if (key is not null)
            {
                value.Append(' ').Append(line);
                depth += Brackets(line);
                if (depth <= 0) { current[key] = value.ToString().Trim(); key = null; }
                continue;
            }
            if (line.Length == 0) continue;
            if (SectionRx().Match(line) is { Success: true } s)
            {
                current = result[s.Groups[1].Value] = [];
                continue;
            }
            var eq = line.IndexOf('=');
            if (eq <= 0) continue;
            var k = line[..eq].Trim();
            var v = line[(eq + 1)..].Trim();
            depth = Brackets(v);
            if (depth > 0) { key = k; value.Clear().Append(v); continue; }
            current[k] = v;
        }
        if (key is not null) current[key] = value.ToString().Trim();
        return result;
    }

    [GeneratedRegex(@"^\[([A-Za-z0-9_.-]+)\]$")]
    private static partial Regex SectionRx();

    [GeneratedRegex(@"""((?:[^""\\]|\\.)*)""")]
    private static partial Regex StringRx();

    private static List<string> Strings(string array) => StringRx().Matches(array).Select(m => Unescape(m.Groups[1].Value)).ToList();

    private static string Unquote(string v) => StringRx().Match(v) is { Success: true } m ? Unescape(m.Groups[1].Value) : v.Trim();

    private static string Unescape(string s) => s.Replace("\\\\", "\u0001").Replace("\\\"", "\"").Replace("\u0001", "\\");

    /// <summary>"{endpoint}" in an [env] value is the provider's own top-level value of that name.</summary>
    private static string Fill(string value, Dictionary<string, string> top) =>
        Regex.Replace(value, @"\{(\w+)\}", m => top.TryGetValue(m.Groups[1].Value, out var v) ? v : m.Value);

    private static string StripComment(string line)
    {
        var quoted = false;
        for (var i = 0; i < line.Length; i++)
        {
            if (line[i] == '\\' && quoted) { i++; continue; }
            if (line[i] == '"') quoted = !quoted;
            else if (line[i] == '#' && !quoted) return line[..i];
        }
        return line;
    }

    private static int Brackets(string s)
    {
        var n = 0;
        var quoted = false;
        for (var i = 0; i < s.Length; i++)
        {
            if (s[i] == '\\' && quoted) { i++; continue; }
            if (s[i] == '"') quoted = !quoted;
            else if (!quoted && s[i] == '[') n++;
            else if (!quoted && s[i] == ']') n--;
        }
        return n;
    }
}
