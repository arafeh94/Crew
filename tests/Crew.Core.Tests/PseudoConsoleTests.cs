using System.Text;
using Crew.Core.Terminal;
using Xunit;

namespace Crew.Core.Tests;

public class PseudoConsoleTests
{
    private static async Task<(string Output, int Code)> Run(string commandLine, string? type = null, int lateMs = 0)
    {
        var output = new StringBuilder();
        var exited = new TaskCompletionSource<int>();
        using var pty = PseudoConsole.Start(commandLine, Path.GetTempPath(), 100, 30);
        await Task.Delay(lateMs);
        pty.Output += s => { lock (output) output.Append(s); };
        pty.Exited += code => exited.TrySetResult(code);
        pty.Listen();
        if (type is not null) { await Task.Delay(500); pty.Write(type); }
        var code = await exited.Task.WaitAsync(TimeSpan.FromSeconds(20));
        lock (output) return (output.ToString(), code);
    }

    [Fact]
    public async Task RunsAProgram_AndReportsItsOutputAndExitCode()
    {
        var (output, code) = await Run(Environment.SystemDirectory + @"\cmd.exe /c echo hello-crew & exit 3");
        Assert.Contains("hello-crew", output);
        Assert.Equal(3, code);
    }

    [Fact]
    public async Task AProgramThatEndsBeforeAnyoneListens_StillGivesItsOutputAndExitCode()
    {
        var (output, code) = await Run(Environment.SystemDirectory + @"\cmd.exe /c echo hello-crew & exit 3", lateMs: 1500);
        Assert.Contains("hello-crew", output);
        Assert.Equal(3, code);
    }

    [Fact]
    public async Task NeverListenedTo_ClosesWithoutWaiting()
    {
        var pty = PseudoConsole.Start(Environment.SystemDirectory + @"\cmd.exe /q /k", Path.GetTempPath(), 100, 30);
        await Task.Run(pty.Dispose).WaitAsync(TimeSpan.FromSeconds(10));
    }

    [Fact]
    public async Task TypedText_ReachesTheProgram()
    {
        var (output, code) = await Run(Environment.SystemDirectory + @"\cmd.exe /q /k", "echo typed-in\rexit 5\r");
        Assert.Contains("typed-in", output);
        Assert.Equal(5, code);
    }

    [Fact]
    public async Task AnEnvironment_IsTheProgramsOwn()
    {
        var env = Environment.GetEnvironmentVariables().Cast<System.Collections.DictionaryEntry>()
            .ToDictionary(e => (string)e.Key, e => (string?)e.Value, StringComparer.OrdinalIgnoreCase);
        env["CREW_RUN_TEST"] = "from-the-config";
        var output = new StringBuilder();
        var exited = new TaskCompletionSource<int>();
        using var pty = PseudoConsole.Start(Environment.SystemDirectory + @"\cmd.exe /c echo [%CREW_RUN_TEST%]", Path.GetTempPath(), 100, 30, env);
        pty.Output += s => { lock (output) output.Append(s); };
        pty.Exited += code => exited.TrySetResult(code);
        pty.Listen();
        await exited.Task.WaitAsync(TimeSpan.FromSeconds(20));
        lock (output) Assert.Contains("[from-the-config]", output.ToString());
    }

    [Fact]
    public void EnvironmentBlock_IsSortedAndEndsWithTwoNuls()
    {
        var block = PseudoConsole.EnvironmentBlock([new("b", "2"), new("A", "1"), new("skip", null), new("=C:", "x")]);
        Assert.Equal("A=1\0b=2\0\0", block);
        Assert.Equal("\0\0", PseudoConsole.EnvironmentBlock([]));
    }

    [Fact]
    public void CommandLine_QuotesLikeTheCRuntimeSplits()
    {
        Assert.Equal("""a.exe plain "two words" "say \"hi\"" C:\dir\ "" "C:\my dir\\" """.TrimEnd(),
            CommandLine.Join("a.exe", ["plain", "two words", "say \"hi\"", @"C:\dir\", "", @"C:\my dir\"]));
    }
}
