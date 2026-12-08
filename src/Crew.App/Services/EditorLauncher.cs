using System.Diagnostics;
using Crew.Core.Settings;

namespace Crew.App.Services;

/// <summary>Opens a project folder in one of <see cref="Editors"/> (Settings → Projects → Open after branch creation).</summary>
internal static class EditorLauncher
{
    /// <summary>The editor's program on this PC, or null. VS Code also where its link handler says it is.</summary>
    public static string? Find(string id) =>
        (id == "vscode" ? AgentApps.CodeExe() : null) ?? Editors.Find(id, Editors.Roots.ThisPc);

    /// <summary>Opens <paramref name="folder"/> in the editor. Throws when it isn't installed or doesn't start.</summary>
    public static void Open(string id, string folder)
    {
        var name = Editors.Get(id)?.Name ?? id;
        var exe = Find(id) ?? throw new FileNotFoundException($"{name} isn't installed: pick another app in Settings → Projects.");
        var start = new ProcessStartInfo(exe)
        {
            UseShellExecute = false,
            WorkingDirectory = folder,
            CreateNoWindow = exe.EndsWith(".cmd", StringComparison.OrdinalIgnoreCase), // a Toolbox script: no console flash
        };
        start.ArgumentList.Add(folder);
        using var _ = Process.Start(start);
        Log.Write($"branch: opened {folder} in {name}");
    }
}
