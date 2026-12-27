using System.Text.Json;

namespace Crew.Core.Phone;

/// <summary>Small JSON files of the Phone area, written so a crash leaves the old one or the new one, and nothing between.</summary>
internal static class PhoneFiles
{
    public static T? Read<T>(string path) where T : class
    {
        try { return File.Exists(path) ? JsonSerializer.Deserialize<T>(Again(() => File.ReadAllText(path))) : null; }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException or NotSupportedException) { return null; }
    }

    /// <param name="flush">On the disk itself when this returns, not in Windows' cache.</param>
    public static void Write<T>(string path, T value, bool flush)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temp = path + ".tmp";
        using (var f = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None))
        {
            JsonSerializer.Serialize(f, value);
            f.Flush(flush);
        }
        Again(() => { File.Move(temp, path, overwrite: true); return true; });
    }

    /// <summary>A virus scanner holds a file that was just written for a moment: tried again for up to half a second.</summary>
    private static T Again<T>(Func<T> work)
    {
        for (var turn = 1; ; turn++)
            try { return work(); }
            catch (Exception ex) when (turn < 10 && ex is IOException and not FileNotFoundException or UnauthorizedAccessException) { Thread.Sleep(turn * 10); }
    }
}
