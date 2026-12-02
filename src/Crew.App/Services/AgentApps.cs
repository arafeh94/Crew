using System.Diagnostics;
using System.IO;
using System.Text;
using Microsoft.Win32;

namespace Crew.App.Services;

/// <summary>
/// The agents that live in an app instead of a terminal, given the task as their first message:
/// <list type="bullet">
/// <item>Claude in VS Code: the project opened (or brought to the front) in VS Code, then the Claude Code extension's
/// link vscode://anthropic.claude-code/open?prompt=… starts a new Claude session in that window.</item>
/// <item>VS Code chat: the project in VS Code, then <c>code chat -r -m agent</c> with the task on stdin (any length).</item>
/// <item>The Claude app: claude://code/new?q=…&amp;folder=… opens a Claude Code session in the desktop app, in the folder.</item>
/// </list>
/// None of them has a plan-mode switch from outside, so the first message asks for a plan first. A task too long
/// for a link goes in a file and the message points to it.
/// </summary>
public static class AgentApps
{
    public const string ClaudeVsCode = "claude-vscode", VsCode = "vscode", ClaudeApp = "claude-app";

    public static bool Handles(string provider) => provider is ClaudeVsCode or VsCode or ClaudeApp;

    /// <summary>The longest task sent inside a link (the Claude app keeps 14,336 characters); longer goes in a file.</summary>
    private const int MaxInLink = 12000;

    /// <summary>Starts it in the background (VS Code needs a moment to open the folder). Returns an error found up front, or null.</summary>
    public static string? Open(string provider, string label, string folder, string sessionName, string text)
    {
        if (!Directory.Exists(folder)) return $"The folder {folder} doesn't exist. Fix it in Settings → Projects.";
        string? code = null;
        if (provider is ClaudeVsCode or VsCode)
        {
            code = CodeExe();
            if (code is null) return "VS Code isn't installed (no vscode: link handler found).";
            if (provider == ClaudeVsCode && !HasClaudeExtension()) return "The Claude Code extension isn't installed in VS Code. Install it from the Extensions view, then try again.";
        }
        _ = Task.Run(async () =>
        {
            try
            {
                switch (provider)
                {
                    case ClaudeVsCode:
                        await OpenFolderAsync(code!, folder);
                        Start(code!, "--open-url", "--", "vscode://anthropic.claude-code/open?prompt=" + Uri.EscapeDataString(Fit(sessionName, text)));
                        break;
                    case VsCode:
                        await OpenFolderAsync(code!, folder);
                        ChatFromStdin(code!, folder, text);
                        break;
                    case ClaudeApp:
                        var uri = new Uri("claude://code/new?q=" + Uri.EscapeDataString(Fit(sessionName, text)) + "&folder=" + Uri.EscapeDataString(folder));
                        if (!await Windows.System.Launcher.LaunchUriAsync(uri))
                            throw new InvalidOperationException("The Claude app isn't installed, or didn't take the link.");
                        break;
                }
                Log.Write($"agent app: {provider} opened on {sessionName} in {folder}");
            }
            catch (Exception ex)
            {
                Log.Write($"agent app: {provider} failed: {ex.Message}");
                Toasts.Keep($"Couldn't open {label}", ex.Message, null);
            }
        });
        return null;
    }

    /// <summary>The task itself when it fits in a link; otherwise saved to a file the short message points to.</summary>
    private static string Fit(string sessionName, string text)
    {
        if (text.Length <= MaxInLink) return text;
        var dir = Path.Combine(Paths.LocalState, "tasks");
        Directory.CreateDirectory(dir);
        var file = Path.Combine(dir, string.Concat(sessionName.Split(Path.GetInvalidFileNameChars())).Replace(' ', '-') + ".md");
        File.WriteAllText(file, text, new UTF8Encoding(false));
        return $"The task is long, so it's in a file: read {file} and follow it.";
    }

    /// <summary>Code.exe from the vscode: link handler (where VS Code registered itself), else the usual install folders.</summary>
    public static string? CodeExe()
    {
        try
        {
            using var key = Registry.ClassesRoot.OpenSubKey(@"vscode\shell\open\command");
            if (key?.GetValue(null) is string cmd && cmd.StartsWith('"') && cmd.IndexOf('"', 1) is > 1 and var end)
            {
                var exe = cmd[1..end];
                if (File.Exists(exe)) return exe;
            }
        }
        catch (Exception) { }
        foreach (var path in new[]
        {
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "Microsoft VS Code", "Code.exe"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Microsoft VS Code", "Code.exe"),
        })
            if (File.Exists(path)) return path;
        return null;
    }

    private static bool HasClaudeExtension()
    {
        var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".vscode", "extensions");
        return Directory.Exists(dir) && Directory.EnumerateDirectories(dir, "anthropic.claude-code-*").Any();
    }

    /// <summary>
    /// Opens the folder in VS Code: the window that has it comes to the front, or a new one opens. The link or chat
    /// that follows goes to the window in front, so it waits for VS Code to be up (longer when it wasn't running).
    /// </summary>
    private static async Task OpenFolderAsync(string code, string folder)
    {
        var running = Process.GetProcessesByName("Code").Length > 0;
        Start(code, folder);
        await Task.Delay(running ? TimeSpan.FromSeconds(2) : TimeSpan.FromSeconds(8));
    }

    private static void Start(string exe, params string[] args)
    {
        var start = new ProcessStartInfo(exe) { UseShellExecute = false };
        foreach (var a in args) start.ArgumentList.Add(a);
        Process.Start(start);
    }

    /// <summary>
    /// VS Code's chat in agent mode, in the last active window (the project's, just brought up), with the task read
    /// from stdin: VS Code's own command line (bin\code.cmd) takes "-" for that, so length and line breaks don't matter.
    /// </summary>
    private static void ChatFromStdin(string code, string folder, string text)
    {
        var cli = Path.Combine(Path.GetDirectoryName(code)!, "bin", "code.cmd");
        if (!File.Exists(cli)) throw new FileNotFoundException("VS Code's command line (bin\\code.cmd) wasn't found next to Code.exe.");
        var start = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "cmd.exe"))
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            StandardInputEncoding = new UTF8Encoding(false),
            WorkingDirectory = folder,
        };
        foreach (var a in new[] { "/c", cli, "chat", "-r", "-m", "agent", "Here is the task:", "-" }) start.ArgumentList.Add(a);
        using var p = Process.Start(start) ?? throw new InvalidOperationException("VS Code's command line didn't start.");
        p.StandardInput.Write(text);
        p.StandardInput.Close();
    }
}
