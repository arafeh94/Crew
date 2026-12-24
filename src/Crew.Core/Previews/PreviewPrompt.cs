using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Crew.Core.Ai;
using Crew.Core.Settings;

namespace Crew.Core.Previews;

/// <summary>
/// The one-shot ask that writes a component's example (its states), adds one, or corrects one that didn't draw. The
/// model gets no tools: the prompt holds the component, the start of the files it imports, its test, the app's entry
/// (its providers) and which classes define the CSS variables it uses. Each part is cut to a budget.
/// </summary>
public static class PreviewPrompt
{
    public const int MaxComponent = 24_000, MaxTest = 8_000, MaxEntry = 4_000, MaxImport = 3_500, MaxImports = 16_000;

    public static readonly JsonElement Schema = JsonDocument.Parse(
        """{"type":"object","properties":{"code":{"type":"string"}},"required":["code"],"additionalProperties":false}""").RootElement.Clone();

    private const string Rules = """
        Write a preview module (TypeScript, JSX) that draws a React component in its typical states, for a developer to look at.
        It is saved beside the component, so import the component and its neighbours with the same relative paths the component uses.
        It exports:
          export const states = { "Name": () => <Component ... />, ... };
            2 to 5 states that look different (filled in, empty, loading, error, done: whatever this component really has), the most typical first.
            Names are 1 to 3 plain words. Each is a component: hooks are fine in it. Give every prop and context value the component needs to draw;
            it must not return null. Put context values that change between states here.
          export const wrap = (state) => <Providers>{state}</Providers>;
            Only what the component needs around it, taken from the app's entry: its theme, store, router (MemoryRouter), query client.
            Leave out analytics, streaming, auth and error boundaries unless the component reads them. Include the classes that define its
            CSS variables. A component that isn't a whole page gets a little padding and is centred across the page.
          export const responses = { "GET /path": value };
            Only if it fetches: what fetch answers, by a part of the path. No other request gets an answer.
        Use real-looking content, not "foo" or "Lorem". Use the test's data when there is a test, without its test library or mocks.
        Import only the project's files and packages seen below. Style sheets the app's entry imports are loaded already.
        Where a type isn't shown, cast (as any). No comments. Answer with the whole module in "code".
        """;

    /// <summary>What to do: a first example, a state added, or one that failed corrected.</summary>
    public static string Build(PreviewProject p, string? example = null, string? add = null, (string State, string Error)? failed = null)
    {
        var code = File.ReadAllText(p.FullPath);
        var b = new StringBuilder(Rules).AppendLine().AppendLine();
        if (add is not null) b.AppendLine($"The module below exists. Add one state to it: {add.Trim()}. Keep the others as they are.");
        else if (failed is { } f) b.AppendLine($"The module below exists, but its state \"{f.State}\" doesn't draw: {f.Error}. Correct it, and any other state with the same mistake.");
        b.AppendLine($"Component to draw: {p.Components[0]}{(p.Components[0] == "default" ? " (the default export)" : "")}, from {p.File}");
        void Part(string name, string text, int max) => b.AppendLine().AppendLine($"=== {name}").AppendLine(text.Length > max ? text[..max] + "\n… (cut)" : text);
        if (example is not null) Part("the module now", example, MaxComponent);
        Part(p.File, code, MaxComponent);
        if (TestOf(p) is { } test) Part("its test", File.ReadAllText(test), MaxTest);
        var left = MaxImports;
        foreach (var file in Imports(p.Root, p.FullPath, code))
        {
            var text = File.ReadAllText(file);
            var take = Math.Min(MaxImport, left);
            if (take < 400) break;
            Part(Rel(p.Root, file), text, take);
            left -= Math.Min(text.Length, take);
        }
        if (EntryOf(p.Root) is { } entry) Part("the app's entry, " + Rel(p.Root, entry), File.ReadAllText(entry), MaxEntry);
        if (VariableScopes(p.Root, code) is { Count: > 0 } scopes)
            b.AppendLine().AppendLine("Its CSS variables are defined only under: " + string.Join(" · ", scopes));
        return b.ToString();
    }

    public static async Task<(string? Code, string? Error)> AskAsync(IRelay relay, string prompt, CrewSettings s, CancellationToken ct, IModelHealth? health = null)
    {
        using var label = AiLog.As("Component example");
        var (ok, error) = await RelayTargets.AskFirstAsync<string>(relay, prompt, Schema, s, TryParse, ct, health);
        return ok is { } r ? (r.Parsed, null) : (null, error);
    }

    /// <summary>The module in an answer; refused without states (there would be nothing to draw).</summary>
    public static bool TryParse(AskResult r, out string? code)
    {
        code = null;
        try
        {
            // An answer in plain code, not JSON, is taken too.
            var text = r.Json is null && r.Answer is { } a && !TextJson(a) ? a : RelayTargets.TextField(r, "code");
            if (text is null) return false;
            text = RelayTargets.StripFence(text).Replace("\r\n", "\n").Trim();
            if (!IsExample(text)) return false;
            code = text + "\n";
            return true;
        }
        catch (JsonException) { return false; }
    }

    private static bool TextJson(string s) => RelayTargets.StripFence(s).TrimStart().StartsWith('{');

    public static bool IsExample(string code) => Regex.IsMatch(code, @"^export\s+const\s+states\b", RegexOptions.Multiline);

