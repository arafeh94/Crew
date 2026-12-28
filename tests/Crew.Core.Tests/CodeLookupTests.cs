using Crew.Core.Ai;
using Crew.Core.Git;

namespace Crew.Core.Tests;

public class CodeLookupTests
{
    [Fact]
    public async Task A_setting_is_found_where_its_class_sets_it()
    {
        var dir = Directory.CreateTempSubdirectory("crew-lookup-").FullName;
        try
        {
            var git = new ProcessGitRunner();
            await git.RunAsync(dir, ["init", "-q"], CancellationToken.None);
            Directory.CreateDirectory(Path.Combine(dir, "app"));
            File.WriteAllText(Path.Combine(dir, "settings.py"), "import os\n\nclass Base:\n    REGION = 'x'\n\nclass Settings(Base):\n    A = dict(\n        ZONE=1,\n    )\n    ZONE = os.getenv('ZONE')\n    port: int = 3\n\nsettings = Settings()\nMAX_ROWS = 5\n");
            File.WriteAllText(Path.Combine(dir, "app", "other.py"), "class Other:\n    ZONE = 1\n\ndef port():\n    pass\n");
            await git.RunAsync(dir, ["add", "."], CancellationToken.None);
            var lookup = new CodeLookup(git);
            async Task<(string?, int)> At(string name, string? on, string imports) =>
                await lookup.ValueAsync(dir, "", name, "app/sub.py", imports, on, CancellationToken.None) is { } h ? (h.Path, h.Line) : (null, 0);

            Assert.Equal(("settings.py", 10), await At("ZONE", "Settings", "from settings import Settings")); // not the ZONE=1 argument, nor Other's
            Assert.Equal(("settings.py", 4), await At("REGION", "Settings", "from settings import Settings")); // the class it extends
            Assert.Equal(("settings.py", 11), await At("port", "settings", "from settings import settings")); // an object made from it
            Assert.Equal(("settings.py", 14), await At("MAX_ROWS", null, "from settings import MAX_ROWS"));
            Assert.Equal(("settings.py", 14), await At("MAX_ROWS", "settings", "import settings"));
            Assert.Equal((null, 0), await At("ZONE", "thing", "")); // no guess
        }
        finally
        {
            foreach (var f in Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories)) File.SetAttributes(f, FileAttributes.Normal);
            Directory.Delete(dir, true);
        }
    }

    [Theory]
    [InlineData("file_service", true)]
    [InlineData("_private2", true)]
    [InlineData("2fast", false)]
    [InlineData("a.b", false)]
    [InlineData("x|y", false)]
    [InlineData("", false)]
    public void Only_identifiers_are_looked_up(string name, bool ok) => Assert.Equal(ok, CodeLookup.IsName(name));

    [Fact]
    public void Grep_lines_on_a_commit_become_hits()
    {
        var hits = CodeLookup.Parse("abc123:app/services/storage.py:42:def file_service() -> FileService:\r\nabc123:web/x.ts:7:export function file_service(a: string) {\n", "abc123");
        Assert.Equal(new[] { new CodeHit("app/services/storage.py", 42, "def file_service() -> FileService:"), new CodeHit("web/x.ts", 7, "export function file_service(a: string) {") }, hits);
    }

    [Fact]
    public void The_module_the_file_imports_from_comes_first()
    {
        var hits = new[] { new CodeHit("app/a.py", 3, "def guard():"), new CodeHit("app/core/tenant.py", 31, "class TenantGuard:") };
        var source = "from app.core.tenant import TenantGuard, other\nimport os\n";
        Assert.Equal("app/core/tenant.py", CodeLookup.Rank(hits, "TenantGuard", "app/crud/files.py", source)[0].Path);
    }

    [Fact]
    public void Parenthesized_aliased_and_relative_imports_are_followed()
    {
        var source = "from ..core.tenant import (\n    Other,\n    TenantGuard as Guard,\n)\nfrom .storage import file_service\n";
        Assert.Equal(new[] { "app/core/tenant" }, CodeLookup.ImportedFrom("Guard", "app/crud/files.py", source));
        Assert.Equal(new[] { "app/crud/storage" },CodeLookup.ImportedFrom("file_service", "app/crud/files.py", source));
        Assert.Empty(CodeLookup.ImportedFrom("os", "app/crud/files.py", source));
    }

    [Fact]
    public void Without_an_import_the_same_folder_then_the_shortest_path_wins()
    {
        var hits = new[] { new CodeHit("lib/deep/inner/util.py", 1, "def make():"), new CodeHit("tools/util.py", 1, "def make():"), new CodeHit("app/crud/util.py", 9, "def make():") };
        Assert.Equal("app/crud/util.py", CodeLookup.Rank(hits, "make", "app/crud/files.py", "")[0].Path);
        Assert.Equal("tools/util.py", CodeLookup.Rank(hits, "make", "other/files.py", "")[0].Path);
    }

    [Fact]
    public async Task No_match_is_an_empty_list_and_a_bad_name_never_reaches_git()
    {
        var git = new GrepRunner();
        Assert.Empty(await new CodeLookup(git).FindAsync("repo", "abc", "missing", "a.py", "", CancellationToken.None));
        Assert.Empty(await new CodeLookup(git).FindAsync("repo", "abc", "x; rm", "a.py", "", CancellationToken.None));
        Assert.Single(git.Ran);
    }

    [Fact]
    public async Task The_left_side_is_read_where_the_branch_left_its_base()
    {
        var git = new GrepRunner();
        var range = new DiffRange("r", "repo", "feat/x", "refs/heads/feat/x", "dev", "refs/remotes/origin/dev");
        await new CodeLookup(git).CommitAsync(range, left: true, CancellationToken.None);
        await new CodeLookup(git).CommitAsync(range, left: false, CancellationToken.None);
        Assert.Equal(new[] { "merge-base refs/remotes/origin/dev refs/heads/feat/x", "rev-parse refs/heads/feat/x" }, git.Ran);
    }

    [Theory]
    [InlineData("        return FederationService(db).", "FederationService")]
    [InlineData("        modules = self.repository.", "repository")]
    [InlineData("x = rows[a(1)](2).", "rows")]
    [InlineData("  return api?.", "api")]
    [InlineData("self.", "self")]
    [InlineData("return ", null)]
    [InlineData("    .", "")]
    public void What_a_method_is_called_on(string before, string? on) => Assert.Equal(on, CodeLookup.Receiver(before));

    private const string Dir = "app/modules/federation/";

    [Fact]
    public void A_method_is_looked_for_where_its_receiver_comes_from()
    {
        var hits = new[] { new CodeHit("app/x.py", 1, "def list_all(self):"), new CodeHit(Dir + "repository.py", 25, "    def list_all(self):"), new CodeHit(Dir + "service.py", 67, "    def list_all(self):") };
        string Best(string from, string source, string on) => CodeLookup.Rank(hits, "list_all", Dir + from, source, on)[0].Path;
        Assert.Equal(Dir + "service.py", Best("router.py", "from app.modules.federation.service import FederationService\n", "FederationService"));
        Assert.Equal(Dir + "repository.py", Best("service.py", "from app.modules.federation.repository import FederationRepository\n", "repository")); // not itself
        Assert.Equal(Dir + "service.py", Best("router.py", "from app.modules.federation.service import FederationService\n", "svc")); // a variable: an imported module
    }

    [Fact]
    public async Task Usages_leave_out_calls_on_another_class_with_the_same_method()
    {
        var git = new Canned(args => args.Contains("-E") ? $"c:{Dir}repository.py:25:    def list_all(self):\nc:{Dir}service.py:67:    def list_all(self):\n"
            : args.Contains("FederationService") ? $"c:{Dir}router.py:9:import\nc:{Dir}service.py:30:class FederationService:\n"
            : $"c:{Dir}repository.py:25:    def list_all(self):\nc:{Dir}router.py:41:        return FederationService(db).list_all()\n"
              + $"c:{Dir}service.py:67:    def list_all(self):\nc:{Dir}service.py:68:        modules = self.repository.list_all()\nc:app/other.py:3:    things.list_all()\n");
        var used = await new CodeLookup(git).UsagesAsync("repo", "c", "list_all", Dir + "service.py", "FederationService", CancellationToken.None);
        Assert.Equal([new CodeHit(Dir + "router.py", 41, "        return FederationService(db).list_all()")], used);
        Assert.All(git.Ran, r => Assert.EndsWith("-- *.py", r));
    }

    [Fact]
    public async Task A_functions_usages_skip_its_definition_comments_and_imports_of_files_that_use_it()
    {
        var git = new Canned(args => args.Contains("-E") ? "c:a.py:1:def make():\n" : "c:a.py:1:def make():\nc:b.py:1:from a import make\nc:b.py:5:x = make()\nc:c.py:2:from a import make\nc:d.py:9:# make\n");
        var used = await new CodeLookup(git).UsagesAsync("repo", "c", "make", "a.py", "", CancellationToken.None);
        Assert.Equal(["b.py:5", "c.py:2"], used.Select(h => $"{h.Path}:{h.Line}"));
    }

    [Fact]
    public async Task Files_are_read_whole_in_one_command_also_before_a_commit()
    {
        var git = new Canned(_ => "a.py:1:one\na.py:2:\na.py:3:x: int\nb.py:1:two\n");
        var texts = await new CodeLookup(git).TextsAsync("repo", "", ["a.py", "b.py"], CancellationToken.None);
        Assert.Equal("one\n\nx: int", texts["a.py"]);
        Assert.Equal("two", texts["b.py"]);
        Assert.Equal("grep -I -n --untracked -e  -- :(literal)a.py :(literal)b.py", Assert.Single(git.Ran));
    }

    private sealed class Canned(Func<IReadOnlyList<string>, string> answer) : IGitRunner
    {
        public List<string> Ran { get; } = [];
        public Task<string> RunAsync(string repo, IReadOnlyList<string> args, CancellationToken ct)
        {
            lock (Ran) Ran.Add(string.Join(" ", args));
            return Task.FromResult(answer(args));
        }
    }

    private sealed class GrepRunner : IGitRunner
    {
        public List<string> Ran { get; } = [];
        public Task<string> RunAsync(string repo, IReadOnlyList<string> args, CancellationToken ct)
        {
            Ran.Add(string.Join(" ", args));
            return args[0] == "grep" ? Task.FromException<string>(new InvalidOperationException("exit 1")) : Task.FromResult("abc\n");
        }
    }
}

