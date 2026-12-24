using System.Diagnostics;
using Crew.Core.Terminal;
using Xunit;

namespace Crew.Core.Tests;

public class ProcessTreeTests
{
    [Fact]
    public async Task Ending_a_run_ends_what_it_started()
    {
        if (!OperatingSystem.IsWindows()) return;
        // cmd → cmd → ping: as a dev server under npm under cmd.
        using var root = Process.Start(new ProcessStartInfo("cmd.exe", "/c cmd /c ping -n 60 127.0.0.1") { CreateNoWindow = true, UseShellExecute = false, RedirectStandardOutput = true })!;
        var first = await root.StandardOutput.ReadLineAsync() + await root.StandardOutput.ReadLineAsync(); // ping is running
        Assert.Contains("127.0.0.1", first);
        var rest = root.StandardOutput.ReadToEndAsync(); // ends only when the last of them is gone
        ProcessTree.End(root.Id, () => root.Kill(), TimeSpan.FromMilliseconds(200));
        Assert.True(root.HasExited);
        await rest.WaitAsync(TimeSpan.FromSeconds(5));
    }
}
