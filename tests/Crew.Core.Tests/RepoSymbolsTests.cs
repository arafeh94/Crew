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
        Assert.Empty(RepoSymbols.Parse([Line("    class names are matched by the router"), Line("def"), Line("classic = 1")]));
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
    public async Task Git_grep_reads_definitions_in_code_files_only()
    {
        await _git.RunAsync(_root, ["init", "-q"], CancellationToken.None);
        Directory.CreateDirectory(Path.Combine(_root, "app"));
        File.WriteAllText(Path.Combine(_root, "app", "router.py"), "class Router:\n    def route(self):\n        pass\n");
        File.WriteAllText(Path.Combine(_root, "notes.md"), "class Router is described here\n");
        var symbols = await new GitWorkbench(_git).SymbolsAsync(_root, CancellationToken.None);
        Assert.Equal([("Router", SymbolKind.Class, 1), ("route", SymbolKind.Function, 2)], symbols.Select(s => (s.Name, s.Kind, s.Line)));
        Assert.All(symbols, s => Assert.Equal("app/router.py", s.Path));
    }
}
