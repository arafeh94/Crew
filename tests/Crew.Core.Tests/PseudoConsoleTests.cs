using System.Text;
using Crew.Core.Terminal;
using Xunit;

namespace Crew.Core.Tests;

public class PseudoConsoleTests
{
    private static async Task<(string Output, int Code)> Run(string commandLine, string? type = null)
    {
        var output = new StringBuilder();
        var exited = new TaskCompletionSource<int>();
        using var pty = PseudoConsole.Start(commandLine, Path.GetTempPath(), 100, 30);
        pty.Output += s => { lock (output) output.Append(s); };
        pty.Exited += code => exited.TrySetResult(code);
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
    public async Task TypedText_ReachesTheProgram()
    {
        var (output, code) = await Run(Environment.SystemDirectory + @"\cmd.exe /q /k", "echo typed-in\rexit 5\r");
        Assert.Contains("typed-in", output);
        Assert.Equal(5, code);
    }

    [Fact]
    public void CommandLine_QuotesLikeTheCRuntimeSplits()
    {
        Assert.Equal("""a.exe plain "two words" "say \"hi\"" C:\dir\ "" "C:\my dir\\" """.TrimEnd(),
            CommandLine.Join("a.exe", ["plain", "two words", "say \"hi\"", @"C:\dir\", "", @"C:\my dir\"]));
    }
}
