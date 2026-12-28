using Crew.Core.Git;
using Crew.Core.Projects;
using Crew.Core.Runs;

namespace Crew.Core.Tests;

/// <summary>Rust projects: how a file and the project run, and the edition rustfmt formats with.</summary>
public class RustProjectTests
{
    private const string Repo = @"C:\work\app";

    private static Func<string, string?> Read(Dictionary<string, string> files) => f => files.GetValueOrDefault(Path.GetRelativePath(Repo, f).Replace('\\', '/'));

    private static readonly Dictionary<string, string> App = new()
    {
        ["Cargo.toml"] = "[package]\nname = \"app\" # the program\nedition = \"2024\"\n\n[[bin]]\nname = \"tool\"\npath = \"tools/tool.rs\"\n",
        ["src/main.rs"] = "fn main() {}",
        ["src/plain.rs"] = "pub fn a() {}",
        ["src/db/conn.rs"] = "#[cfg(test)]\nmod tests { #[tokio::test]\n async fn a() {} }",
        ["src/lib.rs"] = "#[test]\nfn a() {}",
        ["tests/big/main.rs"] = "",
        ["crates/core/Cargo.toml"] = "[package]\nname = \"core-lib\"\nedition.workspace = true\n",
        ["crates/core/src/lib.rs"] = "pub fn a() {}",
        ["crates/core/src/only.rs"] = "pub fn a() {}",
    };

    [Theory]
    [InlineData("src/main.rs", "Run main.rs", "cargo run --bin app")]
    [InlineData("src/bin/import.rs", "Run import.rs", "cargo run --bin import")]
    [InlineData("tools/tool.rs", "Run tool.rs", "cargo run --bin tool")]
    [InlineData("examples/demo.rs", "Run demo.rs", "cargo run --example demo")]
    [InlineData("tests/api.rs", "Test api.rs", "cargo test --test api")]
    [InlineData("tests/big/main.rs", "Test main.rs", "cargo test --test big")]
    [InlineData("benches/speed.rs", "Run speed.rs", "cargo bench --bench speed")]
    [InlineData("src/db/conn.rs", "Test conn.rs", "cargo test db::conn::")]
    [InlineData("src/lib.rs", "Test lib.rs", "cargo test")]
    [InlineData("src/plain.rs", "Run plain.rs", "cargo run --bin app")]
    [InlineData("crates/core/tests/it.rs", "Test it.rs", "cargo test --manifest-path crates/core/Cargo.toml --test it")]
    public void A_file_runs_as_what_cargo_makes_of_it(string rel, string title, string command)
    {
        var run = RunConfigs.Command(Repo, RunConfigs.Detect(Repo, rel, _ => false, _ => null)!, Read(App)).Run!;
        Assert.Equal((title, command), (run.Title, run.Command));
    }

    [Fact]
    public void A_library_s_module_without_tests_doesn_t_run()
    {
        Assert.Null(RustProject.RunOf(Repo, "crates/core/src/only.rs", Read(App)));
        Assert.Null(RustProject.RunOf(Repo, "tests/common/mod.rs", Read(App))); // what the tests share
        Assert.Equal("--test big", RustProject.RunOf(Repo, "tests/big/part.rs", Read(App))!.Target); // a part of a test: that test
        Assert.Contains("no program or tests", RunConfigs.Command(Repo, new RunConfig { File = "loose.rs", Kind = RunKinds.Rust }, _ => null).Problem);
    }

    [Fact]
    public void Arguments_go_to_the_program_and_a_working_folder_keeps_the_project()
    {
        var c = new RunConfig { File = "src/main.rs", Kind = RunKinds.Rust, Name = "main.rs", Args = "--port 80", WorkDir = "data" };
        var run = RunConfigs.Command(Repo, c, Read(App)).Run!;
        Assert.Equal((@"cargo run --manifest-path C:\work\app\Cargo.toml --bin app -- --port 80", @"C:\work\app\data"), (run.Command, run.Folder));
        c = new RunConfig { File = "tests/api.rs", Kind = RunKinds.Rust, Name = "api.rs", Args = "login" }; // a test's: which ones
        Assert.Equal("cargo test --test api login", RunConfigs.Command(Repo, c, Read(App)).Run!.Command);
    }

