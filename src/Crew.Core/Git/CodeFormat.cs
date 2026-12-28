using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Crew.Core.Git;

/// <summary>
/// A formatter for a file: the program and its arguments (it reads the text on stdin and writes it formatted on
/// stdout), or <see cref="BuiltIn"/> for one Crew does itself. <see cref="Downloads"/>: run through uvx or npx, which
/// fetch it the first time.
/// </summary>
public sealed record Formatter(string Name, string Exe, IReadOnlyList<string> Args, bool Downloads = false)
{
    public const string BuiltIn = "";
    /// <summary>A file handler's own script formats it, in the code page (the SQL package): never run here.</summary>
    public const string Page = "page";
}

/// <summary>
/// Ctrl+Alt+L in the Git tab's Files: formats a file the way its language expects, with the standard tool and the
/// project's own settings (pyproject.toml, .prettierrc …). The project's tools first (.venv, node_modules), then the
/// ones on PATH, then uvx / npx.
/// </summary>
public static class CodeFormat
{
    private static readonly string[] PrettierTypes =
        [".js", ".mjs", ".cjs", ".jsx", ".ts", ".mts", ".cts", ".tsx", ".json", ".jsonc", ".css", ".scss", ".less",
         ".html", ".htm", ".vue", ".md", ".markdown", ".yaml", ".yml", ".graphql", ".gql"];

    /// <summary>
    /// The formatter for <paramref name="rel"/> in <paramref name="repo"/>, or null when Crew has none for its type.
    /// <paramref name="exists"/> says whether a file exists, <paramref name="onPath"/> finds a program on PATH (its full
    /// path, or null), <paramref name="read"/> reads a project file (null when it isn't there). <paramref name="prefer"/>
    /// is the project's pick (Project settings → Format): "ruff" or "black" first for Python, "prettier" for a .json
    /// too (before Crew's own JSON layout); null or "" as the project sets up.
    /// </summary>
    public static Formatter? For(string repo, string rel, Func<string, bool> exists, Func<string, string?> onPath, Func<string, string?> read, string? prefer = null)
    {
        var ext = Path.GetExtension(rel).ToLowerInvariant();
        if (IsPython(rel)) return Python(repo, rel, exists, onPath, read, prefer);
        if (PrettierTypes.Contains(ext))
        {
            var local = Path.Combine(repo, "node_modules", ".bin", "prettier.cmd");
            if (exists(local)) return new Formatter("Prettier", local, ["--stdin-filepath", rel]);
            if (onPath("prettier") is { } prettier) return new Formatter("Prettier", prettier, ["--stdin-filepath", rel]);
            if (ext is ".json" && prefer != "prettier") return new Formatter("JSON", Formatter.BuiltIn, []);
            if (onPath("npx") is { } npx) return new Formatter("Prettier", npx, ["--yes", "prettier", "--stdin-filepath", rel], Downloads: true);
            return null;
        }
        if (ext is ".rs" && onPath("rustfmt") is { } rustfmt) return new Formatter("rustfmt", rustfmt, ["--emit", "stdout", "--edition", Projects.RustProject.Edition(repo, rel, read)]);
        if (ext is ".go" && onPath("gofmt") is { } gofmt) return new Formatter("gofmt", gofmt, []);
        return null;
    }

    /// <summary>
    /// black or ruff, whichever the project picked (<paramref name="prefer"/>) or sets up (pyproject.toml's
    /// [tool.black] / [tool.ruff]; ruff when it says neither): its .venv's, then PATH's, then the other one, then
    /// through uvx.
    /// </summary>
    private static Formatter? Python(string repo, string rel, Func<string, bool> exists, Func<string, string?> onPath, Func<string, string?> read, string? prefer)
    {
        var project = read(Path.Combine(repo, "pyproject.toml")) ?? "";
        var black = prefer switch
        {
            "black" => true,
            "ruff" => false,
            _ => project.Contains("[tool.black]", StringComparison.Ordinal) && !project.Contains("[tool.ruff", StringComparison.Ordinal),
        };
        string[] BlackArgs() => ["-q", "--stdin-filename", rel, "-"];
        string[] RuffArgs() => ["format", "--stdin-filename", rel, "-"];
        string? Local(string tool) => new[] { ".venv", "venv", "env" }
            .Select(v => Path.Combine(repo, v, "Scripts", tool + ".exe")).FirstOrDefault(exists);
        Formatter? Installed(string tool) => (Local(tool) ?? onPath(tool)) is { } exe
            ? new Formatter(tool, exe, tool == "black" ? BlackArgs() : RuffArgs())
            : null;
        var (first, second) = black ? ("black", "ruff") : ("ruff", "black");
        if ((Installed(first) ?? Installed(second)) is { } found) return found;
        if (onPath("uvx") is { } uvx) return new Formatter(first, uvx, [first, .. first == "black" ? BlackArgs() : RuffArgs()], Downloads: true);
        return null;
    }

