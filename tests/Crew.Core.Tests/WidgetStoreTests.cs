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
}
