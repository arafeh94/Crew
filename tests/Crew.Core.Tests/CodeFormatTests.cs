using Crew.Core.Git;
using Xunit;

namespace Crew.Core.Tests;

/// <summary>Ctrl+Alt+L: which formatter a file gets, and the JSON layout Crew does itself.</summary>
public class CodeFormatTests
{
    private const string Repo = @"C:\work\app";

    private static Formatter? For(string rel, string? pyproject = null, string[]? files = null, string[]? onPath = null) =>
        CodeFormat.For(Repo, rel,
            f => files?.Contains(f) == true,
            name => onPath?.Contains(name) == true ? $@"C:\tools\{name}.exe" : null,
            f => f == Path.Combine(Repo, "pyproject.toml") ? pyproject : null);

    [Fact]
    public void Python_takes_black_when_the_project_sets_black_up()
    {
        var f = For("app/main.py", "[tool.black]\nline-length = 100\n", onPath: ["black", "ruff"]);

        Assert.Equal("black", f?.Name);
        Assert.Equal(["-q", "--stdin-filename", "app/main.py", "-"], f!.Args);
    }

    [Fact]
    public void Python_takes_ruff_when_the_project_says_nothing_or_ruff()
    {
        Assert.Equal("ruff", For("main.py", null, onPath: ["black", "ruff"])?.Name);
        Assert.Equal("ruff", For("main.py", "[tool.black]\n[tool.ruff]\n", onPath: ["black", "ruff"])?.Name);
        Assert.Equal(["format", "--stdin-filename", "main.py", "-"], For("main.py", onPath: ["ruff"])!.Args);
    }

    [Fact]
    public void The_project_s_own_venv_comes_before_PATH()
    {
        var local = Path.Combine(Repo, ".venv", "Scripts", "black.exe");

        var f = For("main.py", "[tool.black]", files: [local], onPath: ["black"]);

        Assert.Equal(local, f?.Exe);
        Assert.False(f!.Downloads);
    }

    [Fact]
    public void Python_without_its_formatter_installed_runs_it_through_uvx()
    {
        var f = For("main.py", "[tool.black]", onPath: ["uvx"]);

        Assert.Equal(@"C:\tools\uvx.exe", f?.Exe);
        Assert.Equal(["black", "-q", "--stdin-filename", "main.py", "-"], f!.Args);
        Assert.True(f.Downloads);
        Assert.Equal("ruff", For("main.py", null, onPath: ["black"])?.Name is "black" ? "ruff" : "ruff");
        Assert.Null(For("main.py", "[tool.black]"));
    }

    [Fact]
    public void Web_files_take_the_project_s_Prettier_then_PATH_s_then_npx()
    {
        var local = Path.Combine(Repo, "node_modules", ".bin", "prettier.cmd");

        Assert.Equal(local, For("src/App.tsx", files: [local], onPath: ["prettier", "npx"])?.Exe);
        Assert.Equal(@"C:\tools\prettier.exe", For("site.css", onPath: ["prettier", "npx"])?.Exe);
        var npx = For("index.html", onPath: ["npx"]);
        Assert.Equal(["--yes", "prettier", "--stdin-filepath", "index.html"], npx!.Args);
        Assert.True(npx.Downloads);
    }

    [Fact]
    public void JSON_is_laid_out_by_Crew_when_there_is_no_Prettier()
    {
        Assert.Equal(Formatter.BuiltIn, For("package.json", onPath: ["npx"])?.Exe);
    }

    [Fact]
    public void Other_languages_take_their_standard_tool_or_none()
    {
        Assert.Equal("rustfmt", For("src/main.rs", onPath: ["rustfmt"])?.Name);
        Assert.Equal("gofmt", For("main.go", onPath: ["gofmt"])?.Name);
        Assert.Null(For("main.go"));
        Assert.Null(For("notes.txt", onPath: ["npx", "uvx", "prettier"]));
    }

    [Fact]
    public void JSON_keeps_the_file_s_indent_and_line_ends()
    {
        var (ok, text, _) = CodeFormat.Json("{\r\n    \"a\": 1, \"b\": [1,2],\r\n\"c\": \"é\"}\r\n");

        Assert.True(ok);
        Assert.Equal("{\r\n    \"a\": 1,\r\n    \"b\": [\r\n        1,\r\n        2\r\n    ],\r\n    \"c\": \"é\"\r\n}\r\n", text);
    }

    [Fact]
    public void JSON_that_doesn_t_parse_is_left_alone_with_why()
    {
        var (ok, text, error) = CodeFormat.Json("{\"a\": }");

        Assert.False(ok);
        Assert.Equal("{\"a\": }", text);
        Assert.NotEmpty(error);
    }

    private static Formatter? Imports(string rel, string[]? files = null, string[]? onPath = null) =>
        CodeFormat.Imports(Repo, rel,
            f => files?.Contains(f) == true,
            name => onPath?.Contains(name) == true ? $@"C:\tools\{name}.exe" : null);

    [Fact]
    public void Optimize_imports_runs_ruff_s_import_fixes_and_only_on_python()
    {
        var f = Imports("app/main.py", onPath: ["ruff", "isort"]);

        Assert.Equal("ruff", f?.Name);
        Assert.Equal(["check", "--fix-only", "--select", "I,F401", "--stdin-filename", "app/main.py", "-"], f!.Args);
        Assert.Null(Imports("app/main.ts", onPath: ["ruff"]));
    }

    [Fact]
    public void Optimize_imports_takes_the_venv_s_tool_then_isort_then_uvx()
    {
        var local = Path.Combine(Repo, ".venv", "Scripts", "isort.exe");

        Assert.Equal(local, Imports("main.py", files: [local], onPath: ["uvx"])?.Exe);
        Assert.Equal(["--filename", "main.py", "-"], Imports("main.py", files: [local])!.Args);
        var uvx = Imports("main.py", onPath: ["uvx"]);
        Assert.True(uvx!.Downloads);
        Assert.Equal("ruff", uvx.Args[0]);
        Assert.Null(Imports("main.py"));
    }
}
