using Crew.Core.Git;

namespace Crew.Core.Tests;

/// <summary>The Files tab's search popup: the repo's classes and functions, and how names and files match what's typed.</summary>
public class RepoSymbolsTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "crew-symbols-" + Guid.NewGuid().ToString("N")[..8]);
    private readonly ProcessGitRunner _git = new();

    public RepoSymbolsTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        try
        {
            foreach (var f in Directory.EnumerateFiles(_root, "*", SearchOption.AllDirectories)) File.SetAttributes(f, FileAttributes.Normal);
            Directory.Delete(_root, true);
        }
        catch (IOException) { }
    }

    private static SearchHit Line(string text, string path = "a.py", int line = 1) => new(path, line, 1, text);

    [Fact]
    public void Definition_lines_become_symbols_of_their_kind()
    {
        var found = RepoSymbols.Parse([
            Line("class SttTokenResponse(BaseModel):", "app/schema.py", 3),
            Line("    async def create_stt_token(self) -> SttTokenResponse:", "app/router.py", 35),
            Line("export default function useThing() {", "web/a.ts", 1),
            Line("export interface Props {", "web/a.ts", 9),
            Line("public sealed class GitPage", "src/GitPage.cs", 20),
            Line("fn main() {", "src/main.rs", 1),
        ]);
        Assert.Equal(
        [
            new RepoSymbol("SttTokenResponse", SymbolKind.Class, "app/schema.py", 3, "class SttTokenResponse(BaseModel):", 7),
            new RepoSymbol("create_stt_token", SymbolKind.Function, "app/router.py", 35, "async def create_stt_token(self) -> SttTokenResponse:", 15),
            new RepoSymbol("useThing", SymbolKind.Function, "web/a.ts", 1, "export default function useThing() {", 25),
            new RepoSymbol("Props", SymbolKind.Class, "web/a.ts", 9, "export interface Props {", 18),
            new RepoSymbol("GitPage", SymbolKind.Class, "src/GitPage.cs", 20, "public sealed class GitPage", 21),
            new RepoSymbol("main", SymbolKind.Function, "src/main.rs", 1, "fn main() {", 4),
        ], found);
    }

    [Fact]
    public void Prose_that_starts_like_a_definition_is_left_out()
    {
        Assert.Empty(RepoSymbols.Parse([Line("    class names are matched by the router"), Line("def"), Line("classic is a word")]));
    }

    [Fact]
    public void Variables_are_the_names_set_at_a_file_s_top()
    {
        var found = RepoSymbols.Parse([
            Line("ROUTER = APIRouter(prefix='/auth')", "app/auth/router.py", 4),
            Line("settings: Settings = get_settings()", "app/config.py", 9),
            Line("export const apiBase = '/api';", "web/api.ts", 1),
            Line("let count: number;", "web/a.ts", 2),
            Line("pub static MAX_SIZE: usize = 10;", "src/lib.rs", 3),
            Line("const Timeout = 5", "main.go", 7),
            Line("val greeting = \"hi\"", "App.kt", 1),
        ]);
        Assert.Equal(
        [
            ("ROUTER", "app/auth/router.py", 1), ("settings", "app/config.py", 1), ("apiBase", "web/api.ts", 14),
            ("count", "web/a.ts", 5), ("MAX_SIZE", "src/lib.rs", 12), ("Timeout", "main.go", 7), ("greeting", "App.kt", 5),
        ], found.Select(s => (s.Name, s.Path, s.Column)));
        Assert.All(found, s => Assert.Equal(SymbolKind.Variable, s.Kind));
    }

    [Fact]
    public void Lines_that_only_look_like_a_variable_aren_t_one()
    {
        Assert.Empty(RepoSymbols.Parse([
            Line("    local = 1"), // inside a function or class
            Line("else: x = 1"),
            Line("const int limit = 3;", "a.c"), // C: the type, not the name
            Line("var timeout int", "main.go"),
            Line("static mut COUNTER: u32 = 0;", "src/lib.rs"),
            Line("key: a => b", "web/a.ts"),
            Line("x == 1"),
            Line("if x = 1"),
        ]));
    }

    [Fact]
    public void Names_rank_whole_then_start_then_initials_then_anywhere()
    {
        Assert.Equal(400, RepoSymbols.Score("Router", "router"));
        Assert.Equal(300, RepoSymbols.Score("router_v2", "rout"));
        Assert.Equal(200, RepoSymbols.Score("SttTokenResponse", "STR"));
        Assert.Equal(200, RepoSymbols.Score("get_token_usage", "gtu"));
        Assert.Equal(200, RepoSymbols.Score("HTTPServer", "hs"));
        Assert.Equal(170, RepoSymbols.Score("create_stt_token", "stt"));
        Assert.Equal(100, RepoSymbols.Score("backfill", "fill"));
        Assert.Equal(0, RepoSymbols.Score("router", "xyz"));
        Assert.Equal(["Stt", "Token", "Response"], RepoSymbols.Words("SttTokenResponse").Select(w => w.Text));
        Assert.Equal(["HTTP", "Server", "2"], RepoSymbols.Words("HTTPServer2").Select(w => w.Text));
        Assert.Equal(["get", "token", "usage"], RepoSymbols.Words("get_token_usage").Select(w => w.Text));
    }

    [Fact]
    public void Find_keeps_the_kind_asked_and_puts_the_best_first()
    {
        RepoSymbol S(string name, SymbolKind kind) => new(name, kind, "a.py", 1, "", 1);
        var all = new[] { S("create_stt_token", SymbolKind.Function), S("SttTokenResponse", SymbolKind.Class), S("Stt", SymbolKind.Class) };
        Assert.Equal(["Stt", "SttTokenResponse", "create_stt_token"], RepoSymbols.Find(all, "stt").Select(s => s.Name));
        Assert.Equal(["create_stt_token"], RepoSymbols.Find(all, "stt", SymbolKind.Function).Select(s => s.Name));
        Assert.Empty(RepoSymbols.Find(all, "  "));
    }

    [Fact]
    public void Files_match_by_name_and_by_path_with_a_slash()
    {
        var paths = new[] { "app/modules/speech_to_text/router.py", "app/router_old.py", "docs/routing.md", "app/main.py" };
        Assert.Equal(["app/modules/speech_to_text/router.py", "app/router_old.py"], RepoSymbols.Files(paths, "router"));
        Assert.Equal(["app/modules/speech_to_text/router.py"], RepoSymbols.Files(paths, "speech_to_text/"));
        Assert.Equal(["app/main.py"], RepoSymbols.Files(paths, "main.py"));
    }

    [Fact]
    public void A_module_s_names_are_its_top_level_ones_found_by_its_path_or_the_end_of_one()
    {
        var all = RepoSymbols.Parse([
            Line("class Repo:", "src/app/db.py", 1),
            Line("    def list_all(self):", "src/app/db.py", 2),
            Line("def connect(url):", "src/app/db.py", 5),
            Line("    def retry():", "src/app/db.py", 6),
            Line("ENGINE = create_engine()", "src/app/db.py", 9),
            Line("def connect():", "tests/app/db.py", 1),
            Line("def helper():", "app/utils.py", 1),
            Line("export function api() {", "web/lib/api.ts", 1),
            Line("function local() {", "web/lib/api.ts", 3),
            Line("export const base = '/api';", "web/lib/api.ts", 5),
            Line("function only() {", "web/lib/plain.js", 1),
        ]);
        // app/db.py: no such path, so the shortest that ends with it; a method and a nested function aren't the module's.
        Assert.Equal(["Repo", "connect", "ENGINE"], RepoSymbols.ModuleNames(all, ["app/db.py", "app/db/__init__.py"]).Select(s => s.Name));
        Assert.Equal(["helper"], RepoSymbols.ModuleNames(all, ["app/utils.py"]).Select(s => s.Name));
        Assert.Equal(["api", "base"], RepoSymbols.ModuleNames(all, ["web/lib/api.ts", "web/lib/api.tsx"]).Select(s => s.Name)); // exported only
        Assert.Equal(["only"], RepoSymbols.ModuleNames(all, ["web/lib/plain.ts", "web/lib/plain.js"]).Select(s => s.Name)); // exports nothing: all
        Assert.Empty(RepoSymbols.ModuleNames(all, ["numpy.py", "numpy/__init__.py"]));
    }

    [Fact]
    public async Task Git_grep_reads_definitions_in_code_files_only()
    {
        await _git.RunAsync(_root, ["init", "-q"], CancellationToken.None);
        Directory.CreateDirectory(Path.Combine(_root, "app"));
        File.WriteAllText(Path.Combine(_root, "app", "router.py"), "class Router:\n    def route(self):\n        pass\n\n\nROUTER = Router()\n");
        File.WriteAllText(Path.Combine(_root, "notes.md"), "class Router is described here\n");
        var symbols = await new GitWorkbench(_git).SymbolsAsync(_root, CancellationToken.None);
        Assert.Equal([("Router", SymbolKind.Class, 1), ("route", SymbolKind.Function, 2), ("ROUTER", SymbolKind.Variable, 6)], symbols.Select(s => (s.Name, s.Kind, s.Line)));
        Assert.All(symbols, s => Assert.Equal("app/router.py", s.Path));
    }
}
