namespace Crew.Core.Ai;

/// <summary>An AI that Crew's setup can get for someone who has none.</summary>
public enum AiHelp { Claude, Codex, Free }

/// <summary>An AI on this PC that answers: its name for people, and the model Crew asks.</summary>
public sealed record FoundAi(string Name, ModelRef Model);

/// <summary>
/// What setup's first step does for Relay: which AIs count as found, and the PowerShell that installs and connects. Crew is a
/// packaged app: what it starts itself may write to a copy of AppData that only Crew sees. So this runs in a one-time task
/// (Crew.App's Outside), which reports line by line over a pipe. The key goes that way too, never into a file.
/// </summary>
public static class RelaySetup
{
    /// <summary>
    /// OpenCode's free model for someone without an account. Not just any free one: this one's provider keeps nothing and
    /// doesn't train on what it gets (opencode.ai/docs/zen, Privacy), and Crew sends it code from work.
    /// </summary>
    public static readonly ModelRef Free = new("opencode", "opencode/deepseek-v4.1-flash-free");

    /// <summary>The AIs that can answer now, the one to ask first in front: one model each, and one of someone's several Claude accounts.</summary>
    public static IReadOnlyList<FoundAi> Found(IReadOnlyList<RelayProviderModels> models, IReadOnlyDictionary<string, string> signIns)
    {
        var found = new List<(int Order, FoundAi Ai)>();
        foreach (var p in models)
        {
            if (p.IsDecision) continue;
            var state = signIns.GetValueOrDefault(p.Provider, "unknown");
            // OpenCode needs no sign-in, but then only its free models work: the one above, or nothing.
            var model = p.Provider == Free.Provider ? p.Models.FirstOrDefault(m => m.Model == Free.Model)?.Model
                : state == "signed_in" || (state == "not_applicable" && p.Error is null) ? p.Default ?? p.Models.FirstOrDefault()?.Model
                : null;
            if (model is null) continue;
            var (order, name) = Named(p.Provider);
            found.Add((order, new FoundAi(name, new ModelRef(p.Provider, model))));
        }
        return found.OrderBy(f => f.Order).ThenBy(f => f.Ai.Model.Provider, StringComparer.Ordinal).Select(f => f.Ai).DistinctBy(f => f.Name).ToList();
    }

    private static (int Order, string Name) Named(string provider) => provider switch
    {
        "claude" => (0, "Claude"),
        "codex" => (2, "Codex"),
        "antigravity" => (3, "Antigravity"),
        "qwen" => (4, "Qwen"),
        "opencode" => (9, "OpenCode"),
        _ when provider.StartsWith("claude-", StringComparison.Ordinal) && !provider.Contains("ollama") => (1, "Claude"),
        _ => (5, char.ToUpperInvariant(provider[0]) + provider[1..]),
    };

    /// <summary>"Claude", "Claude and Codex", "Claude, Codex and Qwen".</summary>
    public static string List(IReadOnlyList<FoundAi> found) =>
        found.Count < 2 ? found.FirstOrDefault()?.Name ?? "" : string.Join(", ", found.Take(found.Count - 1).Select(f => f.Name)) + " and " + found[^1].Name;

    private static string Q(string v) => "'" + v.Replace("'", "''") + "'";

    /// <summary>
    /// A script around <paramref name="body"/>, which has Say (a line to Crew), Find-App, Update-Path and Wait-App (runs a program to
    /// its end; Crew closing the pipe, which is Cancel, ends it and everything it started). Ends with "ok" or "failed why".
    /// </summary>
    public static string Script(string body, string pipe, string task) => """
        # Written by Crew's setup, which runs it once, outside Crew. It deletes itself.
        $ErrorActionPreference = 'Stop'
        $ProgressPreference = 'SilentlyContinue'
        $pipe = New-Object System.IO.Pipes.NamedPipeClientStream '.', @PIPE, 'Out'
        function Say([string]$line) {
            $bytes = [System.Text.Encoding]::UTF8.GetBytes(($line -replace '\s+', ' ') + "`n")
            $pipe.Write($bytes, 0, $bytes.Length); $pipe.Flush()
        }
        function Update-Path { $env:Path = [Environment]::GetEnvironmentVariable('Path', 'Machine') + ';' + [Environment]::GetEnvironmentVariable('Path', 'User') }
        function Find-App([string]$name) {
            Get-Command $name -CommandType Application -ErrorAction SilentlyContinue | Where-Object { $_.Extension -in '.exe', '.cmd' } | Select-Object -First 1 -ExpandProperty Source
        }
        function Wait-App([string]$file, [string]$arguments, [int]$seconds) {
            $p = Start-Process -FilePath $file -ArgumentList $arguments -NoNewWindow -PassThru
            $null = $p.Handle # else the exit code is lost
            $end = (Get-Date).AddSeconds($seconds)
            while (-not $p.WaitForExit(1000)) {
                $gone = $false
                try { Say 'wait' } catch { $gone = $true }
                if ($gone -or (Get-Date) -gt $end) {
                    & $env:ComSpec /d /c "taskkill /t /f /pid $($p.Id) >nul 2>nul"
                    throw 'It took too long.'
                }
            }
            $p.ExitCode
        }
        try {
            $pipe.Connect(20000)
        @BODY
            Say 'ok'
        } catch {
            try { Say "failed $($_.Exception.Message)" } catch { }
        } finally {
            $pipe.Dispose()
            & $env:ComSpec /d /c ('schtasks /delete /tn "' + @TASK + '" /f >nul 2>nul')
            Remove-Item -LiteralPath $PSCommandPath -Force -ErrorAction SilentlyContinue
        }
        """.Replace("@PIPE", Q(pipe)).Replace("@TASK", Q(task)).Replace("@BODY", string.Join('\n', body.Split('\n').Select(l => "    " + l)));

