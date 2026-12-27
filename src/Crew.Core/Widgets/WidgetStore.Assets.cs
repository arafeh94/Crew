namespace Crew.Core.Widgets;

/// <summary>
/// A gallery widget's files made ready beside the store, its assets among them: the slow part of an install, done
/// before anything installed is touched. <see cref="WidgetStore.Install(StagedWidget)"/>, Reinstall or Update puts it
/// in; Dispose deletes what's left.
/// </summary>
public sealed class StagedWidget : IDisposable
{
    internal StagedWidget(string dir, string galleryDir) => (Dir, GalleryDir) = (dir, galleryDir);

    internal string Dir { get; }
    internal string GalleryDir { get; }
    internal string GalleryHash { get; set; } = "";
    internal string? AssetsHash { get; set; }

    /// <summary>Two copies, as a widget has: the kept round and the one its page shows.</summary>
    internal string Version => Path.Combine(Dir, "versions", "0001");
    internal string Current => Path.Combine(Dir, "current");

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(Dir)) Directory.Delete(Dir, true);
            if (Path.GetDirectoryName(Dir) is { } parent && Directory.Exists(parent) && !Directory.EnumerateFileSystemEntries(parent).Any()) Directory.Delete(parent);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { } // the next start's CleanStaging
    }
}

/// <summary>
/// Gallery widgets whose meta.json declares an <see cref="AssetPack"/>: installed, they are the gallery's files plus
/// the pack's assets/ folder. Installs, reinstalls and updates are prepared here (<see cref="Stage"/>), then put in.
/// </summary>
public sealed partial class WidgetStore
{
    private const string AssetsFolder = "assets";

    /// <summary>Beside the store, not in it: <see cref="LoadSaved"/> clears folders in it that aren't widgets.</summary>
    private string StagingRoot => Path.TrimEndingDirectorySeparator(root) + ".staging";

    /// <summary>What an install cut off by Crew closing left. Once, at start, before any install.</summary>
    public void CleanStaging() => DeleteDir(StagingRoot);

    /// <summary>
    /// A gallery folder's files, ready to put in. One that declares assets needs them: from <paramref name="pack"/> (a
    /// checked zip) or <paramref name="assetsFrom"/> (<see cref="OwnAssets"/>). Any thread.
    /// </summary>
    public StagedWidget Stage(string galleryDir, string? pack = null, string? assetsFrom = null)
    {
        var declared = Meta.Assets(Path.Combine(galleryDir, "meta.json")) is not null;
        if (declared && pack is null && assetsFrom is null) throw new InvalidOperationException($"{Slug(galleryDir)} needs its assets downloaded first.");
        var staged = new StagedWidget(Path.Combine(StagingRoot, Guid.NewGuid().ToString("N")[..12]), galleryDir);
        try
        {
            CopyDir(galleryDir, staged.Version);
            if (declared)
            {
                var assets = Path.Combine(staged.Version, AssetsFolder);
                DeleteDir(assets); // a developer's own copy: the pack is what's declared
                if (pack is not null) AssetPacks.Unpack(pack, staged.Version);
                else CopyDir(assetsFrom!, assets);
                staged.AssetsHash = Hash(assets, skipAssets: false);
            }
            staged.GalleryHash = Fingerprint(galleryDir);
            CopyDir(staged.Version, staged.Current);
            return staged;
        }
        catch
        {
            staged.Dispose();
            throw;
        }
    }

    /// <summary>
    /// The installed widget's own assets folder, when it came from this same pack and nobody changed it: an update of
    /// only its code needs no download. Null otherwise. Reads every asset; any thread.
    /// </summary>
    public string? OwnAssets(WidgetInfo info, AssetPack pack)
    {
        if (info is not { SavedVersion: { } saved, AssetsHash: { } hash }) return null;
        var dir = VersionDir(info.Id, saved);
        var assets = Path.Combine(dir, AssetsFolder);
        return Meta.Assets(Path.Combine(dir, "meta.json"))?.Sha256 == pack.Sha256 && Directory.Exists(assets) && Hash(assets, skipAssets: false) == hash ? assets : null;
    }

