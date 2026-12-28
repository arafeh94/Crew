using System.Diagnostics;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Crew.Core.Updates;
using Microsoft.Win32.SafeHandles;

namespace Crew.App.Services;

/// <summary>
/// Asks My Apps on this PC to update an app it installed: Crew itself, or Relay. One line of JSON each way on its pipe
/// (docs/sdk.md in the myapps repo, "update"). My Apps does the download, the checks and the install; when the app is Crew it
/// closes and starts Crew, so an answer that comes means it wasn't done.
/// </summary>
internal static class MyAppsDoor
{
    private static readonly string Program = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "MyApps", "MyApps.exe");

    public static bool Here => File.Exists(Program);

    /// <summary>Null when it is done; else why not, to show as it is.</summary>
    public static async Task<string?> UpdateAsync(string package)
    {
        if (!Here) return "This Crew came from My Apps, which isn't on this PC any more. Get it at " + MyAppsReleases.Server + ".";
        try
        {
            using var me = WindowsIdentity.GetCurrent();
            // Identification: whoever listens there can see who asks, but can't act as this person.
            using var pipe = new NamedPipeClientStream(".", "MyApps." + me.User, PipeDirection.InOut, PipeOptions.Asynchronous, TokenImpersonationLevel.Identification);
            if (!await ReachAsync(pipe)) return "My Apps didn't start. Open it, then try again.";
            if (!GetNamedPipeServerProcessId(pipe.SafePipeHandle, out var id) || !IsMyApps(id)) return "Another program answered for My Apps.";
            await pipe.WriteAsync(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new { v = 1, want = "update", app = package }) + "\n"));
            await pipe.FlushAsync();
            using var reader = new StreamReader(pipe, Encoding.UTF8);
            if (await reader.ReadLineAsync() is not { } line) return "My Apps was closed. Try again.";
            var said = JsonNode.Parse(line);
            return said?["error"] is null ? null : (string?)said["message"] ?? "My Apps said no.";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            Log.Write("updates: My Apps: " + ex.Message);
            return "My Apps didn't answer. Try again.";
        }
    }

    /// <summary>Starts My Apps without its window when it isn't running.</summary>
    private static async Task<bool> ReachAsync(NamedPipeClientStream pipe)
    {
        for (var i = 0; i < 20; i++)
        {
            try { await pipe.ConnectAsync(1000); return true; }
            catch (TimeoutException) { }
            if (i == 0) using (Process.Start(new ProcessStartInfo(Program, "--background") { UseShellExecute = true })) { }
        }
        return false;
    }

    private static bool IsMyApps(uint process)
    {
        using var h = OpenProcess(0x1000, false, process);
        var name = new char[1024];
        var size = name.Length;
        return !h.IsInvalid && QueryFullProcessImageName(h, 0, name, ref size) && string.Equals(new string(name, 0, size), Program, StringComparison.OrdinalIgnoreCase);
    }

    private static EventWaitHandle? _busy;
    private static readonly object Gate = new();

    /// <summary>While this is on, My Apps doesn't close Crew to update it, also when the person presses Update there.</summary>
    public static void Busy(bool on)
    {
        lock (Gate)
        {
            if (on) _busy ??= new EventWaitHandle(false, EventResetMode.ManualReset, @"Local\MyApps.Busy." + MyAppsReleases.Crew);
            else { _busy?.Dispose(); _busy = null; }
        }
    }

    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool GetNamedPipeServerProcessId(SafePipeHandle pipe, out uint process);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern SafeProcessHandle OpenProcess(uint access, bool inherit, uint process);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true, EntryPoint = "QueryFullProcessImageNameW")]
    private static extern bool QueryFullProcessImageName(SafeProcessHandle process, uint flags, [Out] char[] name, ref int size);
}