    [Fact]
    public void The_project_runs_its_program_a_workspace_its_web_server()
    {
        static (string, bool, string)? Guess(Dictionary<string, string> files) =>
            ProjectRuns.GuessRun(Repo, new ProjectInfo(ProjectKinds.Rust, ""), Read(files), "npm", files.Keys.ToList()) is { } g ? (g.Command, g.Web, g.Framework) : null;

        Assert.Equal(("cargo run", false, "Rust"), Guess(new() { ["Cargo.toml"] = "[package]\nname = \"one\"", ["src/main.rs"] = "" }));
        Assert.Equal(("cargo run --bin two", true, "Axum"),
            Guess(new() { ["Cargo.toml"] = "[package]\nname = \"two\"\n[dependencies]\naxum = \"0.8\"", ["src/main.rs"] = "", ["src/bin/other.rs"] = "" }));
        Assert.Equal(("cargo run", false, "Rust"),
            Guess(new() { ["Cargo.toml"] = "[package]\nname = \"two\"\ndefault-run = \"other\"", ["src/main.rs"] = "", ["src/bin/other.rs"] = "" }));
        Assert.Equal(("cargo run --manifest-path crates/server/Cargo.toml", true, "Actix Web"), Guess(new()
        {
            ["Cargo.toml"] = "[workspace]\nmembers = [\"crates/*\"]",
            ["crates/cli/Cargo.toml"] = "[package]\nname = \"cli\"", ["crates/cli/src/main.rs"] = "",
            ["crates/server/Cargo.toml"] = "[package]\nname = \"server\"\n[dependencies.actix-web]\nversion = \"4\"", ["crates/server/src/main.rs"] = "",
        }));
        Assert.Null(Guess(new() { ["Cargo.toml"] = "[package]\nname = \"lib\"", ["src/lib.rs"] = "" })); // a library has nothing to run
    }

    [Fact]
    public void Tests_of_every_package_when_the_top_one_is_a_package_too()
    {
        Assert.Equal("cargo test --workspace", RustProject.GuessTest("[package]\nname = \"a\"\n[workspace]\nmembers = []"));
        Assert.Equal("cargo test", RustProject.GuessTest("[workspace]\nmembers = [\"crates/*\"]"));
        Assert.Equal("cargo test", RustProject.GuessTest("[package]\nname = \"a\""));
    }

    [Fact]
    public void Rustfmt_takes_the_package_s_edition()
    {
        string Edition(string rel, Dictionary<string, string> files) =>
            CodeFormat.For(Repo, rel, _ => false, n => n == "rustfmt" ? "rustfmt.exe" : null, Read(files))!.Args[^1];
        Assert.Equal("2024", Edition("src/main.rs", App));
        Assert.Equal("2018", Edition("crates/x/src/lib.rs", new()
        {
            ["Cargo.toml"] = "[workspace]\n[workspace.package]\nedition = \"2018\"", ["crates/x/Cargo.toml"] = "[package]\nname = \"x\"\nedition = { workspace = true }",
        }));
        Assert.Equal("2021", Edition("loose.rs", []));
    }

    [Theory]
    [InlineData("listening on 127.0.0.1:3000", "http://127.0.0.1:3000")]
    [InlineData("Server running at 0.0.0.0:8080\n", "http://localhost:8080")]
    [InlineData("connecting to 127.0.0.1:5432", null)]
    public void An_address_printed_bare_is_read_too(string output, string? url) => Assert.Equal(url, ProjectRuns.LocalAddress(output));

    [Fact]
    public void Symbols_with_a_narrower_pub_const_fn_types_and_macros()
    {
        static SearchHit Line(string text, string path = "src/lib.rs") => new(path, 1, 1, text);
        Assert.Equal(["open", "size", "raw", "Id", "ask", "MAX", "COUNT"], RepoSymbols.Parse([
            Line("    pub(crate) async fn open(&self) {"), Line("pub const fn size() -> usize {"), Line("pub unsafe extern \"C\" fn raw() {"),
            Line("pub type Id = u64;"), Line("macro_rules! ask {"), Line("pub(super) const MAX: u8 = 1;"), Line("static mut COUNT: u8 = 0;"),
        ]).Select(s => s.Name));
        Assert.Empty(RepoSymbols.Parse([Line("type Id = string;", "web/a.ts")])); // as before
    }
}