public class DiffDiscussTests
{
    private static readonly DiffRange Range = new("r", "repo", "feat/x", "refs/heads/feat/x", "dev", "origin/dev");

    [Fact]
    public void Files_named_in_the_thread_are_read_once_without_the_current_one()
    {
        var named = DiffDiscuss.Referenced(
            ["The guard is TenantGuard in app/core/tenant.py: see app/core/tenant.py:31.", "Also models.py and e.g. this, and app/crud/files.py.", "v1.2 and notes.txt"],
            "app/crud/files.py");
        Assert.Equal(new[] { "app/core/tenant.py", "models.py" }, named);
    }

    [Fact]
    public void A_bare_file_name_resolves_only_when_one_file_has_it()
    {
        string[] repo = ["app/core/tenant.py", "app/a/models.py", "app/b/models.py"];
        Assert.Equal("app/core/tenant.py", DiffDiscuss.Resolve("tenant.py", repo));
        Assert.Equal("app/core/tenant.py", DiffDiscuss.Resolve("app/core/tenant.py", repo));
        Assert.Null(DiffDiscuss.Resolve("models.py", repo));
    }

    [Fact]
    public void The_prompt_holds_the_thread_the_change_and_the_named_files()
    {
        var f = new DiffFile(Range, "app/crud/files.py", null, 'M', 1, 0);
        IReadOnlyList<DiffRow> rows = [new DiffRow(null, null, 96, "self._query_owned(None)", DiffKind.Added)];
        var t = new ReviewThread("T1", f.Path, 96, false, null,
            [new ThreadNote(1, "Claude", DateTimeOffset.Now, "No tenant filter here.", true, "risk"), new ThreadNote(2, "arafeh", DateTimeOffset.Now, "TenantGuard adds it.", false)]);
        var prompt = DiffDiscuss.Prompt("PROJ-1", f, rows, t, new Dictionary<string, string> { ["app/core/tenant.py"] = "class TenantGuard:\n    pass" });
        Assert.Contains("[Crew AI (you)] No tenant filter here.", prompt);
        Assert.Contains("[arafeh] TenantGuard adds it.", prompt);
        Assert.Contains("+ self._query_owned(None)", prompt);
        Assert.Contains("=== app/core/tenant.py", prompt);
        Assert.Contains("    1  class TenantGuard:", prompt);
    }

    [Theory]
    [InlineData("{\"answer\": \"You're right: resolve it.\"}", "You're right: resolve it.")]
    [InlineData("You're right: resolve it.", "You're right: resolve it.")]
    public void The_answer_is_read_from_json_or_plain_text(string raw, string expected)
    {
        Assert.True(DiffDiscuss.TryParse(new AskResult(raw, null, null, null, null, 0), out var answer));
        Assert.Equal(expected, answer);
    }

    [Fact]
    public void Claudes_answer_reads_back_as_Claudes()
    {
        var (text, claude, _, _) = PrComments.Read(PrComments.AnswerBody("You're right."));
        Assert.True(claude);
        Assert.Equal("You're right.", text);
    }
}