    /// <summary>A Python file: .py, .pyi or .pyw.</summary>
    public static bool IsPython(string rel) => Path.GetExtension(rel).ToLowerInvariant() is ".py" or ".pyi" or ".pyw";

    /// <summary>
    /// Optimize Imports (Ctrl+Alt+O) for <paramref name="rel"/>, or null when Crew has nothing for its type (Python
    /// only): ruff sorting them as isort does and dropping the unused ones (its I and F401 fixes, with the project's own
    /// settings), else isort; the .venv's first, then PATH's, then ruff through uvx. A project that configures isort and
    /// not ruff (pyproject.toml's [tool.isort], .isort.cfg, setup.cfg's or tox.ini's [isort]) gets isort, its own rules:
    /// the .venv's, PATH's, then through uvx, and ruff only when there's no other way. Text in on stdin, out on stdout,
    /// as a <see cref="Formatter"/>. <paramref name="read"/> reads a project file (null when it isn't there).
    /// </summary>
    public static Formatter? Imports(string repo, string rel, Func<string, bool> exists, Func<string, string?> onPath, Func<string, string?> read)
    {
        if (!IsPython(rel)) return null;
        string[] RuffArgs() => ["check", "--fix-only", "--select", "I,F401", "--stdin-filename", rel, "-"];
        string[] IsortArgs() => ["--filename", rel, "-"];
        string? Find(string tool) => new[] { ".venv", "venv", "env" }
            .Select(v => Path.Combine(repo, v, "Scripts", tool + ".exe")).FirstOrDefault(exists) ?? onPath(tool);
        if (UsesIsort(repo, exists, read))
        {
            if (Find("isort") is { } own) return new Formatter("isort", own, IsortArgs());
            if (onPath("uvx") is { } uvxIsort) return new Formatter("isort", uvxIsort, ["isort", .. IsortArgs()], Downloads: true);
        }
        if (Find("ruff") is { } ruff) return new Formatter("ruff", ruff, RuffArgs());
        if (Find("isort") is { } isort) return new Formatter("isort", isort, IsortArgs());
        if (onPath("uvx") is { } uvx) return new Formatter("ruff", uvx, ["ruff", .. RuffArgs()], Downloads: true);
        return null;
    }

    /// <summary>Whether the project sorts its imports with isort: it configures isort, and not ruff.</summary>
    private static bool UsesIsort(string repo, Func<string, bool> exists, Func<string, string?> read)
    {
        var project = read(Path.Combine(repo, "pyproject.toml")) ?? "";
        if (project.Contains("[tool.ruff", StringComparison.Ordinal) || exists(Path.Combine(repo, "ruff.toml")) || exists(Path.Combine(repo, ".ruff.toml")))
            return false;
        static bool Section(string? text, params string[] names) =>
            text is not null && text.Split('\n').Any(l => names.Contains(l.Trim(), StringComparer.Ordinal));
        return Section(project, "[tool.isort]")
            || exists(Path.Combine(repo, ".isort.cfg"))
            || Section(read(Path.Combine(repo, "setup.cfg")), "[isort]", "[tool:isort]")
            || Section(read(Path.Combine(repo, "tox.ini")), "[isort]", "[tool:isort]");
    }

    /// <summary>
    /// A project file's text, or null when it isn't there or can't be read (no access, locked by another program):
    /// reading the project's settings never stops what asked for them.
    /// </summary>
    public static string? ReadFile(string path)
    {
        try { return File.Exists(path) ? File.ReadAllText(path) : null; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException) { return null; }
    }

