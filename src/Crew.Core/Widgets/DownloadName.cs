namespace Crew.Core.Widgets;

/// <summary>Where a downloaded file goes: its name made safe, and "name (1).ext" when that name is taken, as browsers do.</summary>
public static class DownloadName
{
    public static string Free(string folder, string name, Func<string, bool>? exists = null)
    {
        exists ??= File.Exists;
        var bad = Path.GetInvalidFileNameChars();
        var safe = new string((name ?? "").Split('/', '\\').Last().Select(c => bad.Contains(c) ? '_' : c).ToArray()).Trim().TrimEnd('.');
        if (safe.Length == 0) safe = "download";
        var stem = Path.GetFileNameWithoutExtension(safe);
        var ext = Path.GetExtension(safe);
        var path = Path.Combine(folder, safe);
        for (var i = 1; exists(path); i++) path = Path.Combine(folder, $"{stem} ({i}){ext}");
        return path;
    }
}
