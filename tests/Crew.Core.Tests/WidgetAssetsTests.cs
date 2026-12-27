using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using Crew.Core.Widgets;

namespace Crew.Core.Tests;

/// <summary>Gallery widgets whose assets are downloaded: the pack, installs, updates at start and in the background.</summary>
public sealed class WidgetAssetsTests : IDisposable
{
    private const string Url = "https://assets.test/crew/game.zip";
    private readonly string _base = Path.Combine(Path.GetTempPath(), "crew-assets-" + Guid.NewGuid().ToString("N"));
    private readonly WidgetStore _store;
    private readonly Server _server = new();
    private readonly AssetPacks _packs;
    private readonly WidgetInstaller _installer;

    public WidgetAssetsTests()
    {
        _store = new WidgetStore(Path.Combine(_base, "widgets"));
        _packs = new AssetPacks(Cache, new HttpClient(_server), TimeSpan.FromSeconds(10));
        _installer = new WidgetInstaller(_store, _packs);
    }

    public void Dispose()
    {
        if (Directory.Exists(_base)) Directory.Delete(_base, true);
    }

    private string Cache => Path.Combine(_base, "packs");
    private string GalleryDir => Path.Combine(_base, "gallery", "game");
    private GalleryItem Item => new("game", "Game", "x", "", GalleryDir);

