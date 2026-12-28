using System.IO.Pipes;
using System.Security;
using System.Security.Principal;
using System.Text;
using Crew.Core.Ai;

namespace Crew.App.Services;

/// <summary>What setup does outside Crew went wrong: the message is for the person.</summary>
internal sealed class OutsideException(string message) : Exception(message);

/// <summary>
/// Runs a piece of PowerShell outside Crew's package, as a one-time task without a window (<see cref="RelaySetup.Script"/>), and
/// hears from it over a pipe that only this person's programs can open. Cancelling closes the pipe, which ends the script.
/// </summary>
internal static class Outside
{
    /// <param name="heard">Each line it says, but for the last one. On a background thread.</param>
    public static async Task RunAsync(string body, Action<string> heard, CancellationToken ct)
    {
        var name = "crew-setup-" + Guid.NewGuid().ToString("N");
        var script = Path.Combine(Paths.LocalState, name + ".ps1");
        var task = script + ".xml";
        try
        {
            await using var pipe = new NamedPipeServerStream(name, PipeDirection.In, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
            await File.WriteAllTextAsync(script, RelaySetup.Script(body, name, name), new UTF8Encoding(true), ct);
            await File.WriteAllTextAsync(task, TaskXml(script), Encoding.Unicode, ct);
            Updates.Schtasks("/create", "/tn", name, "/xml", task, "/f");
            Updates.Schtasks("/run", "/tn", name);
            using (var soon = CancellationTokenSource.CreateLinkedTokenSource(ct))
            {
                soon.CancelAfter(TimeSpan.FromSeconds(30));
                try { await pipe.WaitForConnectionAsync(soon.Token); }
                catch (OperationCanceledException) when (!ct.IsCancellationRequested)
                {
                    try { Updates.Schtasks("/delete", "/tn", name, "/f"); } catch (Exception ex) { Log.Write("setup: " + ex.Message); }
                    File.Delete(script);
                    throw new OutsideException("Windows didn't let the setup step start.");
                }
            }
            using var reader = new StreamReader(pipe, Encoding.UTF8);
            while (await reader.ReadLineAsync(ct) is { } line)
            {
                if (line == "ok") return;
                if (line.StartsWith("failed ", StringComparison.Ordinal)) throw new OutsideException(line[7..]);
                if (line != "wait") heard(line);
            }
            throw new OutsideException("The setup step stopped before it was done.");
        }
        finally { try { File.Delete(task); } catch (IOException) { } }
    }

    /// <summary>On battery too: a task made with schtasks' own options waits for the charger.</summary>
    private static string TaskXml(string script)
    {
        using var me = WindowsIdentity.GetCurrent();
        return $"""
            <?xml version="1.0" encoding="UTF-16"?>
            <Task version="1.2" xmlns="http://schemas.microsoft.com/windows/2004/02/mit/task">
              <Principals><Principal id="Author"><UserId>{me.User}</UserId><LogonType>InteractiveToken</LogonType><RunLevel>LeastPrivilege</RunLevel></Principal></Principals>
              <Settings><DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries><StopIfGoingOnBatteries>false</StopIfGoingOnBatteries><ExecutionTimeLimit>PT1H</ExecutionTimeLimit><Priority>5</Priority></Settings>
              <Actions Context="Author"><Exec><Command>{SecurityElement.Escape(Path.Combine(Environment.SystemDirectory, "conhost.exe"))}</Command><Arguments>{SecurityElement.Escape($"--headless powershell.exe -NoProfile -ExecutionPolicy Bypass -File \"{script}\"")}</Arguments></Exec></Actions>
            </Task>
            """;
    }
}