    /// <summary>The names of an example's states, in their order (the keys at the first one's indent).</summary>
    public static IReadOnlyList<string> StatesOf(string code)
    {
        var at = Regex.Match(code, @"^export\s+const\s+states\b[^{]*\{", RegexOptions.Multiline);
        if (!at.Success) return [];
        var body = code[(at.Index + at.Length)..];
        if (Regex.Match(body, @"^export\s", RegexOptions.Multiline) is { Success: true } next) body = body[..next.Index];
        var keys = Regex.Matches(body, @"(?:^|\n)([ \t]*)(?:""([^""\n]+)""|'([^'\n]+)'|(\w+))\s*:\s*(?:async\s*)?(?:\(|function\b)").ToList();
        return keys.Where(k => k.Groups[1].Value == keys[0].Groups[1].Value)
            .Select(k => k.Groups[2].Value + k.Groups[3].Value + k.Groups[4].Value).ToList();
    }

    private static string Rel(string root, string full) => Path.GetRelativePath(root, full).Replace('\\', '/');

    private static string? TestOf(PreviewProject p)
    {
        var dir = Path.GetDirectoryName(p.FullPath)!;
        var name = Path.GetFileNameWithoutExtension(p.FullPath);
        return new[] { dir, Path.Combine(dir, "__tests__") }
            .SelectMany(d => new[] { ".test.tsx", ".spec.tsx", ".test.jsx", ".spec.jsx" }.Select(e => Path.Combine(d, name + e))).FirstOrDefault(File.Exists);
    }

    /// <summary>The project's files a file imports (relative, or "@/" for src), types and logic (.ts) before components.</summary>
    public static IReadOnlyList<string> Imports(string root, string full, string code)
    {
        var dir = Path.GetDirectoryName(full)!;
        var found = new List<string>();
        foreach (Match m in Regex.Matches(code, @"\bfrom\s+['""]((?:\.{1,2}|@)/[^'""]+)['""]"))
        {
            var spec = m.Groups[1].Value;
            var at = Path.GetFullPath(spec.StartsWith("@/", StringComparison.Ordinal) ? Path.Combine(root, "src", spec[2..]) : Path.Combine(dir, spec));
            if (!at.StartsWith(Path.GetFullPath(root), StringComparison.OrdinalIgnoreCase)) continue;
            var file = new[] { "", ".ts", ".tsx", ".jsx", ".js", "\\index.ts", "\\index.tsx" }.Select(e => at + e)
                .FirstOrDefault(f => File.Exists(f) && Path.GetExtension(f).ToLowerInvariant() is ".ts" or ".tsx" or ".jsx" or ".js" && File.Exists(f));
            if (file is not null && !found.Contains(file, StringComparer.OrdinalIgnoreCase)) found.Add(file);
        }
        return found.OrderBy(f => Path.GetExtension(f).Equals(".ts", StringComparison.OrdinalIgnoreCase) ? 0 : 1).ToList();
    }

    private static string? EntryOf(string root)
    {
        var index = Path.Combine(root, "index.html");
        if (!File.Exists(index)) return null;
        var m = Regex.Match(File.ReadAllText(index), @"<script\b[^>]*\bsrc=[""'](?!https?:|//)/?([^""']+\.[jt]sx?)[""']", RegexOptions.IgnoreCase);
        var entry = m.Success ? Path.Combine(root, m.Groups[1].Value) : null;
        return entry is not null && File.Exists(entry) ? entry : null;
    }

    /// <summary>
    /// The selectors that define the CSS variables a component uses, when none is defined for the whole page (":root",
    /// "html"): a component drawn outside them has no colours. The simplest first, at most four.
    /// </summary>
    public static IReadOnlyList<string> VariableScopes(string root, string code)
    {
        var used = Regex.Matches(code, @"var\((--[\w-]+)").Select(m => m.Groups[1].Value).ToHashSet(StringComparer.Ordinal);
        var src = Path.Combine(root, "src");
        if (used.Count == 0 || !Directory.Exists(src)) return [];
        var scopes = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        var everywhere = new HashSet<string>(StringComparer.Ordinal);
        foreach (var file in Directory.EnumerateFiles(src, "*.css", SearchOption.AllDirectories).Take(200))
        {
            if (new FileInfo(file).Length > 1_000_000) continue;
            foreach (var (selectors, name) in Definitions(File.ReadAllText(file)).Where(d => used.Contains(d.Name)))
                foreach (var s in selectors)
                    if (Regex.IsMatch(s, @"^(?::root|html|body|\*|:host)")) everywhere.Add(name);
                    else (scopes.TryGetValue(s, out var set) ? set : scopes[s] = new(StringComparer.Ordinal)).Add(name);
        }
        return scopes.Where(s => s.Value.Any(v => !everywhere.Contains(v))).OrderByDescending(s => s.Value.Count).ThenBy(s => s.Key.Length).Take(4).Select(s => s.Key).ToList();
    }

    /// <summary>Each custom property a sheet sets, with its rule's selectors.</summary>
    private static IEnumerable<(IReadOnlyList<string> Selectors, string Name)> Definitions(string css)
    {
        css = Regex.Replace(css, @"/\*[\s\S]*?\*/", "");
        var open = new Stack<string>();
        var start = 0;
        for (var i = 0; i < css.Length; i++)
        {
            if (css[i] is not ('{' or '}' or ';')) continue;
            var text = css[start..i].Trim();
            start = i + 1;
            if (css[i] == '{') { open.Push(text); continue; }
            if (open.Count > 0 && text.StartsWith("--", StringComparison.Ordinal) && text.IndexOf(':') is > 0 and var colon && !open.Peek().StartsWith('@'))
                yield return (open.Peek().Split(',').Select(s => s.Trim()).Where(s => s.Length is > 0 and < 120).ToList(), text[..colon].Trim());
            if (css[i] == '}' && open.Count > 0) open.Pop();
        }
    }
}