    /// <summary>Relay's own installer, without questions. What stopped it is the last line of its log.</summary>
    public static string Install(string setup, string arguments, string root) => """
        if ((Wait-App @SETUP @ARGS 600) -ne 0) {
            $why = Get-Content -LiteralPath (Join-Path @ROOT 'logs\setup.log') -Tail 1 -ErrorAction SilentlyContinue
            if ($why -match 'stopped: (.+)$') { throw $Matches[1] }
            throw "Relay's installer stopped."
        }
        """.Replace("@SETUP", Q(setup)).Replace("@ARGS", Q(arguments)).Replace("@ROOT", Q(root));

    /// <summary>Starts Relay when it doesn't run and makes Crew's key: "key ..." is the line with it.</summary>
    public static string Connect(string root, string keyName, bool start) => """
        $relay = Join-Path @ROOT 'bin\relay.cmd'
        if (-not (Test-Path -LiteralPath $relay)) { $relay = Join-Path @ROOT 'bin\relay.exe' }
        if (-not (Test-Path -LiteralPath $relay)) { throw 'Relay is not where it should be. Install it again from My Apps.' }
        @START$ErrorActionPreference = 'Continue' # what Relay says besides the key goes to stderr
        $key = & $relay key add @NAME 2>$null | Select-Object -First 1
        $ErrorActionPreference = 'Stop'
        if (-not $key) { throw 'Relay did not give Crew a key.' }
        Say "key $key"
        """.Replace("@START", start ? "if ((Wait-App $relay 'restart --wait' 120) -ne 0) { throw 'Relay did not start.' }\n" : "").Replace("@ROOT", Q(root)).Replace("@NAME", Q(keyName));

    /// <summary>
    /// Installs an AI's program when it is missing ("installing") and signs in ("signin"): the program opens the browser and
    /// ends when that is done. Claude and OpenCode come through winget, which checks them; Codex with OpenAI's own installer.
    /// </summary>
    public static string Get(AiHelp ai)
    {
        var (cli, name, login) = ai switch
        {
            AiHelp.Claude => ("claude", "Claude", "auth login"),
            AiHelp.Codex => ("codex", "Codex", "login"),
            _ => ("opencode", "OpenCode", ""),
        };
        const string winget = """
                $winget = Find-App winget
                if (-not $winget) { throw "Windows' App Installer is missing. Get it from the Microsoft Store, then try again." }
                $null = Wait-App $winget 'install --id @ID --exact --source winget --silent --accept-package-agreements --accept-source-agreements --disable-interactivity' 900
            """;
        var install = ai switch
        {
            AiHelp.Claude => winget.Replace("@ID", "Anthropic.ClaudeCode"),
            AiHelp.Free => winget.Replace("@ID", "Anomaly.OpenCode"),
            _ => """
                    $env:CODEX_NON_INTERACTIVE = '1'
                    $null = Wait-App 'powershell.exe' '-NoProfile -ExecutionPolicy Bypass -Command "irm https://chatgpt.com/codex/install.ps1 | iex"' 900
                """,
        };
        return """
            Update-Path
            $cli = Find-App @CLI
            if (-not $cli) {
                Say 'installing'
            @INSTALL
                Update-Path
                $cli = Find-App @CLI
                if (-not $cli) { throw '@NAME could not be installed.' }
            }
            """.Replace("@INSTALL", install).Replace("@CLI", cli).Replace("@NAME", name)
            + (login.Length == 0 ? "" : $"\nSay 'signin'\nif ((Wait-App $cli '{login}' 900) -ne 0) {{ throw 'The sign-in to {name} was not finished.' }}");
    }
}
