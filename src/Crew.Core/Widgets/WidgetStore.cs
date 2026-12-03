using System.Security.Cryptography;
using System.Text.Json;

namespace Crew.Core.Widgets;

/// <summary>widget.json. Round: the latest round copy (versions\NNNN); SavedVersion null = never saved.</summary>
public record WidgetInfo(string Id, string Name, string Icon, DateTimeOffset Created, int? SavedVersion, int Round, string? TaskId);

/// <summary>
/// One folder per widget: current\ (what the tab shows), versions\NNNN\ (a copy after each good agent round) and
/// widget.json. Undo, Cancel and a failed round restore a copy into current\.
/// </summary>
public sealed class WidgetStore(string root)
{
    public const string DefaultName = "New widget";
    public const string DefaultIcon = "";
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    public string Root => root;
    public string Dir(string id) => Path.Combine(root, id);
    public string CurrentDir(string id) => Path.Combine(Dir(id), "current");
    private string InfoPath(string id) => Path.Combine(Dir(id), "widget.json");
    private string VersionDir(string id, int round) => Path.Combine(Dir(id), "versions", round.ToString("D4"));

    public WidgetInfo Create()
    {
        string id;
        do id = RandomNumberGenerator.GetString("abcdefghijklmnopqrstuvwxyz0123456789", 8);
        while (Directory.Exists(Dir(id)));
        Directory.CreateDirectory(CurrentDir(id));
        var info = new WidgetInfo(id, DefaultName, DefaultIcon, DateTimeOffset.UtcNow, null, 0, null);
        Put(info);
        return info;
    }

    public WidgetInfo Get(string id) => JsonSerializer.Deserialize<WidgetInfo>(File.ReadAllText(InfoPath(id)), Json)!;

    public void Put(WidgetInfo info) => File.WriteAllText(InfoPath(info.Id), JsonSerializer.Serialize(info, Json));

    public void Snapshot(string id)
    {
        var info = Get(id);
        var round = info.Round + 1;
        CopyDir(CurrentDir(id), VersionDir(id, round));
        Put(info with { Round = round });
    }

    public bool Undo(string id)
    {
        var info = Get(id);
        if (info.Round <= Math.Max(1, info.SavedVersion ?? 1)) return false;
        Restore(id, info.Round - 1);
        DeleteDir(VersionDir(id, info.Round));
        Put(info with { Round = info.Round - 1 });
        return true;
    }

    public void Cancel(string id)
    {
        var info = Get(id);
        if (info.SavedVersion is not { } saved)
        {
            Delete(id);
            return;
        }
        Restore(id, saved);
        DropAbove(id, saved);
        Put(info with { Round = saved });
    }

    public void Save(string id)
    {
        var info = Get(id);
        foreach (var round in Rounds(id).Where(r => r < info.Round)) DeleteDir(VersionDir(id, round));
        Put(info with { SavedVersion = info.Round });
    }

    public void Rollback(string id)
    {
        var info = Get(id);
        if (info.Round == 0) ClearDir(CurrentDir(id));
        else Restore(id, info.Round);
    }

    public void Delete(string id) => DeleteDir(Dir(id));

    public IReadOnlyList<WidgetInfo> LoadSaved()
    {
        if (!Directory.Exists(root)) return [];
        var saved = new List<WidgetInfo>();
        foreach (var dir in Directory.GetDirectories(root))
        {
            var id = Path.GetFileName(dir);
            WidgetInfo? info = null;
            try { if (File.Exists(InfoPath(id))) info = Get(id); }
            catch (JsonException) { }
            if (info?.SavedVersion is not { } version || !Directory.Exists(VersionDir(id, version)))
            {
                DeleteDir(dir);
                continue;
            }
            Restore(id, version);
            DropAbove(id, version);
            info = info with { Round = version };
            Put(info);
            saved.Add(info);
        }
        return saved.OrderBy(w => w.Created).ToList();
    }

    private IEnumerable<int> Rounds(string id)
    {
        var versions = Path.Combine(Dir(id), "versions");
        if (!Directory.Exists(versions)) return [];
        return Directory.GetDirectories(versions).Select(Path.GetFileName).Select(n => int.TryParse(n, out var r) ? r : -1).Where(r => r >= 0).ToList();
    }

    private void DropAbove(string id, int round)
    {
        foreach (var r in Rounds(id).Where(r => r > round)) DeleteDir(VersionDir(id, r));
    }

    private void Restore(string id, int round)
    {
        ClearDir(CurrentDir(id));
        CopyDir(VersionDir(id, round), CurrentDir(id));
    }

    private static void ClearDir(string dir)
    {
        DeleteDir(dir);
        Directory.CreateDirectory(dir);
    }

    private static void DeleteDir(string dir)
    {
        if (Directory.Exists(dir)) Directory.Delete(dir, true);
    }

    private static void CopyDir(string from, string to)
    {
        Directory.CreateDirectory(to);
        foreach (var file in Directory.GetFiles(from)) File.Copy(file, Path.Combine(to, Path.GetFileName(file)), true);
        foreach (var sub in Directory.GetDirectories(from)) CopyDir(sub, Path.Combine(to, Path.GetFileName(sub)));
    }
}
