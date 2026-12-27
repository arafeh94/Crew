using System.Security.Cryptography;
using System.Text.Json;

namespace Crew.Core.Widgets;

/// <summary>A folder on this PC the widget asked for (crew.pickFolder). Id: f1, f2, … never reused.</summary>
public record WidgetFolder(string Id, string Name, string Path);

/// <summary>widget.json. Round: the latest round copy (versions\NNNN); SavedVersion null = never saved.</summary>
/// <param name="Gallery">The ready-made widget (its gallery folder name) it was installed from, if any; <see cref="WidgetStore.Unpacked"/>
/// for one unpacked from a .zip (never a gallery widget, even with a gallery widget's name).</param>
/// <param name="Pinned">No longer read: which widgets the sidebar shows is kept in Settings (<see cref="WidgetPins"/>).</param>
/// <param name="Paused">Its page isn't running (no CPU or memory), also after Crew restarts, until Resume.</param>
/// <param name="GalleryHash">The fingerprint (<see cref="WidgetStore.Fingerprint"/>) of the gallery files it was installed
/// from: while its saved files still match it, nobody has changed the widget and a newer gallery copy can replace it.</param>
/// <param name="Buttons">
/// The buttons its page last put on Crew's components (crew.buttons), kept so they show while the widget isn't running
/// (no tab open, asleep, after a restart); a click on one opens the widget and hands it the click.
/// </param>
/// <param name="Commands">The commands the user let it run in a terminal (crew.terminal), as <see cref="WidgetCommand.Key"/>.
/// Kept here, where its page can't write; a pack doesn't carry them.</param>
/// <param name="AssetsHash">The fingerprint of the assets\ folder its <see cref="AssetPack"/> unpacked to, or null without one.</param>
public record WidgetInfo(string Id, string Name, string Icon, DateTimeOffset Created, int? SavedVersion, int Round, string? TaskId,
    IReadOnlyList<WidgetFolder>? Folders = null, int NextFolder = 1, string? Gallery = null, bool Pinned = true, bool Paused = false,
    string? GalleryHash = null, IReadOnlyList<WidgetButton>? Buttons = null, string? Color = null,
    IReadOnlyList<string>? Commands = null, string? AssetsHash = null);