    /// <summary>A prepared widget put in as saved round 1, with no agent session yet: all of it, or nothing.</summary>
    public WidgetInfo Install(StagedWidget staged)
    {
        var info = Create();
        try
        {
            MoveDir(staged.Version, VersionDir(info.Id, 1));
            PutInto(staged.Current, CurrentDir(info.Id));
            var meta = Path.Combine(staged.GalleryDir, "meta.json");
            var (name, icon, _) = Meta.Read(meta);
            Put(info = info with
            {
                Name = name ?? info.Name, Icon = icon ?? info.Icon, Color = Meta.Color(meta), Gallery = Slug(staged.GalleryDir),
                GalleryHash = staged.GalleryHash, AssetsHash = staged.AssetsHash, Round = 1, SavedVersion = 1,
            });
            return info;
        }
        catch
        {
            try { Delete(info.Id); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { } // never saved: cleared at the next start
            throw;
        }
    }

    /// <summary>
    /// Puts a prepared widget over an installed one, saved as a new round. Its id, saved data (crew.storage) and folders
    /// stay. widget.json names the new round only once all of it is there, so a failure (or Crew closing) leaves the old one.
    /// </summary>
    public WidgetInfo Reinstall(string id, StagedWidget staged)
    {
        var had = Get(id);
        var round = had.Round + 1;
        try
        {
            DeleteDir(VersionDir(id, round));
            MoveDir(staged.Version, VersionDir(id, round));
            ClearDir(CurrentDir(id));
            PutInto(staged.Current, CurrentDir(id));
            var info = Get(id);
            var meta = Path.Combine(staged.GalleryDir, "meta.json");
            var (name, icon, _) = Meta.Read(meta);
            Put(info with
            {
                Name = name ?? info.Name, Icon = icon ?? info.Icon, Color = Meta.Color(meta) ?? info.Color, Gallery = Slug(staged.GalleryDir),
                GalleryHash = staged.GalleryHash, AssetsHash = staged.AssetsHash, Round = round, SavedVersion = round,
            });
        }
        catch
        {
            PutBack(VersionDir(id, had.Round), CurrentDir(id));
            try { DeleteDir(VersionDir(id, round)); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { } // above the saved round: dropped at the next start
            throw;
        }
        Save(id); // the rounds before it go
        return Get(id);
    }

    /// <summary>
    /// The gallery has another copy than the widget's saved files, and nobody changed them. Reads every file: any
    /// thread (widget.json, which the UI thread writes, isn't read here).
    /// </summary>
    public bool UpdateDue(WidgetInfo info, GalleryItem item)
    {
        if (info.SavedVersion is not { } saved || info.Gallery != item.Slug) return false;
        var savedDir = VersionDir(info.Id, saved);
        if (!Directory.Exists(savedDir)) return false;
        var mine = Fingerprint(savedDir);
        return mine != Fingerprint(item.Dir) && Untouched(info, saved, savedDir, mine);
    }

    /// <summary>
    /// The saved files are still the gallery copy it was installed from. The fingerprint leaves a declared pack's files
    /// out, so those are checked on their own.
    /// </summary>
    private static bool Untouched(WidgetInfo info, int saved, string savedDir, string mine)
    {
        if (info.GalleryHash is { } h ? h != mine : saved != 1) return false;
        if (info.AssetsHash is not { } hash) return true;
        var assets = Path.Combine(savedDir, AssetsFolder);
        return Directory.Exists(assets) && Hash(assets, skipAssets: false) == hash;
    }

    /// <summary>
    /// Puts a prepared update in, unless the widget changed since it was <paramref name="was"/>, the one
    /// <see cref="UpdateDue"/> said yes to (edited, reinstalled or removed meanwhile). True when it went in.
    /// </summary>
    public bool Update(WidgetInfo was, StagedWidget staged)
    {
        if (Find(was.Id) is not { } now || now.SavedVersion != was.SavedVersion || now.Round != was.Round || now.GalleryHash != was.GalleryHash || now.Round != now.SavedVersion) return false;
        Replace(now, staged);
        return true;
    }

    /// <summary>
    /// An untouched widget takes the gallery's copy. The name and icon the gallery shipped before (the saved files are
    /// that copy): still those, they follow the new gallery's (a new icon reaches everyone); changed by the owner
    /// (renamed), theirs stay.
    /// </summary>
    private void Replace(WidgetInfo info, StagedWidget staged)
    {
        var saved = info.SavedVersion!.Value;
        var (wasName, wasIcon, _) = Meta.Read(Path.Combine(VersionDir(info.Id, saved), "meta.json"));
        DropAbove(info.Id, saved); // an unsaved round left over is dropped at start anyway
        Put(info with { Round = saved });
        var done = Reinstall(info.Id, staged);
        Put(done with
        {
            Name = info.Name == wasName ? done.Name : info.Name,
            Icon = info.Icon == wasIcon ? done.Icon : info.Icon,
        });
    }

    /// <summary>
    /// The update made ready without the network: a widget with no pack, its own assets (the same pack), or the pack
    /// already downloaded. Null when it has to be downloaded.
    /// </summary>
    private StagedWidget? StageOffline(WidgetInfo? info, string galleryDir, AssetPacks? packs)
    {
        if (Meta.Assets(Path.Combine(galleryDir, "meta.json")) is not { } pack) return Stage(galleryDir);
        if (info is not null && OwnAssets(info, pack) is { } own) return Stage(galleryDir, assetsFrom: own);
        using var lease = packs?.Cached(pack);
        return lease is null ? null : Stage(galleryDir, pack: lease.Path);
    }

    /// <summary>
    /// The packs the installed widgets would use (SHA-256s): each installed gallery widget's, as this gallery declares
    /// it. The others can go (<see cref="AssetPacks.Prune"/>).
    /// </summary>
    public IReadOnlySet<string> NeededPacks(IReadOnlyList<GalleryItem> items) =>
        items.Select(i => (Item: i, Pack: Meta.Assets(Path.Combine(i.Dir, "meta.json"))))
            .Where(x => x.Pack is not null && Installed(x.Item) is not null)
            .Select(x => x.Pack!.Sha256)
            .ToHashSet(StringComparer.Ordinal);

    /// <summary>
    /// Moves a folder. Just written, its files can be held for a moment (a virus scanner), which refuses the move:
    /// tried a few times, then copied.
    /// </summary>
    private static void MoveDir(string from, string to)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(to)!);
        for (var tries = 0; tries < 4; tries++)
        {
            try
            {
                Directory.Move(from, to);
                return;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Thread.Sleep(50); }
        }
        CopyDir(from, to);
    }

    /// <summary>Puts what's in a folder into another, which stays (a widget's page has it mapped).</summary>
    private static void PutInto(string from, string to)
    {
        foreach (var file in Directory.GetFiles(from)) File.Copy(file, Path.Combine(to, Path.GetFileName(file)), true);
        foreach (var sub in Directory.GetDirectories(from)) MoveDir(sub, Path.Combine(to, Path.GetFileName(sub)));
    }

    /// <summary>The old round's files back over a half-replaced current\, whatever can be: the next start restores it whole.</summary>
    private static void PutBack(string from, string to)
    {
        if (!Directory.Exists(from)) return;
        foreach (var file in Directory.GetFiles(from, "*", SearchOption.AllDirectories))
        {
            try
            {
                var path = Path.Combine(to, Path.GetRelativePath(from, file));
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                File.Copy(file, path, true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }
}
