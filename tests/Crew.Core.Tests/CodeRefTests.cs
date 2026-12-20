using Crew.Core.Git;
using Xunit;

namespace Crew.Core.Tests;

/// <summary>Ask Claude's answers: which inline code names a place in a file, and which file of the repo it is.</summary>
public class CodeRefTests
{
    [Theory]
    [InlineData("app/main.py", "app/main.py", 0, 0)]
    [InlineData("tests/test_learning_events_listeners.py:104", "tests/test_learning_events_listeners.py", 104, 0)]
    [InlineData("app/main.py:42:7", "app/main.py", 42, 7)]
    [InlineData("src/App.tsx#L12", "src/App.tsx", 12, 0)]
    [InlineData("app/main.py line 9", "app/main.py", 9, 0)]
    [InlineData(@"app\modules\roles.py:3", @"app\modules\roles.py", 3, 0)]
    [InlineData("./scripts/run.ps1", "./scripts/run.ps1", 0, 0)]
    [InlineData(".env", ".env", 0, 0)]
    [InlineData("pyproject.toml", "pyproject.toml", 0, 0)]
    public void Places_in_files_are_read(string text, string path, int line, int col)
    {
        Assert.Equal(new CodeRef(path, line, col), CodeRef.Parse(text));
    }

    [Theory]
    [InlineData("monkeypatch.setattr(module, \"name\", replacement)")]
    [InlineData("SessionLocal()")]
    [InlineData("https://example.com/a.py")]
    [InlineData("_dbs[-1].rows")]
    [InlineData("pip install -r requirements.txt")]
    [InlineData("")]
    public void Code_and_sentences_are_not(string text)
    {
        Assert.Null(CodeRef.Parse(text));
    }

    [Fact]
    public void The_file_is_found_in_the_repo_or_beside_the_one_on_screen()
    {
        var repo = @"C:\work\app";
        string[] files = [@"C:\work\app\tests\test_a.py", @"C:\work\app\tests\conftest.py", @"C:\work\app\app\main.py"];
        bool Exists(string f) => files.Contains(f);

        Assert.Equal("tests/test_a.py", CodeRef.Parse("tests/test_a.py:3")!.In(repo, null, Exists));
        Assert.Equal("app/main.py", CodeRef.Parse(@"C:\work\app\app\main.py")!.In(repo, null, Exists));
        Assert.Equal("tests/conftest.py", CodeRef.Parse("conftest.py")!.In(repo, "tests/test_a.py", Exists));
        Assert.Null(CodeRef.Parse("conftest.py")!.In(repo, null, Exists));
        Assert.Null(CodeRef.Parse(@"C:\elsewhere\main.py")!.In(repo, null, Exists));
        Assert.Null(CodeRef.Parse("../app/tests/test_a.py")!.In(repo, null, Exists));
    }
}