/// <summary>
/// One folder per widget: current\ (what the tab shows), versions\NNNN\ (a copy after each good agent round) and
/// widget.json. Undo, Cancel and a failed round restore a copy into current\.
/// </summary>
public sealed partial class WidgetStore(string root)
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

    /// <summary>Its widget.json, or null once the widget is gone (uninstalled, or thrown away before a save).</summary>
    public WidgetInfo? Find(string id)
    {
        try { return Get(id); }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException) { return null; }
    }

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

    public void SetPinned(string id, bool pinned) => Put(Get(id) with { Pinned = pinned });

    public void SetPaused(string id, bool paused) => Put(Get(id) with { Paused = paused });

    /// <summary>Keeps the buttons the widget's page put on Crew (written only when they changed). False when unchanged.</summary>
    public bool SetButtons(string id, IReadOnlyList<WidgetButton> buttons)
    {
        if (!File.Exists(InfoPath(id))) return false;
        var info = Get(id);
        if ((info.Buttons ?? []).SequenceEqual(buttons)) return false;
        Put(info with { Buttons = buttons.ToList() });
        return true;
    }

    /// <summary>Whether the user already let the widget run this command in this folder.</summary>
    public bool CommandAllowed(string id, WidgetCommand command) => (Get(id).Commands ?? []).Contains(command.Key, StringComparer.Ordinal);

    /// <summary>The user said yes to it: not asked again for this command in this folder.</summary>
    public void AllowCommand(string id, WidgetCommand command)
    {
        var info = Get(id);
        if (!(info.Commands ?? []).Contains(command.Key, StringComparer.Ordinal)) Put(info with { Commands = [.. info.Commands ?? [], command.Key] });
    }

    /// <summary>
    /// A ready-made widget (a gallery folder) copied in as saved round 1, with no agent session yet. One that declares
    /// assets is prepared first (<see cref="WidgetInstaller"/>).
    /// </summary>
    public WidgetInfo Install(string galleryDir)
    {
        using var staged = Stage(galleryDir);
        return Install(staged);
    }

    private static string Slug(string galleryDir) => Path.GetFileName(Path.TrimEndingDirectorySeparator(galleryDir));

    /// <summary>
    /// The saved widget installed from this gallery folder, or null. Widgets installed before Crew noted the source
    /// match by name.
    /// </summary>
    public WidgetInfo? Installed(GalleryItem item)
    {
        if (!Directory.Exists(root)) return null;
        WidgetInfo? byName = null;
        foreach (var dir in Directory.GetDirectories(root))
        {
            var id = Path.GetFileName(dir);
            WidgetInfo info;
            try
            {
                if (!File.Exists(InfoPath(id))) continue;
                info = Get(id);
            }
            catch (JsonException) { continue; }
            if (info.SavedVersion is null) continue;
            if (info.Gallery == item.Slug) return info;
            if (info.Gallery is null && string.Equals(info.Name, item.Name, StringComparison.OrdinalIgnoreCase)) byName ??= info;
        }
        return byName;
    }

    /// <summary>
    /// Replaces an installed widget's files with the gallery's current copy, saved as a new round. Its id, saved data
    /// (crew.storage) and folders stay.
    /// </summary>
    public WidgetInfo Reinstall(string id, string galleryDir)
    {
        using var staged = Stage(galleryDir);
        return Reinstall(id, staged);
    }

    /// <summary>
    /// Brings installed gallery widgets up to the gallery shipped with this Crew (a new release carries new widget
    /// files, but an installed widget is its own copy). Only widgets nobody changed: their saved files still match the
    /// gallery copy they were installed from. One installed before Crew kept that fingerprint counts as unchanged while
    /// it is still its install round (saved version 1); edits by an agent or by hand stay. Run before the widgets load.
    /// The ids updated. Never waits for the network: one whose asset pack has to be downloaded keeps its old copy and
    /// joins <paramref name="waiting"/>.
    /// </summary>
    /// <param name="packs">The packs already downloaded.</param>
    public IReadOnlyList<string> UpdateFromGallery(IReadOnlyList<GalleryItem> items, AssetPacks? packs = null, ICollection<(string Id, GalleryItem Item)>? waiting = null)
    {
        var updated = new List<string>();
        if (!Directory.Exists(root)) return updated;
        var bySlug = items.ToDictionary(i => i.Slug, StringComparer.OrdinalIgnoreCase);
        foreach (var dir in Directory.GetDirectories(root))
        {
            var id = Path.GetFileName(dir);
            WidgetInfo info;
            try
            {
                if (!File.Exists(InfoPath(id))) continue;
                info = Get(id);
            }
            catch (JsonException) { continue; }
            if (info.Gallery is null || info.SavedVersion is not { } saved || !bySlug.TryGetValue(info.Gallery, out var item)) continue;
            // A widget installed before widgets had colours (or edited since): its gallery entry's colour.
            if (info.Color is null && item.Color is not null) Put(info = info with { Color = item.Color });
            var savedDir = VersionDir(id, saved);
            if (!Directory.Exists(savedDir)) continue;
            var shipped = Fingerprint(item.Dir);
            var mine = Fingerprint(savedDir);
            if (mine == shipped) { if (info.GalleryHash != shipped) Put(info with { GalleryHash = shipped }); continue; }
            if (!Untouched(info, saved, savedDir, mine)) continue;
            StagedWidget? staged;
            try { staged = StageOffline(info, item.Dir, packs); }
            catch (InvalidDataException) { staged = null; } // a pack that doesn't unpack: the others still update
            if (staged is null) { waiting?.Add((id, item)); continue; }
            using (staged) Replace(info, staged);
            updated.Add(id);
        }
        return updated;
    }

    /// <summary>preinstalled.json in the store: the gallery widgets marked preinstalled that were put in once.</summary>
    public const string PreinstalledFile = "preinstalled.json";

    /// <summary>
    /// Gallery widgets marked "preinstalled" (meta.json), installed by themselves the first time a Crew has them, once:
    /// one the user removes stays removed (<see cref="PreinstalledFile"/> keeps the ones put in), and one already
    /// installed isn't added twice. Run before the widgets load. The ids installed. One whose asset pack isn't in
    /// <paramref name="packs"/> joins <paramref name="waiting"/> and isn't put in yet.
    /// </summary>
    public IReadOnlyList<string> InstallPreinstalled(IReadOnlyList<GalleryItem> items, AssetPacks? packs = null, ICollection<GalleryItem>? waiting = null)
    {
        var path = Path.Combine(root, PreinstalledFile);
        var seeded = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            if (File.Exists(path) && JsonSerializer.Deserialize<List<string>>(File.ReadAllText(path)) is { } had) seeded.UnionWith(had.Where(s => !string.IsNullOrWhiteSpace(s)));
        }
        catch (JsonException) { }
        var installed = new List<string>();
        var changed = false;
        foreach (var item in items.Where(i => i.Preinstalled && !seeded.Contains(i.Slug)))
        {
            if (Installed(item) is null)
            {
                using var staged = StageOffline(null, item.Dir, packs);
                if (staged is null) { waiting?.Add(item); continue; }
                installed.Add(Install(staged).Id);
            }
            seeded.Add(item.Slug);
            changed = true;
        }
        if (changed)
        {
            Directory.CreateDirectory(root);
            File.WriteAllText(path, JsonSerializer.Serialize(seeded));
        }
        return installed;
    }

    /// <summary>
    /// The gallery has a newer copy than the one this widget was installed from (one installed before Crew kept the
    /// fingerprint: its saved files differ from the gallery's). The gallery card's Update.
    /// </summary>
    public bool UpdateAvailable(WidgetInfo info, GalleryItem item)
    {
        var shipped = Fingerprint(item.Dir);
        if (info.GalleryHash is { } h) return h != shipped;
        return info.SavedVersion is { } saved && Directory.Exists(VersionDir(info.Id, saved)) && Fingerprint(VersionDir(info.Id, saved)) != shipped;
    }

    /// <summary>The version (meta.json "version") of the widget's saved files, or null.</summary>
    public string? InstalledVersion(WidgetInfo info) =>
        info.SavedVersion is { } saved ? Meta.Version(Path.Combine(VersionDir(info.Id, saved), "meta.json")) : null;

    /// <summary>
    /// A widget folder's files and their bytes, as one SHA-256 (hex): equal folders, equal fingerprints. One whose
    /// meta.json declares an <see cref="AssetPack"/> leaves its top assets\ folder out: the pack's SHA-256 is in
    /// meta.json, so the gallery's copy (no assets) and the installed one (with them) still match.
    /// </summary>
    public static string Fingerprint(string dir) => Hash(dir, Meta.Assets(Path.Combine(dir, "meta.json")) is not null);

    private static string Hash(string dir, bool skipAssets)
    {
        using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        foreach (var file in Directory.GetFiles(dir, "*", SearchOption.AllDirectories)
                     .Select(f => (Full: f, Rel: Path.GetRelativePath(dir, f).Replace(Path.DirectorySeparatorChar, '/')))
                     .Where(f => !skipAssets || !f.Rel.StartsWith(AssetsFolder + "/", StringComparison.OrdinalIgnoreCase))
                     .OrderBy(f => f.Rel, StringComparer.Ordinal))
        {
            sha.AppendData(System.Text.Encoding.UTF8.GetBytes(file.Rel + "\n"));
            var bytes = File.ReadAllBytes(file.Full);
            sha.AppendData(BitConverter.GetBytes(bytes.LongLength));
            sha.AppendData(bytes);
        }
        return Convert.ToHexString(sha.GetHashAndReset());
    }

    public WidgetFolder AddFolder(string id, string path)
    {
        var info = Get(id);
        var full = Path.GetFullPath(path).TrimEnd('\\', '/');
        var folders = info.Folders ?? [];
        if (folders.FirstOrDefault(f => string.Equals(Path.GetFullPath(f.Path).TrimEnd('\\', '/'), full, StringComparison.OrdinalIgnoreCase)) is { } known)
            return known;
        var folder = new WidgetFolder("f" + info.NextFolder, Path.GetFileName(full) is { Length: > 0 } n ? n : full, full);
        Put(info with { Folders = [.. folders, folder], NextFolder = info.NextFolder + 1 });
        return folder;
    }

    public bool ForgetFolder(string id, string folderId)
    {
        var info = Get(id);
        var folders = info.Folders ?? [];
        if (folders.All(f => f.Id != folderId)) return false;
        Put(info with { Folders = folders.Where(f => f.Id != folderId).ToList() });
        return true;
    }

    private string DataPath(string id) => Path.Combine(Dir(id), "data.json");

    private Dictionary<string, JsonElement> Data(string id) =>
        File.Exists(DataPath(id)) ? JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(File.ReadAllText(DataPath(id))) ?? [] : [];

    public JsonElement? DataGet(string id, string key) => Data(id).TryGetValue(key, out var v) ? v : null;

    public void DataSet(string id, string key, JsonElement value)
    {
        var data = Data(id);
        data[key] = value.Clone();
        File.WriteAllText(DataPath(id), JsonSerializer.Serialize(data));
    }

    public bool DataRemove(string id, string key)
    {
        var data = Data(id);
        if (!data.Remove(key)) return false;
        File.WriteAllText(DataPath(id), JsonSerializer.Serialize(data));
        return true;
    }

    public IReadOnlyList<string> DataKeys(string id) => Data(id).Keys.ToList();

    /// <summary>The saved widgets, oldest first, read only (<see cref="LoadSaved"/> also tidies them up, at start).</summary>
    public IReadOnlyList<WidgetInfo> Saved()
    {
        if (!Directory.Exists(root)) return [];
        var saved = new List<WidgetInfo>();
        foreach (var dir in Directory.GetDirectories(root))
        {
            var id = Path.GetFileName(dir);
            try { if (File.Exists(InfoPath(id)) && Get(id) is { SavedVersion: not null } info) saved.Add(info); }
            catch (JsonException) { }
        }
        return saved.OrderBy(w => w.Created).ToList();
    }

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
