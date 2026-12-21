using Crew.Core.Git;
using Xunit;

namespace Crew.Core.Tests;

/// <summary>Run on a file in Files: the command each type runs with.</summary>
public class FileRunTests
{
    private const string Repo = @"C:\work\app";
    private static readonly string Venv = Path.Combine(Repo, ".venv");

    private static FileRun? For(string rel, bool venv = true, string[]? onPath = null) =>
        FileRuns.For(Repo, rel,
            f => venv && f == Path.Combine(Venv, "Scripts", "python.exe"),
            name => onPath?.Contains(name) == true ? $@"C:\Program Files\Git\bin\{name}.exe" : null);

    [Fact]
    public void Python_runs_in_the_project_s_venv_with_the_repo_on_its_path()
    {
        var run = For("playgrounds/mail_sample.py")!;

        Assert.Equal("Run mail_sample.py", run.Title);
        Assert.Equal(
            $"set \"VIRTUAL_ENV={Venv}\" && set \"PATH={Venv}\\Scripts;%PATH%\" && set \"PYTHONPATH={Repo}\" && set \"PYTHONIOENCODING=utf-8\" && "
            + $"{Venv}\\Scripts\\python.exe playgrounds\\mail_sample.py",
            run.Command);
    }

    [Fact]
    public void A_test_file_runs_through_pytest()
    {
        var run = For("tests/test_assessment_reminder_sweep.py")!;

        Assert.Equal("Test test_assessment_reminder_sweep.py", run.Title);
        Assert.EndsWith(@"-m pytest tests\test_assessment_reminder_sweep.py", run.Command);
        Assert.False(FileRuns.IsTest("conftest.py"));
        Assert.True(FileRuns.IsTest("search_test.py"));
    }

    [Fact]
    public void Without_a_venv_Python_is_the_one_on_PATH()
    {
        var run = For("main.py", venv: false)!;

        Assert.Equal($"set \"PYTHONPATH={Repo}\" && set \"PYTHONIOENCODING=utf-8\" && python main.py", run.Command);
    }

    [Fact]
    public void Other_types_run_with_their_own_program()
    {
        Assert.Equal("node scripts\\build.mjs", For("scripts/build.mjs")!.Command);
        Assert.Equal("npx --yes tsx src\\seed.ts", For("src/seed.ts")!.Command);
        Assert.Equal("powershell -NoLogo -NoProfile -ExecutionPolicy Bypass -File \"my scripts\\go.ps1\"", For("my scripts/go.ps1")!.Command);
        Assert.Equal("call build.cmd", For("build.cmd")!.Command);
        Assert.Equal("\"C:\\Program Files\\Git\\bin\\bash.exe\" deploy/run.sh", For("deploy/run.sh", onPath: ["bash"])!.Command);
        Assert.Null(For("deploy/run.sh"));
        Assert.Equal("go run cmd\\main.go", For("cmd/main.go")!.Command);
    }

    [Fact]
    public void PyCharm_s_source_roots_go_on_PYTHONPATH_after_the_repo()
    {
        const string iml = """
            <content url="file://$MODULE_DIR$">
              <sourceFolder url="file://$MODULE_DIR$" isTestSource="false" />
              <sourceFolder url="file://$MODULE_DIR$/core/rtc" isTestSource="false" />
              <sourceFolder url="file://$MODULE_DIR$/../elsewhere" isTestSource="false" />
              <excludeFolder url="file://$MODULE_DIR$/.venv" />
            </content>
            """;

        const string detected = """
            <component name="PySourceRootDetectionService">
              <option name="sourcePathsSet">
                <set>
                  <option value="$PROJECT_DIR$/app" />
                  <option value="$PROJECT_DIR$/core/rtc" />
                </set>
              </option>
            </component>
            """;

        var roots = FileRuns.SourceRoots(Repo, [iml], detected);
        var run = FileRuns.For(Repo, "playgrounds/playground.py", _ => false, _ => null, roots)!;

        Assert.Equal([Path.Combine(Repo, "core", "rtc"), Path.Combine(Repo, "app")], roots);
        Assert.Contains($"set \"PYTHONPATH={Repo};{Repo}\\core\\rtc;{Repo}\\app\"", run.Command);
    }

    [Fact]
    public void Files_that_don_t_run_have_no_command()
    {
        Assert.Null(For("README.md"));
        Assert.Null(For(".env"));
        Assert.Null(For("app/templates/mail.html"));
        Assert.Null(For("plans/checkout.psu")); // pseudocode plans are read, never run
    }
}
