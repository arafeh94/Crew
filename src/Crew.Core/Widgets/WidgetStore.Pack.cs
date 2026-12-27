using System.IO.Compression;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Crew.Core.Widgets;

/// <summary>
/// Pack: a saved widget's files as one .crewwidget (index.html and the rest, with a meta.json naming it, zipped and
/// encrypted, with a password or Crew's own key: <see cref="PackCrypto"/>), to share or keep. What the widget saved
/// (crew.storage) and the folders it was given stay on this PC: they are kept beside its files, not among them, and can
/// hold keys. Unpack: such a pack (or a plain .zip, as packs were before) installed as a new widget.
/// </summary>
public sealed partial class WidgetStore
{
    /// <summary><see cref="WidgetInfo.Gallery"/> of an unpacked widget: no gallery folder is named like this.</summary>
    public const string Unpacked = ":unpacked";

    private const int MaxEntries = 5000;
    private const long MaxBytes = 200L * 1024 * 1024;

    /// <summary>
    /// Writes the widget's saved files, zipped and encrypted (<see cref="PackCrypto"/>), to <paramref name="packPath"/>
    /// (replaced if there). <paramref name="password"/>: only it unpacks it; none (or empty): any Crew does.
    /// </summary>
    public void Pack(string id, string packPath, string? password = null)
    {
        var zipPath = packPath + ".zip.part";
        try
        {
            PackZip(id, zipPath);
            var temp = packPath + ".part";
            File.WriteAllBytes(temp, PackCrypto.Encrypt(File.ReadAllBytes(zipPath), password));
            File.Move(temp, packPath, overwrite: true);
        }
        finally { if (File.Exists(zipPath)) File.Delete(zipPath); }
    }

    /// <summary>The widget's saved files as a plain .zip (what <see cref="Pack"/> encrypts).</summary>
    private void PackZip(string id, string zipPath)
    {
        var info = Get(id);
        if (info.SavedVersion is not { } saved || !Directory.Exists(VersionDir(id, saved)))
            throw new InvalidOperationException($"{info.Name} isn't saved yet: save it, then pack it.");
        var from = VersionDir(id, saved);

        // meta.json keeps what the widget's own says (description, version, colour) and gets its name and glyph.
        var meta = new JsonObject();
        var own = Path.Combine(from, "meta.json");
        if (File.Exists(own))
        {
            try { if (JsonNode.Parse(File.ReadAllText(own)) is JsonObject o) meta = o; }
            catch (JsonException) { }
        }
        meta["name"] = info.Name;
        if (!WidgetDrawing.Is(info.Icon)) meta["icon"] = info.Icon; // a drawn one is its icon.svg, packed with the files

        var temp = zipPath + ".part";
        if (File.Exists(temp)) File.Delete(temp);
        using (var zip = ZipFile.Open(temp, ZipArchiveMode.Create))
        {
            foreach (var file in Directory.EnumerateFiles(from, "*", SearchOption.AllDirectories))
            {
                var name = Path.GetRelativePath(from, file).Replace(Path.DirectorySeparatorChar, '/');
                if (name.Equals("meta.json", StringComparison.OrdinalIgnoreCase)) continue;
                zip.CreateEntryFromFile(file, name, CompressionLevel.Optimal);
            }
            using var w = new StreamWriter(zip.CreateEntry("meta.json").Open());
            w.Write(meta.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
        }
        File.Move(temp, zipPath, overwrite: true);
    }

    /// <summary>
    /// Installs a packed widget as a new saved widget: a .crewwidget (decrypted with <paramref name="password"/> when it
    /// has one), or a plain .zip as packs were before, with index.html at its top or in its one top folder. A name
    /// already taken gets a number. Throws <see cref="WrongPasswordException"/> when the password (or none) doesn't
    /// open it, and <see cref="InvalidDataException"/> for a file that isn't a widget.
    /// </summary>
    public WidgetInfo Unpack(string packPath, string? password = null)
    {
        var temp = Path.Combine(Path.GetTempPath(), "crew-unpack-" + Guid.NewGuid().ToString("N")[..12]);
        var zipPath = packPath;
        try
        {
            if (PackCrypto.IsEncrypted(packPath))
            {
                if (new FileInfo(packPath).Length > MaxBytes) throw new InvalidDataException("This pack is over 200 MB: too big for a widget.");
                zipPath = temp + ".zip";
                File.WriteAllBytes(zipPath, PackCrypto.Decrypt(File.ReadAllBytes(packPath), password));
            }
            Extract(zipPath, temp);
            var top = temp;
            if (!File.Exists(Path.Combine(top, "index.html"))
                && Directory.GetFiles(top).Length == 0 && Directory.GetDirectories(top) is [var only])
                top = only;
            if (!File.Exists(Path.Combine(top, "index.html")))
                throw new InvalidDataException("This .zip isn't a packed widget: it has no index.html.");

            var meta = Path.Combine(top, "meta.json");
            var (name, icon, _) = Meta.Read(meta);
            var info = Create();
            CopyDir(top, CurrentDir(info.Id));
            Put(info with { Name = FreeName(name ?? Path.GetFileNameWithoutExtension(packPath)), Icon = icon ?? info.Icon, Color = Meta.Color(meta), Gallery = Unpacked });
            Snapshot(info.Id);
            Save(info.Id);
            return Get(info.Id);
        }
        finally
        {
            DeleteDir(temp);
            if (zipPath != packPath && File.Exists(zipPath)) File.Delete(zipPath);
        }
    }

    /// <summary>Unzips with limits (entries, size) and no entry outside <paramref name="to"/>.</summary>
    private static void Extract(string zipPath, string to)
    {
        ZipArchive zip;
        try { zip = ZipFile.OpenRead(zipPath); }
        catch (InvalidDataException) { throw new InvalidDataException("This file isn't a .zip."); }
        using (zip)
        {
            if (zip.Entries.Count > MaxEntries) throw new InvalidDataException($"This .zip has over {MaxEntries} files: too many for a widget.");
            if (zip.Entries.Sum(e => e.Length) > MaxBytes) throw new InvalidDataException("This .zip unpacks to over 200 MB: too big for a widget.");
            var root = Path.GetFullPath(to) + Path.DirectorySeparatorChar;
            Directory.CreateDirectory(root);
            foreach (var e in zip.Entries)
            {
                var path = Path.GetFullPath(Path.Combine(root, e.FullName));
                if (!path.StartsWith(root, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException($"This .zip writes outside its folder ({e.FullName}): not unpacked.");
                if (e.Name.Length == 0) { Directory.CreateDirectory(path); continue; }
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                e.ExtractToFile(path, overwrite: true);
            }
        }
    }

    /// <summary>The name, or "Name 2", "Name 3"… when a saved widget already has it (24 characters at most).</summary>
    private string FreeName(string name)
    {
        name = name.Trim() is { Length: > 0 } n ? n : DefaultName;
        if (name.Length > 24) name = name[..24].TrimEnd();
        var taken = Saved().Select(w => w.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (!taken.Contains(name)) return name;
        for (var i = 2; ; i++)
        {
            var suffix = " " + i;
            var candidate = (name.Length + suffix.Length > 24 ? name[..(24 - suffix.Length)].TrimEnd() : name) + suffix;
            if (!taken.Contains(candidate)) return candidate;
        }
    }
}
