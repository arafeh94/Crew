using System.Diagnostics;
using Microsoft.Win32;

namespace Crew.App.Services;

/// <summary>
/// The "Crew links" browser extension ships inside Crew. Browsers only load unpacked extensions from a folder the
/// user picks, so Crew copies it to LocalState\extension (with the Local API port) and opens the browser's extensions page.
/// </summary>
public static class BrowserExtension
{
    public static string Folder => Path.Combine(Paths.LocalState, "extension");
    private static string Source => Path.Combine(AppContext.BaseDirectory, "Extension");

    public static bool Installed => File.Exists(Path.Combine(Folder, "manifest.json"));

    /// <summary>Copies the extension (again) and sets its port. The browser picks changes up on its next start or reload.</summary>
    public static void Write(int port)
    {
        Directory.CreateDirectory(Folder);
        foreach (var file in Directory.EnumerateFiles(Source, "*", SearchOption.AllDirectories))
        {
            var to = Path.Combine(Folder, Path.GetRelativePath(Source, file));
            Directory.CreateDirectory(Path.GetDirectoryName(to)!);
            File.Copy(file, to, overwrite: true);
        }
        File.WriteAllText(Path.Combine(Folder, "config.js"),
            $"// Written by Crew (Settings → General).\nself.CREW_PORT = {port};\n");
    }

    /// <summary>Keeps an installed copy current after Crew updates or the port changes.</summary>
    public static void Refresh(int port)
    {
        if (!Installed) return;
        try { Write(port); }
        catch (Exception ex) { Log.Error("browser extension refresh", ex); }
    }

    public sealed record Browser(string Name, string Exe, string Page)
    {
        public bool IsFirefox => Name == "Firefox";
    }

    /// <summary>The user's default browser (Windows → Default apps, https links) and its extensions page.</summary>
    public static Browser? Default()
    {
        const string https = @"HKEY_CURRENT_USER\Software\Microsoft\Windows\Shell\Associations\UrlAssociations\https";
        var progId = Registry.GetValue(https + @"\UserChoiceLatest\ProgId", "ProgId", null) as string
            ?? Registry.GetValue(https + @"\UserChoice", "ProgId", null) as string;
        if (string.IsNullOrEmpty(progId)) return null;
        if (Registry.GetValue($@"HKEY_CLASSES_ROOT\{progId}\shell\open\command", "", null) is not string command) return null;
        command = command.Trim();
        var exe = command.StartsWith('"') ? command[1..command.IndexOf('"', 1)] : command.Split(' ')[0];
        if (!File.Exists(exe)) return null;
        var file = Path.GetFileNameWithoutExtension(exe).ToLowerInvariant();
        return file switch
        {
            "firefox" => new Browser("Firefox", exe, "about:debugging#/runtime/this-firefox"),
            "msedge" => new Browser("Edge", exe, "edge://extensions/"),
            "chrome" => new Browser("Chrome", exe, "chrome://extensions/"),
            "brave" => new Browser("Brave", exe, "brave://extensions/"),
            "vivaldi" => new Browser("Vivaldi", exe, "vivaldi://extensions/"),
            _ when exe.Contains("Opera", StringComparison.OrdinalIgnoreCase) => new Browser("Opera", exe, "opera://extensions/"),
            _ => new Browser(FileVersionInfo.GetVersionInfo(exe).ProductName ?? file, exe, "chrome://extensions/"),
        };
    }

    /// <summary>Opens the default browser on its extensions page. Returns the browser, or null when it couldn't.</summary>
    public static Browser? OpenExtensionsPage()
    {
        if (Default() is not { } b) return null;
        try
        {
            Process.Start(new ProcessStartInfo(b.Exe) { UseShellExecute = false, ArgumentList = { b.Page } });
            return b;
        }
        catch (Exception ex)
        {
            Log.Error("open extensions page", ex);
            return null;
        }
    }
}
