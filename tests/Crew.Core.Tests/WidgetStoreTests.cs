using System.Text.Json;
using Crew.Core.Widgets;

namespace Crew.Core.Tests;

public sealed class WidgetStoreTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "crew-widgets-" + Guid.NewGuid().ToString("N"));
    private readonly WidgetStore _store;

    public WidgetStoreTests() => _store = new WidgetStore(_root);

    public void Dispose()
    {
        if (Directory.Exists(_root)) Directory.Delete(_root, true);
        if (Directory.Exists(_root + "-gallery")) Directory.Delete(_root + "-gallery", true);
        if (Directory.Exists(_root + "-zips")) Directory.Delete(_root + "-zips", true);
    }

    private string Zip(string name) => Path.Combine(Directory.CreateDirectory(_root + "-zips").FullName, name);

    /// <summary>A saved widget named Clock with a page, a script in a subfolder and something it saved.</summary>
    private string SavedClock()
    {
        var id = _store.Create().Id;
        Write(id, "<h1>clock</h1>");
        Directory.CreateDirectory(Path.Combine(_store.CurrentDir(id), "js"));
        Write(id, "tick()", Path.Combine("js", "app.js"));
        _store.Put(_store.Get(id) with { Name = "Clock", Icon = "\uE823" });
        _store.Snapshot(id);
        _store.Save(id);
        _store.DataSet(id, "secret", JsonDocument.Parse("\"aws-key\"").RootElement);
        _store.AddFolder(id, Path.GetTempPath());
        return id;
    }

    [Fact]
    public void Pack_then_unpack_makes_a_new_widget_without_its_saved_data_or_folders()
    {
        var id = SavedClock();
        var zip = Zip("clock.crewwidget");
        _store.Pack(id, zip);

        // Encrypted: a zip tool can't open it; inside is the widget's .zip.
        Assert.True(PackCrypto.IsEncrypted(zip));
        Assert.False(PackCrypto.NeedsPassword(zip));
        Assert.Throws<InvalidDataException>(() => System.IO.Compression.ZipFile.OpenRead(zip).Dispose());
        using (var archive = new System.IO.Compression.ZipArchive(new MemoryStream(PackCrypto.Decrypt(File.ReadAllBytes(zip), null))))
        {
            var names = archive.Entries.Select(e => e.FullName).Order().ToList();
            Assert.Equal(["index.html", "js/app.js", "meta.json"], names); // no data.json, no widget.json
        }
        Assert.Empty(Directory.GetFiles(_root + "-zips", "*.part")); // no half-written files left

        var copy = _store.Unpack(zip);
        Assert.NotEqual(id, copy.Id);
        Assert.Equal("Clock 2", copy.Name); // Clock is taken
        Assert.Equal("\uE823", copy.Icon);
        Assert.Equal(1, copy.SavedVersion);
        Assert.Equal(WidgetStore.Unpacked, copy.Gallery);
        Assert.Equal("<h1>clock</h1>", Read(copy.Id));
        Assert.Equal("tick()", File.ReadAllText(Path.Combine(_store.CurrentDir(copy.Id), "js", "app.js")));
        Assert.Empty(_store.DataKeys(copy.Id));
        Assert.Empty(copy.Folders ?? []);
        Assert.Contains(_store.LoadSaved(), w => w.Id == copy.Id); // survives a restart
    }

    [Fact]
    public void A_pack_with_a_password_unpacks_only_with_it()
    {
        var id = SavedClock();
        var pack = Zip("clock.crewwidget");
        _store.Pack(id, pack, "s3cret pass");

        Assert.True(PackCrypto.NeedsPassword(pack));
        Assert.Throws<WrongPasswordException>(() => _store.Unpack(pack));
        Assert.Throws<WrongPasswordException>(() => _store.Unpack(pack, "wrong"));
        Assert.Single(_store.LoadSaved()); // nothing installed by the failed tries

        var copy = _store.Unpack(pack, "s3cret pass");
        Assert.Equal("<h1>clock</h1>", Read(copy.Id));
    }

    [Fact]
    public void A_changed_or_cut_pack_is_refused()
    {
        var id = SavedClock();
        var pack = Zip("clock.crewwidget");
        _store.Pack(id, pack);
        var bytes = File.ReadAllBytes(pack);

        var flipped = (byte[])bytes.Clone();
        flipped[^1] ^= 1; // one bit of the files
        Assert.Throws<InvalidDataException>(() => PackCrypto.Decrypt(flipped, null));
        var header = (byte[])bytes.Clone();
        header[20] ^= 1; // the salt, which the tag covers too
        Assert.Throws<InvalidDataException>(() => PackCrypto.Decrypt(header, null));
        Assert.Throws<InvalidDataException>(() => PackCrypto.Decrypt(bytes[..30], null));

        // Each pack is encrypted afresh (its own salt and nonce): the same widget never gives the same bytes.
        var again = Zip("again.crewwidget");
        _store.Pack(id, again);
        Assert.NotEqual(bytes, File.ReadAllBytes(again));
    }

    [Fact]
    public void Pack_needs_a_saved_widget()
    {
        var id = _store.Create().Id;
        Write(id, "draft");
        Assert.Throws<InvalidOperationException>(() => _store.Pack(id, Zip("draft.zip")));
    }

    [Fact]
    public void Unpack_takes_a_zip_with_one_top_folder_and_names_it_from_the_file()
    {
        var zip = Zip("Team timer.zip");
        using (var archive = System.IO.Compression.ZipFile.Open(zip, System.IO.Compression.ZipArchiveMode.Create))
        using (var w = new StreamWriter(archive.CreateEntry("timer/index.html").Open())) w.Write("timer");
        var info = _store.Unpack(zip);
        Assert.Equal("Team timer", info.Name);
        Assert.Equal("timer", Read(info.Id));
    }

    [Fact]
    public void Unpack_refuses_what_isnt_a_widget_and_leaves_nothing_behind()
    {
        var noPage = Zip("nopage.zip");
        using (var archive = System.IO.Compression.ZipFile.Open(noPage, System.IO.Compression.ZipArchiveMode.Create))
        using (var w = new StreamWriter(archive.CreateEntry("readme.txt").Open())) w.Write("hi");
        var escape = Zip("escape.zip");
        using (var archive = System.IO.Compression.ZipFile.Open(escape, System.IO.Compression.ZipArchiveMode.Create))
        {
            using (var w = new StreamWriter(archive.CreateEntry("index.html").Open())) w.Write("x");
            using (var w = new StreamWriter(archive.CreateEntry("../outside.txt").Open())) w.Write("x");
        }
        var notZip = Zip("not.zip");
        File.WriteAllText(notZip, "plain text");

        Assert.Throws<InvalidDataException>(() => _store.Unpack(noPage));
        Assert.Throws<InvalidDataException>(() => _store.Unpack(escape));
        Assert.Throws<InvalidDataException>(() => _store.Unpack(notZip));
        Assert.False(File.Exists(Path.Combine(Path.GetTempPath(), "outside.txt")));
        Assert.Empty(_store.LoadSaved());
    }

    [Fact]
    public void An_unpacked_widget_named_like_a_gallery_one_is_not_that_gallery_widget()
    {
        var gallery = Path.Combine(_root + "-gallery", "clock");
        Directory.CreateDirectory(gallery);
        File.WriteAllText(Path.Combine(gallery, "index.html"), "gallery clock");
        File.WriteAllText(Path.Combine(gallery, "meta.json"), "{\"name\":\"Clock\"}");
        var id = SavedClock();
        var zip = Zip("clock.zip");
        _store.Pack(id, zip);
        _store.Delete(id);
        var copy = _store.Unpack(zip);

        var item = Gallery.List(_root + "-gallery").Single();
        Assert.Null(_store.Installed(item));
        Assert.Empty(_store.UpdateFromGallery([item]));
        Assert.Equal("<h1>clock</h1>", Read(copy.Id));
    }

    private void Write(string id, string text, string file = "index.html") => File.WriteAllText(Path.Combine(_store.CurrentDir(id), file), text);
    private string Read(string id) => File.ReadAllText(Path.Combine(_store.CurrentDir(id), "index.html"));

    [Fact]
    public void Create_makes_an_unsaved_widget_with_an_empty_current_folder()
    {
        var info = _store.Create();
        Assert.Null(info.SavedVersion);
        Assert.Equal(0, info.Round);
        Assert.Matches("^[a-z0-9]{8}$", info.Id);
        Assert.True(Directory.Exists(_store.CurrentDir(info.Id)));
        Assert.Empty(Directory.EnumerateFileSystemEntries(_store.CurrentDir(info.Id)));
        Assert.Equal(info, _store.Get(info.Id));
    }

    [Fact]
    public void A_widgets_buttons_are_kept_for_when_it_isnt_running()
    {
        var id = _store.Create().Id;
        Assert.Null(_store.Get(id).Buttons);
        IReadOnlyList<WidgetButton> chat =
        [
            new("jira-chat", ButtonPlaces.Inbox, "x", "Jira Chat", ["comment"], "M0 0 L1 1 Z"),
            new("jira-chat", ButtonPlaces.Comments, "x", "Open in Jira Chat", null, "M0 0 L1 1 Z"),
        ];
        Assert.True(_store.SetButtons(id, chat));
        Assert.False(_store.SetButtons(id, [.. chat])); // the same again: nothing written
        var kept = new WidgetStore(_root).Get(id).Buttons!; // after a restart
        Assert.Equal(chat, kept);
        Assert.Equal(["comment"], kept[0].Kinds);
        Assert.True(_store.SetButtons(id, [])); // the page took them away
        Assert.Empty(_store.Get(id).Buttons!);
        Assert.False(_store.SetButtons("no-such-widget", chat));
    }

    [Fact]
    public void Widgets_run_until_paused_and_stay_paused_until_resumed()
    {
        var id = _store.Create().Id;
        Assert.False(_store.Get(id).Paused);
        _store.SetPaused(id, true);
        Assert.True(new WidgetStore(_root).Get(id).Paused); // still paused after a restart
        _store.SetPaused(id, false);
        Assert.False(_store.Get(id).Paused);

        // widget.json files from before pausing existed read as running
        var path = Path.Combine(_store.Dir(id), "widget.json");
        var json = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(path))!.AsObject();
        json.Remove("paused");
        File.WriteAllText(path, json.ToJsonString());
        Assert.False(_store.Get(id).Paused);
    }

    [Fact]
    public void Widgets_are_pinned_until_unpinned_and_older_files_read_as_pinned()
    {
        var id = _store.Create().Id;
        Assert.True(_store.Get(id).Pinned);
        _store.SetPinned(id, false);
        Assert.False(_store.Get(id).Pinned);
        Assert.False(new WidgetStore(_root).Get(id).Pinned);
        _store.SetPinned(id, true);
        Assert.True(_store.Get(id).Pinned);

        var path = Path.Combine(_store.Dir(id), "widget.json");
        var json = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(path))!.AsObject();
        json.Remove("pinned");
        File.WriteAllText(path, json.ToJsonString());
        Assert.True(_store.Get(id).Pinned);
    }

    [Fact]
    public void Snapshot_then_undo_restores_the_previous_round()
    {
        var id = _store.Create().Id;
        Write(id, "v1");
        _store.Snapshot(id);
        Assert.Equal(1, _store.Get(id).Round);
        Write(id, "v2");
        _store.Snapshot(id);
        Assert.Equal(2, _store.Get(id).Round);

        Assert.True(_store.Undo(id));
        Assert.Equal("v1", Read(id));
        Assert.Equal(1, _store.Get(id).Round);
        Assert.False(_store.Undo(id));
    }

    [Fact]
    public void Save_then_cancel_returns_to_the_saved_round()
    {
        var id = _store.Create().Id;
        Write(id, "v1");
        _store.Snapshot(id);
        _store.Save(id);
        Assert.Equal(1, _store.Get(id).SavedVersion);
        Assert.Equal(["0001"], Directory.GetDirectories(Path.Combine(_store.Dir(id), "versions")).Select(Path.GetFileName));

        Write(id, "v2");
        _store.Snapshot(id);
        _store.Cancel(id);
        Assert.Equal("v1", Read(id));
        Assert.Equal(1, _store.Get(id).Round);
        Assert.False(Directory.Exists(Path.Combine(_store.Dir(id), "versions", "0002")));
    }

    [Fact]
    public void Undo_does_not_go_below_the_saved_round()
    {
        var id = _store.Create().Id;
        Write(id, "v1");
        _store.Snapshot(id);
        Write(id, "v2");
        _store.Snapshot(id);
        _store.Save(id);
        Write(id, "v3");
        _store.Snapshot(id);

        Assert.True(_store.Undo(id));
        Assert.Equal("v2", Read(id));
        Assert.False(_store.Undo(id));
    }

    [Fact]
    public void Cancel_on_a_never_saved_widget_deletes_it()
    {
        var id = _store.Create().Id;
        Write(id, "v1");
        _store.Snapshot(id);
        _store.Cancel(id);
        Assert.False(Directory.Exists(_store.Dir(id)));
    }

    [Fact]
    public void Rollback_restores_the_last_good_round()
    {
        var id = _store.Create().Id;
        Write(id, "v1");
        _store.Snapshot(id);
        Write(id, "broken");
        Write(id, "x", "extra.js");

        _store.Rollback(id);
        Assert.Equal("v1", Read(id));
        Assert.False(File.Exists(Path.Combine(_store.CurrentDir(id), "extra.js")));
    }

    [Fact]
    public void Rollback_before_any_round_empties_current()
    {
        var id = _store.Create().Id;
        Write(id, "broken");
        _store.Rollback(id);
        Assert.Empty(Directory.EnumerateFileSystemEntries(_store.CurrentDir(id)));
    }

    [Fact]
    public void LoadSaved_drops_unsaved_widgets_and_unsaved_rounds()
    {
        var a = _store.Create().Id;
        Write(a, "a1");
        _store.Snapshot(a);

        var b = _store.Create().Id;
        Write(b, "v1");
        _store.Snapshot(b);
        _store.Save(b);
        Write(b, "v2");
        _store.Snapshot(b);

        var stray = Path.Combine(_root, "strayfol");
        Directory.CreateDirectory(stray);

        var saved = _store.LoadSaved();
        Assert.Equal([b], saved.Select(w => w.Id));
        Assert.Equal("v1", Read(b));
        Assert.Equal(1, _store.Get(b).Round);
        Assert.False(Directory.Exists(_store.Dir(a)));
        Assert.False(Directory.Exists(stray));
    }

    [Fact]
    public void AddFolder_gives_new_ids_reuses_a_known_path_and_persists()
    {
        var id = _store.Create().Id;
        var music = _store.AddFolder(id, @"D:\Music");
        var books = _store.AddFolder(id, @"D:\Books");
        Assert.Equal(("f1", "Music"), (music.Id, music.Name));
        Assert.Equal("f2", books.Id);
        Assert.Equal(music, _store.AddFolder(id, @"d:\music\"));
        Assert.Equal([music, books], _store.Get(id).Folders);
    }

    [Fact]
    public void ForgetFolder_removes_it_and_its_id_is_not_reused()
    {
        var id = _store.Create().Id;
        _store.AddFolder(id, @"D:\A");
        Assert.True(_store.ForgetFolder(id, "f1"));
        Assert.False(_store.ForgetFolder(id, "f1"));
        Assert.Empty(_store.Get(id).Folders!);
        Assert.Equal("f2", _store.AddFolder(id, @"D:\B").Id);
    }

    [Fact]
    public void Data_round_trips_and_survives_rounds_undo_and_cancel()
    {
        var id = _store.Create().Id;
        Write(id, "v1");
        _store.Snapshot(id);
        _store.Save(id);
        _store.DataSet(id, "volume", JsonDocument.Parse("0.7").RootElement);
        _store.DataSet(id, "last", JsonDocument.Parse("""{"track":"a.mp3"}""").RootElement);
        Write(id, "v2");
        _store.Snapshot(id);
        _store.Cancel(id);

        Assert.Equal(0.7, _store.DataGet(id, "volume")!.Value.GetDouble());
        Assert.Equal("a.mp3", _store.DataGet(id, "last")!.Value.GetProperty("track").GetString());
        Assert.Equal(["last", "volume"], _store.DataKeys(id).Order());
        Assert.True(_store.DataRemove(id, "volume"));
        Assert.Null(_store.DataGet(id, "volume"));
        Assert.False(_store.DataRemove(id, "volume"));
        Assert.False(File.Exists(Path.Combine(_store.CurrentDir(id), "data.json")));
    }

    [Fact]
    public void Install_copies_a_gallery_widget_in_as_saved()
    {
        var gallery = Path.Combine(_root, "_gallery", "music");
        Directory.CreateDirectory(Path.Combine(gallery, "lib"));
        File.WriteAllText(Path.Combine(gallery, "index.html"), "music");
        File.WriteAllText(Path.Combine(gallery, "lib", "x.js"), "js");
        File.WriteAllText(Path.Combine(gallery, "meta.json"), """{"name":"Music","icon":"\uE8D6","description":"Play your folders"}""");

        var info = _store.Install(gallery);
        Assert.Equal("Music", info.Name);
        Assert.Equal("\uE8D6", info.Icon);
        Assert.Equal(1, info.SavedVersion);
        Assert.Equal(1, info.Round);
        Assert.Null(info.TaskId);
        Assert.Equal("music", Read(info.Id));
        Assert.True(File.Exists(Path.Combine(_store.CurrentDir(info.Id), "lib", "x.js")));
        Assert.NotEqual(info.Id, _store.Install(gallery).Id);
    }

    [Fact]
    public void A_new_gallery_copy_updates_installed_widgets_nobody_changed()
    {
        var gallery = Path.Combine(_root + "-gallery", "music"); // outside the store: start-up clears strays
        Directory.CreateDirectory(gallery);
        File.WriteAllText(Path.Combine(gallery, "index.html"), "v1");
        File.WriteAllText(Path.Combine(gallery, "meta.json"), """{"name":"Music","icon":"x"}""");
        var item = new GalleryItem("music", "Music", "x", "", gallery);
        var plain = _store.Install(gallery).Id;
        var edited = _store.Install(gallery).Id;
        _store.Put(_store.Get(plain) with { Name = "My music" });
        _store.DataSet(plain, "k", JsonDocument.Parse("1").RootElement);
        Write(edited, "mine"); // an agent round, saved
        _store.Snapshot(edited);
        _store.Save(edited);
        // Installed before Crew kept the fingerprint: its install round counts as unchanged.
        var legacy = _store.Install(gallery).Id;
        _store.Put(_store.Get(legacy) with { GalleryHash = null });

        Assert.Empty(_store.UpdateFromGallery([item])); // same files: nothing to do
        File.WriteAllText(Path.Combine(gallery, "index.html"), "v2"); // a new release
        Assert.Equal(new[] { plain, legacy }.Order(), _store.UpdateFromGallery([item]).Order());

        Assert.Equal("v2", Read(plain));
        Assert.Equal("My music", _store.Get(plain).Name);
        Assert.Equal(1, _store.DataGet(plain, "k")?.GetInt32());
        Assert.Equal("mine", Read(edited));
        _store.LoadSaved();
        Assert.Equal("v2", Read(plain));
        Assert.Equal("v2", Read(legacy));
        Assert.Equal("mine", Read(edited));

        // The next release updates it again: the fingerprint followed the update.
        File.WriteAllText(Path.Combine(gallery, "index.html"), "v3");
        Assert.Equal(new[] { plain, legacy }.Order(), _store.UpdateFromGallery([item]).Order());
        Assert.Equal("v3", Read(plain));

        // Versions: meta.json's "version", on the gallery item and on what's installed.
        Assert.Null(_store.InstalledVersion(_store.Get(plain)));
        File.WriteAllText(Path.Combine(gallery, "meta.json"), """{"name":"Music","icon":"x","version":"1.2"}""");
        Assert.True(_store.UpdateAvailable(_store.Get(edited), item));
        Assert.Equal("1.2", Gallery.List(_root + "-gallery").Single().Version);
        _store.UpdateFromGallery([item]);
        Assert.Equal("1.2", _store.InstalledVersion(_store.Get(plain)));
        Assert.False(_store.UpdateAvailable(_store.Get(plain), item));
        File.WriteAllText(Path.Combine(gallery, "meta.json"), """{"name":"Music","version":"one"}""");
        Assert.Null(Gallery.List(_root + "-gallery").Single().Version);
    }

    [Fact]
    public void A_gallery_update_brings_a_new_icon_and_name_unless_the_owner_changed_them()
    {
        var gallery = Path.Combine(_root + "-gallery", "game");
        Directory.CreateDirectory(gallery);
        File.WriteAllText(Path.Combine(gallery, "index.html"), "v1");
        File.WriteAllText(Path.Combine(gallery, "meta.json"), """{"name":"Game","icon":"pad"}""");
        var item = new GalleryItem("game", "Game", "pad", "", gallery);
        var plain = _store.Install(gallery).Id;
        var mine = _store.Install(gallery).Id;
        _store.Put(_store.Get(mine) with { Name = "My game", Icon = "star" });

        File.WriteAllText(Path.Combine(gallery, "index.html"), "v2");
        File.WriteAllText(Path.Combine(gallery, "meta.json"), """{"name":"Chess","icon":"knight"}""");
        Assert.Equal(new[] { plain, mine }.Order(), _store.UpdateFromGallery([item]).Order());

        Assert.Equal(("Chess", "knight"), (_store.Get(plain).Name, _store.Get(plain).Icon));
        Assert.Equal(("My game", "star"), (_store.Get(mine).Name, _store.Get(mine).Icon));
    }

    [Fact]
    public void Reinstall_replaces_the_files_and_keeps_data_and_folders()
    {
        var gallery = Path.Combine(_root, "_gallery", "music");
        Directory.CreateDirectory(gallery);
        File.WriteAllText(Path.Combine(gallery, "index.html"), "v1");
        File.WriteAllText(Path.Combine(gallery, "old.js"), "old");
        File.WriteAllText(Path.Combine(gallery, "meta.json"), """{"name":"Music","icon":"x"}""");
        var item = new GalleryItem("music", "Music", "x", "", gallery);

        Assert.Null(_store.Installed(item));
        var info = _store.Install(gallery);
        Assert.Equal("music", info.Gallery);
        Assert.Equal(info.Id, _store.Installed(item)?.Id);
        _store.AddFolder(info.Id, _root);
        _store.DataSet(info.Id, "k", JsonDocument.Parse("1").RootElement);

        File.WriteAllText(Path.Combine(gallery, "index.html"), "v2");
        File.Delete(Path.Combine(gallery, "old.js"));
        var again = _store.Reinstall(info.Id, gallery);

        Assert.Equal(info.Id, again.Id);
        Assert.Equal("v2", Read(info.Id));
        Assert.False(File.Exists(Path.Combine(_store.CurrentDir(info.Id), "old.js")));
        Assert.Equal(again.Round, again.SavedVersion);
        Assert.Single(again.Folders!);
        Assert.Equal(1, _store.DataGet(info.Id, "k")?.GetInt32());
        // What Crew loads at start is the reinstalled copy.
        _store.LoadSaved();
        Assert.Equal("v2", Read(info.Id));
    }

    [Fact]
    public void Installed_matches_older_installs_by_name()
    {
        var info = _store.Create();
        _store.Put(info with { Name = "Jira Chat" });
        _store.Snapshot(info.Id);
        _store.Save(info.Id);
        Assert.Equal(info.Id, _store.Installed(new GalleryItem("jira-chat", "Jira Chat", "", "", "x"))?.Id);
        Assert.Null(_store.Installed(new GalleryItem("music", "Music", "", "", "x")));
    }

    [Fact]
    public void Delete_removes_the_folder()
    {
        var id = _store.Create().Id;
        _store.Delete(id);
        Assert.False(Directory.Exists(_store.Dir(id)));
    }

    [Fact]
    public void Find_is_null_once_the_widget_is_gone()
    {
        var id = SavedClock();
        Assert.Equal("Clock", _store.Find(id)?.Name);
        _store.Delete(id); // uninstalled while a tab still asks about it
        Assert.Null(_store.Find(id));
        Assert.Null(_store.Find("never-was"));
        Assert.Throws<DirectoryNotFoundException>(() => _store.Get(id)); // Get still says so
    }

    [Fact]
    public void A_preinstalled_gallery_widget_is_put_in_once_and_a_removed_one_stays_removed()
    {
        var root = _root + "-gallery";
        foreach (var (slug, meta) in new[] { ("form", "{\"name\":\"Form\",\"preinstalled\":true}"), ("game", "{\"name\":\"Game\"}") })
        {
            Directory.CreateDirectory(Path.Combine(root, slug));
            File.WriteAllText(Path.Combine(root, slug, "index.html"), slug);
            File.WriteAllText(Path.Combine(root, slug, "meta.json"), meta);
        }
        var items = Gallery.List(root);
        Assert.Equal([true, false], items.Select(i => i.Preinstalled));

        var added = _store.InstallPreinstalled(items);
        var id = Assert.Single(added);
        Assert.Equal("form", _store.Get(id).Gallery);
        Assert.Empty(_store.InstallPreinstalled(items)); // once

        _store.Delete(id);
        Assert.Empty(new WidgetStore(_root).InstallPreinstalled(Gallery.List(root))); // removed: stays removed
    }
}