    /// <summary>Answers with the bytes at each address; anything else is offline.</summary>
    private sealed class Server : HttpMessageHandler
    {
        public readonly Dictionary<string, Func<HttpContent>> Files = [];
        public int Asked;
        public TaskCompletionSource? Hold;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Interlocked.Increment(ref Asked);
            if (Hold is { } hold) await hold.Task.WaitAsync(ct);
            if (!Files.TryGetValue(request.RequestUri!.ToString(), out var content)) throw new HttpRequestException("offline");
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = content() };
        }
    }

    /// <summary>A body that doesn't say its length, and after its bytes may never end.</summary>
    private sealed class Body(byte[] bytes, bool stuck = false) : HttpContent
    {
        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context) => throw new NotSupportedException();
        protected override bool TryComputeLength(out long length) { length = 0; return false; }
        protected override Task<Stream> CreateContentReadStreamAsync() => Task.FromResult<Stream>(new Slow(bytes, stuck));

        private sealed class Slow(byte[] bytes, bool stuck) : MemoryStream(bytes)
        {
            public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default)
            {
                var n = await base.ReadAsync(buffer, ct);
                if (n == 0 && stuck) await Task.Delay(Timeout.Infinite, ct);
                return n;
            }
        }
    }

    private static byte[] Zip(params (string Name, string Text)[] files)
    {
        var to = new MemoryStream();
        using (var zip = new ZipArchive(to, ZipArchiveMode.Create, leaveOpen: true))
            foreach (var (name, text) in files)
            {
                using var w = new StreamWriter(zip.CreateEntry(name).Open());
                w.Write(text);
            }
        return to.ToArray();
    }

    private static AssetPack PackOf(byte[] zip, string url = Url) => new(url, Convert.ToHexString(SHA256.HashData(zip)).ToLowerInvariant(), zip.Length);

    /// <summary>The gallery ships this page, declaring this pack (null: none); the server has it unless told not to.</summary>
    private AssetPack? Ship(string page, byte[]? zip, bool online = true, string url = Url)
    {
        Directory.CreateDirectory(GalleryDir);
        File.WriteAllText(Path.Combine(GalleryDir, "index.html"), page);
        var pack = zip is null ? null : PackOf(zip, url);
        File.WriteAllText(Path.Combine(GalleryDir, "meta.json"), JsonSerializer.Serialize(new
        {
            name = "Game", icon = "x", assets = pack is null ? null : new { url = pack.Url, sha256 = pack.Sha256, size = pack.Size },
        }));
        if (zip is not null && online) _server.Files[url] = () => new ByteArrayContent(zip);
        return pack;
    }

    private static readonly byte[] One = Zip(("assets/", ""), ("assets/a.webp", "one"), ("assets/sound/b.ogg", "b"));
    private static readonly byte[] Two = Zip(("assets/a.webp", "two"));

    private async Task<string> InstallAsync()
    {
        using var staged = await _installer.PrepareAsync(Item);
        return _store.Install(staged).Id;
    }

    private string Read(string id, string file) => File.ReadAllText(Path.Combine(_store.CurrentDir(id), file));
    private void NothingStaged() => Assert.False(Directory.Exists(_store.Root + ".staging"));

    private sealed class Heard : IProgress<int>
    {
        public readonly List<int> All = [];
        public void Report(int value) { lock (All) All.Add(value); }
    }

    [Fact]
    public async Task Install_downloads_the_pack_and_unpacks_it_into_the_widget()
    {
        Ship("v1", One);
        var heard = new Heard();
        string id;
        using (var staged = await _installer.PrepareAsync(Item, percent: heard)) id = _store.Install(staged).Id;

        Assert.Equal("v1", Read(id, "index.html"));
        Assert.Equal("one", Read(id, "assets/a.webp"));
        Assert.Equal("b", Read(id, "assets/sound/b.ogg"));
        Assert.Equal((1, (int?)1, "game"), (_store.Get(id).Round, _store.Get(id).SavedVersion, _store.Get(id).Gallery));
        Assert.Equal((0, 100), (heard.All[0], heard.All[^1]));
        Assert.False(_store.UpdateAvailable(_store.Get(id), Item));
        NothingStaged();
        _store.LoadSaved(); // the next start
        Assert.Equal("one", Read(id, "assets/a.webp"));

        await InstallAsync(); // already here: no second download
        Assert.Equal(1, _server.Asked);
    }

    [Fact]
    public async Task A_download_that_fails_installs_nothing()
    {
        var pack = Ship("v1", One)!;
        var wrong = (byte[])One.Clone();
        wrong[^1] ^= 1;
        foreach (var (content, says) in new (Func<HttpContent>?, string)[]
        {
            (null, "can't be reached"),
            (() => new ByteArrayContent(wrong), "damaged"),
            (() => new ByteArrayContent([.. One, 1]), "wrong size"),
            (() => new Body([.. One, 1]), "wrong size"),
            (() => new Body(One[..^1]), "stopped early"),
        })
        {
            _server.Files.Clear();
            if (content is not null) _server.Files[Url] = content;
            var ex = await Assert.ThrowsAsync<AssetPackException>(() => _installer.PrepareAsync(Item));
            Assert.Contains(says, ex.Message);
            Assert.Null(_store.Installed(Item));
            Assert.Empty(Directory.GetFiles(Cache)); // no half download either
            NothingStaged();
        }
        Assert.Throws<InvalidOperationException>(() => _store.Install(GalleryDir)); // never without its assets
        Assert.Null(_packs.Cached(pack));
    }

    [Theory]
    [InlineData("http://assets.test/a.zip", 64, 10)]
    [InlineData("nowhere", 64, 10)]
    [InlineData(Url, 63, 10)]
    [InlineData(Url, 64, 0)]
    [InlineData(Url, 64, AssetPacks.MaxBytes + 1)]
    public async Task A_wrong_declaration_is_refused_without_asking_the_server(string url, int hex, long size)
    {
        await Assert.ThrowsAsync<AssetPackException>(() => _packs.GetAsync(new AssetPack(url, new string('a', hex), size)));
        await Assert.ThrowsAsync<AssetPackException>(() => _packs.GetAsync(new AssetPack(Url, "../" + new string('a', 61), 10)));
        Assert.Equal(0, _server.Asked);
    }

    [Theory]
    [InlineData("../evil.txt")]
    [InlineData("assets/../../evil.txt")]
    [InlineData("assets/../index.html")]
    [InlineData("assets\\..\\evil.txt")]
    [InlineData("assets/c:evil.txt")]
    [InlineData("/evil.txt")]
    [InlineData("index.html")]
    [InlineData("assets")]
    public async Task A_pack_that_writes_outside_assets_installs_nothing(string entry)
    {
        Ship("v1", Zip(("assets/a.webp", "one"), (entry, "evil")));
        await Assert.ThrowsAsync<AssetPackException>(() => _installer.PrepareAsync(Item));
        Assert.Null(_store.Installed(Item));
        Assert.Empty(Directory.GetFiles(_base, "evil*", SearchOption.AllDirectories));
        NothingStaged();
    }

    [Fact]
    public void A_pack_that_unpacks_to_too_much_is_refused()
    {
        Directory.CreateDirectory(_base);
        var zip = Path.Combine(_base, "big.zip");
        File.WriteAllBytes(zip, Zip(("assets/a", new string('0', 600)), ("assets/b", new string('0', 600))));
        Assert.Throws<InvalidDataException>(() => AssetPacks.Unpack(zip, Path.Combine(_base, "out"), maxBytes: 1000));
        AssetPacks.Unpack(zip, Path.Combine(_base, "out2"), maxBytes: 1200);
    }

    [Fact]
    public async Task A_download_that_stops_moving_ends()
    {
        var pack = PackOf(One);
        var packs = new AssetPacks(Cache, new HttpClient(_server), TimeSpan.FromMilliseconds(200));
        _server.Files[Url] = () => new Body(One[..10], stuck: true);
        Assert.Contains("stopped", (await Assert.ThrowsAsync<AssetPackException>(() => packs.GetAsync(pack))).Message);
        _server.Hold = new TaskCompletionSource(); // no answer at all
        await Assert.ThrowsAsync<AssetPackException>(() => packs.GetAsync(pack));
        Assert.Empty(Directory.GetFiles(Cache));
    }

    [Fact]
    public async Task Two_at_once_share_a_download_and_cancelling_one_leaves_the_other()
    {
        var pack = Ship("v1", One)!;
        _server.Hold = new TaskCompletionSource();
        using var stop = new CancellationTokenSource();
        var first = _packs.GetAsync(pack, ct: stop.Token);
        var second = _packs.GetAsync(pack);
        var third = InstallAsync();
        stop.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => first);
        _server.Hold.SetResult();
        using var lease = await second;
        Assert.Equal("one", Read(await third, "assets/a.webp"));
        Assert.Equal(1, _server.Asked);

        // Everyone cancelled: the download stops, and the next one to ask starts afresh.
        var other = PackOf(Two, "https://assets.test/two.zip");
        _server.Files[other.Url] = () => new ByteArrayContent(Two);
        _server.Hold = new TaskCompletionSource();
        using var stopAll = new CancellationTokenSource();
        var alone = _packs.GetAsync(other, ct: stopAll.Token);
        stopAll.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => alone);
        _server.Hold = null;
        using var again = await _packs.GetAsync(other);
        Assert.True(File.Exists(again.Path));
    }

    [Fact]
    public async Task Prune_deletes_packs_no_widget_needs_but_not_one_in_use()
    {
        var pack = Ship("v1", One)!;
        var id = await InstallAsync();
        var old = PackOf(Two, "https://assets.test/two.zip");
        _server.Files[old.Url] = () => new ByteArrayContent(Two);
        var lease = await _packs.GetAsync(old);
        File.WriteAllText(Path.Combine(Cache, new string('b', 64) + ".x.part"), "cut off");

        _packs.Prune(_store.NeededPacks([Item]));
        Assert.Equal(2, Directory.GetFiles(Cache).Length); // the installed one's, and the one in use
        lease.Dispose();
        _packs.Prune(_store.NeededPacks([Item]));
        Assert.Equal(pack.Sha256 + ".zip", Path.GetFileName(Assert.Single(Directory.GetFiles(Cache))));
        _store.Delete(id);
        _packs.Prune(_store.NeededPacks([Item]));
        Assert.Empty(Directory.GetFiles(Cache));
    }

    [Fact]
    public async Task A_damaged_kept_pack_is_downloaded_again()
    {
        var pack = Ship("v1", One)!;
        await InstallAsync();
        File.WriteAllBytes(Path.Combine(Cache, pack.Sha256 + ".zip"), new byte[One.Length]);
        Assert.Null(_packs.Cached(pack));
        Assert.Equal("one", Read(await InstallAsync(), "assets/a.webp"));
        Assert.Equal(2, _server.Asked);
    }

    [Fact]
    public async Task Offline_an_update_keeps_the_old_copy_and_waits()
    {
        Ship("v1", One);
        var id = await InstallAsync();
        _store.DataSet(id, "k", JsonDocument.Parse("1").RootElement);
        var before = _store.Get(id);
        Ship("v2", Two, online: false, url: "https://assets.test/two.zip");

        var waiting = new List<(string Id, GalleryItem Item)>();
        Assert.Empty(_store.UpdateFromGallery([Item], _packs, waiting));
        Assert.Equal(id, Assert.Single(waiting).Id);
        Assert.Equal(1, _server.Asked); // the start never asks the server
        await Assert.ThrowsAsync<AssetPackException>(() => _installer.PrepareAsync(Item, _store.Get(id)));
        _store.LoadSaved();
        Assert.Equal(("v1", "one"), (Read(id, "index.html"), Read(id, "assets/a.webp")));
        Assert.Equal(before, _store.Get(id) with { Buttons = before.Buttons, Folders = before.Folders, Commands = before.Commands });
        Assert.True(_store.UpdateAvailable(_store.Get(id), Item));

        // Back online, in the background: prepared, then put in.
        _server.Files["https://assets.test/two.zip"] = () => new ByteArrayContent(Two);
        var due = _store.Get(id);
        Assert.True(_store.UpdateDue(due, Item));
        using (var staged = await _installer.PrepareAsync(Item, _store.Get(id))) Assert.True(_store.Update(due, staged));
        _store.LoadSaved();
        Assert.Equal(("v2", "two"), (Read(id, "index.html"), Read(id, "assets/a.webp")));
        Assert.False(File.Exists(Path.Combine(_store.CurrentDir(id), "assets", "sound", "b.ogg")));
        Assert.Equal(1, _store.DataGet(id, "k")?.GetInt32());
        Assert.False(_store.UpdateDue(_store.Get(id), Item));
        NothingStaged();
    }

    [Fact]
    public async Task An_update_that_changed_meanwhile_isnt_put_in()
    {
        Ship("v1", One);
        var id = await InstallAsync();
        Ship("v2", Two);
        var due = _store.Get(id);
        Assert.True(_store.UpdateDue(due, Item));
        using var staged = await _installer.PrepareAsync(Item, _store.Get(id));
        File.WriteAllText(Path.Combine(_store.CurrentDir(id), "index.html"), "mine");
        _store.Snapshot(id); // an agent round, not saved yet
        Assert.False(_store.Update(due, staged));
        _store.Save(id);
        Assert.False(_store.Update(due, staged));
        Assert.Equal("mine", Read(id, "index.html"));
        _store.Delete(id);
        Assert.False(_store.Update(due, staged));
    }

    [Fact]
    public async Task At_start_an_update_with_the_same_pack_or_a_kept_one_needs_no_network()
    {
        Ship("v1", One);
        var id = await InstallAsync();
        Directory.Delete(Cache, true);
        _server.Files.Clear();
        Ship("v2", One, online: false); // only the code changed
        Assert.Equal([id], _store.UpdateFromGallery([Item], _packs));
        Assert.Equal(("v2", "one"), (Read(id, "index.html"), Read(id, "assets/a.webp")));

        var two = Ship("v3", Two, url: "https://assets.test/two.zip")!;
        (await _packs.GetAsync(two)).Dispose(); // downloaded last time, its page was open
        _server.Files.Clear();
        Assert.Equal([id], _store.UpdateFromGallery([Item], _packs));
        Assert.Equal(("v3", "two"), (Read(id, "index.html"), Read(id, "assets/a.webp")));
        Assert.Equal(2, _server.Asked);
    }

    [Fact]
    public async Task A_widget_installed_when_the_gallery_held_the_assets_updates()
    {
        // The older gallery: assets among its files, none declared.
        Ship("v1", null);
        Directory.CreateDirectory(Path.Combine(GalleryDir, "assets"));
        File.WriteAllText(Path.Combine(GalleryDir, "assets", "a.webp"), "old");
        var plain = _store.Install(GalleryDir).Id;
        var legacy = _store.Install(GalleryDir).Id;
        _store.Put(_store.Get(legacy) with { GalleryHash = null }); // before Crew kept the fingerprint
        var edited = _store.Install(GalleryDir).Id;
        File.WriteAllText(Path.Combine(_store.CurrentDir(edited), "assets", "a.webp"), "mine");
        _store.Snapshot(edited);
        _store.Save(edited);

        Directory.Delete(Path.Combine(GalleryDir, "assets"), true);
        Ship("v2", One);
        var waiting = new List<(string Id, GalleryItem Item)>();
        Assert.Empty(_store.UpdateFromGallery([Item], _packs, waiting));
        Assert.Equal(new[] { plain, legacy }.Order(), waiting.Select(w => w.Id).Order());
        foreach (var (id, item) in waiting)
        {
            var due = _store.Get(id);
            Assert.True(_store.UpdateDue(due, item));
            using var staged = await _installer.PrepareAsync(item, _store.Get(id));
            Assert.True(_store.Update(due, staged));
            Assert.Equal(("v2", "one"), (Read(id, "index.html"), Read(id, "assets/a.webp")));
        }
        Assert.Equal(1, _server.Asked);
        Assert.False(_store.UpdateDue(_store.Get(edited), Item));
        Assert.Equal(("v1", "mine"), (Read(edited, "index.html"), Read(edited, "assets/a.webp")));
        Assert.Empty(_store.UpdateFromGallery([Item], _packs));
    }

    [Theory]
    [InlineData("index.html")]
    [InlineData("assets/a.webp")] // not in the fingerprint, still an edit
    public async Task An_edited_widget_is_left_alone(string file)
    {
        Ship("v1", One);
        var id = await InstallAsync();
        File.WriteAllText(Path.Combine(_store.CurrentDir(id), file), "mine");
        _store.Snapshot(id);
        _store.Save(id);
        Ship("v2", One);
        Assert.Empty(_store.UpdateFromGallery([Item], _packs));
        Assert.False(_store.UpdateDue(_store.Get(id), Item));
        Assert.Equal("mine", Read(id, file));

        // The user's own Update takes the gallery's, assets whole again.
        using (var staged = await _installer.PrepareAsync(Item, _store.Get(id))) _store.Reinstall(id, staged);
        Assert.Equal(("v2", "one"), (Read(id, "index.html"), Read(id, "assets/a.webp")));
    }

    [Fact]
    public async Task A_reinstall_that_cant_replace_the_files_leaves_the_old_copy()
    {
        Ship("v1", One);
        var id = await InstallAsync();
        Ship("v2", Two);
        using var staged = await _installer.PrepareAsync(Item, _store.Get(id));
        using (File.Open(Path.Combine(_store.CurrentDir(id), "index.html"), FileMode.Open, FileAccess.Read, FileShare.Read))
            Assert.ThrowsAny<Exception>(() => _store.Reinstall(id, staged));
        Assert.Equal(1, _store.Get(id).SavedVersion);
        Assert.Equal(("v1", "one"), (Read(id, "index.html"), Read(id, "assets/a.webp")));
        _store.LoadSaved();
        Assert.Equal(("v1", "one"), (Read(id, "index.html"), Read(id, "assets/a.webp")));
    }

    [Fact]
    public void The_fingerprint_leaves_out_the_top_assets_folder_only_when_a_pack_is_declared()
    {
        Ship("v1", One);
        void Write(string file, string text)
        {
            var path = Path.Combine(GalleryDir, file);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, text);
        }
        var declared = WidgetStore.Fingerprint(GalleryDir);
        Write("assets/a.webp", "one");
        Assert.Equal(declared, WidgetStore.Fingerprint(GalleryDir));
        Write("vendor/assets/x.js", "x"); // another assets folder counts
        Assert.NotEqual(declared, WidgetStore.Fingerprint(GalleryDir));
        var before = WidgetStore.Fingerprint(GalleryDir);
        Ship("v1", Two); // a new pack
        Assert.NotEqual(before, WidgetStore.Fingerprint(GalleryDir));

        Ship("v1", null);
        var plain = WidgetStore.Fingerprint(GalleryDir);
        Write("assets/a.webp", "two");
        Assert.NotEqual(plain, WidgetStore.Fingerprint(GalleryDir));
    }

    [Fact]
    public async Task A_preinstalled_widget_with_a_pack_waits_for_it()
    {
        var pack = Ship("v1", One)!;
        var item = Item with { Preinstalled = true };
        var waiting = new List<GalleryItem>();
        Assert.Empty(_store.InstallPreinstalled([item], _packs, waiting));
        Assert.Single(waiting);
        using var lease = await _packs.GetAsync(pack);
        var id = Assert.Single(_store.InstallPreinstalled([item], _packs));
        Assert.Equal("one", Read(id, "assets/a.webp"));
        Assert.Empty(_store.InstallPreinstalled([item], _packs)); // once
    }
}