    /// <summary>A program on PATH: its .exe, .cmd or .bat (null when there's none).</summary>
    public static string? OnPath(string name)
    {
        foreach (var dir in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
            foreach (var ext in new[] { ".exe", ".cmd", ".bat" })
            {
                try
                {
                    var full = Path.Combine(dir.Trim('"'), name + ext);
                    if (File.Exists(full)) return full;
                }
                catch (ArgumentException) { }
            }
        return null;
    }

    /// <summary>How long a formatter may run: one fetched first (uvx, npx) has 3 minutes for its first download, any other 60 s.</summary>
    public static TimeSpan Limit(Formatter f) => f.Downloads ? TimeSpan.FromMinutes(3) : TimeSpan.FromSeconds(60);

    /// <summary>
    /// Runs the formatter on <paramref name="text"/> in <paramref name="folder"/> (where it finds the project's
    /// settings). Ok with the formatted text, or not with the formatter's own words. Past its <see cref="Limit"/>
    /// (<paramref name="limit"/> instead when given) it is stopped, its process tree killed, and not waited for, even
    /// when a process it started keeps its output open: the answer is that it took too long.
    /// </summary>
    public static async Task<(bool Ok, string Text, string Error)> RunAsync(Formatter f, string text, string folder, CancellationToken ct, TimeSpan? limit = null)
    {
        if (f.Exe == Formatter.BuiltIn) return Json(text);
        if (f.Exe == Formatter.Page) return (false, text, $"{f.Name} formats in the code view: try again in a moment");
        var script = f.Exe.EndsWith(".cmd", StringComparison.OrdinalIgnoreCase) || f.Exe.EndsWith(".bat", StringComparison.OrdinalIgnoreCase);
        var start = new ProcessStartInfo(script ? Path.Combine(Environment.SystemDirectory, "cmd.exe") : f.Exe)
        {
            WorkingDirectory = folder,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardInputEncoding = new UTF8Encoding(false),
            StandardOutputEncoding = new UTF8Encoding(false),
            StandardErrorEncoding = new UTF8Encoding(false),
        };
        if (script) { start.ArgumentList.Add("/c"); start.ArgumentList.Add(f.Exe); }
        foreach (var a in f.Args) start.ArgumentList.Add(a);
        start.Environment["PYTHONIOENCODING"] = "utf-8";
        start.Environment["NO_COLOR"] = "1";
        using var p = Process.Start(start) ?? throw new InvalidOperationException($"{f.Name} didn't start.");
        var time = limit ?? Limit(f);
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var work = Exchange(p, text, stop.Token);
        if (await Task.WhenAny(work, Task.Delay(time, ct)) != work)
        {
            ct.ThrowIfCancellationRequested();
            stop.Cancel();
            try { p.Kill(entireProcessTree: true); }
            catch (Exception x) when (x is InvalidOperationException or System.ComponentModel.Win32Exception) { } // ended meanwhile
            _ = work.ContinueWith(t => _ = t.Exception, TaskScheduler.Default); // ends when its pipes close; nothing waits for it
            return (false, text, $"{f.Name} took over {(time.TotalSeconds >= 60 ? $"{time.TotalMinutes:0.#} min" : $"{time.TotalSeconds:0.#} s")}: stopped");
        }
        var (o, e) = await work;
        return p.ExitCode == 0 && o.Length > 0 ? (true, o, "") : (false, text, FirstLine(e.Length > 0 ? e : o) ?? $"{f.Name} stopped with code {p.ExitCode}.");
    }

    /// <summary>The text in, the output and errors out, once the process has ended.</summary>
    private static async Task<(string Out, string Err)> Exchange(Process p, string text, CancellationToken ct)
    {
        var output = p.StandardOutput.ReadToEndAsync(ct);
        var errors = p.StandardError.ReadToEndAsync(ct);
        await p.StandardInput.WriteAsync(text.AsMemory(), ct);
        p.StandardInput.Close();
        await p.WaitForExitAsync(ct);
        return (await output, await errors);
    }

    /// <summary>The first line that says something (formatters print their error after a blank line or a banner).</summary>
    private static string? FirstLine(string s) =>
        s.Split('\n').Select(l => l.Trim()).FirstOrDefault(l => l.Length > 0 && !l.StartsWith("Installed ", StringComparison.Ordinal) && !l.StartsWith("Resolved ", StringComparison.Ordinal));

    /// <summary>JSON laid out with the file's own indent (two spaces when it has none) and line ends.</summary>
    public static (bool Ok, string Text, string Error) Json(string text)
    {
        JsonNode? node;
        try { node = JsonNode.Parse(text, documentOptions: new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true }); }
        catch (JsonException ex) { return (false, text, ex.Message); }
        var indent = text.Split('\n').Select(l => l.TrimEnd('\r')).Select(l => l[..^l.TrimStart().Length]).FirstOrDefault(i => i.Length > 0) ?? "  ";
        var options = new JsonSerializerOptions
        {
            WriteIndented = true,
            IndentCharacter = indent[0] == '\t' ? '\t' : ' ',
            IndentSize = indent[0] == '\t' ? 1 : Math.Clamp(indent.Length, 1, 8),
            Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        };
        var eol = text.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
        var laid = (node?.ToJsonString(options) ?? "null").Replace("\r\n", "\n").Replace("\n", eol);
        return (true, laid + (text.EndsWith('\n') ? eol : ""), "");
    }
}
