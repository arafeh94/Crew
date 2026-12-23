using Crew.Core.Handlers;

namespace Crew.Core.Tests;

/// <summary>File handlers: the gallery's meta.json, which handler takes a file, and the installed copies.</summary>
public class FileHandlerTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "crew-handlers-" + Guid.NewGuid().ToString("N")[..8]);
    private readonly string _gallery;
    private readonly string _installed;

    public FileHandlerTests()
    {
        _gallery = Path.Combine(_root, "gallery");
        _installed = Path.Combine(_root, "installed");
        Viewer("markdown", """{"name":"Markdown","type":"viewer","extensions":[".md","MARKDOWN"],"mode":"text","start":"preview","preinstalled":true,"version":"1.0","color":"info"}""");
        Viewer("pdf", """{"name":"PDF","type":"viewer","extensions":[".pdf"],"mode":"binary"}""");
        Viewer("env", """{"name":"Env","type":"viewer","prefixes":[".env"],"filenames":[".envrc"],"mode":"text","start":"preview"}""");
        Language("dotenv", """{"name":"dotenv","type":"language","prefixes":[".env"],"preinstalled":true}""");
        Language("makefile", """{"name":"Makefile","type":"language","filenames":["Makefile"],"extensions":[".mk"]}""");
        Language("ignore", """{"name":"Ignore files","type":"language","extensions":[".gitignore"]}""");
        Directory.CreateDirectory(Path.Combine(_gallery, "broken"));
        File.WriteAllText(Path.Combine(_gallery, "broken", "meta.json"), """{"name":"No page","type":"viewer"}""");
        Directory.CreateDirectory(Path.Combine(_gallery, HandlerGallery.Shared));
        File.WriteAllText(Path.Combine(_gallery, HandlerGallery.Shared, "crew-handler.js"), "// v1");
    }

    public void Dispose()
    {
        try { Directory.Delete(_root, true); }
        catch (IOException) { }
    }

    private void Viewer(string slug, string meta)
    {
        var dir = Path.Combine(_gallery, slug);
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "meta.json"), meta);
        File.WriteAllText(Path.Combine(dir, "index.html"), "<html></html>");
    }

    private void Language(string slug, string meta)
    {
        var dir = Path.Combine(_gallery, slug);
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "meta.json"), meta);
        File.WriteAllText(Path.Combine(dir, "language.json"), """{"id":"x"}""");
    }

    [Fact]
    public void The_gallery_lists_handlers_with_their_page_or_grammar_and_skips_the_rest()
    {
        var all = HandlerGallery.List(_gallery);
        Assert.Equal(["dotenv", "env", "ignore", "makefile", "markdown", "pdf"], all.Select(h => h.Slug).Order(StringComparer.Ordinal));
        var md = all.Single(h => h.Slug == "markdown");
        Assert.Equal([".md", ".markdown"], md.Extensions);
        Assert.Equal((true, false, true, "info", "1.0"), (md.Preview, md.Binary, md.Preinstalled, md.Color, md.Version));
        Assert.True(all.Single(h => h.Slug == "pdf").Binary);
        Assert.Equal(HandlerKinds.Language, all.Single(h => h.Slug == "makefile").Kind);
    }

    [Fact]
    public void A_viewer_declares_its_database_commands_and_completion_and_nothing_outside_its_folder()
    {
        Viewer("sql", """
            {"name":"SQL","type":"viewer","extensions":[".sql"],"mode":"text","start":"code","database":true,"completion":"complete.js","language":"sql","format":true,
             "commands":[{"id":"uml","label":"Show UML","icon":"\uE8A1"},{"id":"uml","label":"Again"},{"id":"Bad Id","label":"x"},{"id":"rows","label":""},{"id":"tables","label":"Tables"}]}
            """);
        File.WriteAllText(Path.Combine(_gallery, "sql", "complete.js"), "// engine");
        Viewer("away", """{"name":"Away","type":"viewer","extensions":[".x"],"mode":"binary","database":true,"completion":"../sql/complete.js","language":"Not OK","format":true}""");

        var sql = HandlerGallery.Read(Path.Combine(_gallery, "sql"))!;
        Assert.True(sql.Database);
        Assert.Equal(("complete.js", "sql"), (sql.Completion, sql.Language));
        Assert.True(sql.Formats);
        Assert.Equal(["uml:Show UML", "tables:Tables"], sql.Commands!.Select(c => $"{c.Id}:{c.Label}"));
        Assert.Equal("\uE8A1", sql.Commands![0].Icon);

        var away = HandlerGallery.Read(Path.Combine(_gallery, "away"))!;
        Assert.Equal((false, false, (string?)null, (string?)null), (away.Database, away.Formats, away.Completion, away.Language));
        Assert.False(HandlerGallery.Read(Path.Combine(_gallery, "markdown"))!.Database);
    }

    [Theory]
    [InlineData("docs/README.md", "viewer", "markdown")]
    [InlineData("NOTES.MD", "viewer", "markdown")]
    [InlineData("spec.pdf", "viewer", "pdf")]
    [InlineData(".env", "viewer", "env")]
    [InlineData("app/.env.local", "viewer", "env")]
    [InlineData(".envrc", "viewer", "env")]
    [InlineData("main.cs", "viewer", null)]
    [InlineData(".env.production", "language", "dotenv")]
    [InlineData("Makefile", "language", "makefile")]
    [InlineData("rules.mk", "language", "makefile")]
    [InlineData(".gitignore", "language", "ignore")]
    [InlineData("README", "language", null)]
    public void A_file_goes_to_its_name_then_prefix_then_extension(string path, string kind, string? slug) =>
        Assert.Equal(slug, HandlerGallery.For(HandlerGallery.List(_gallery), path, kind)?.Slug);

    [Fact]
    public void Start_installs_the_preinstalled_once_with_shared_files_and_a_removed_one_stays_removed()
    {
        var store = new HandlerStore(_installed);
        Assert.Equal(["dotenv", "markdown"], store.Sync(_gallery).Order(StringComparer.Ordinal));
        Assert.True(File.Exists(Path.Combine(_installed, "markdown", "index.html")));
        Assert.True(File.Exists(Path.Combine(_installed, HandlerGallery.Shared, "crew-handler.js")));
        Assert.Equal(["dotenv", "markdown"], store.Installed().Select(h => h.Slug).Order(StringComparer.Ordinal));

        store.Remove("markdown");
        Assert.False(store.IsInstalled("markdown"));
        Assert.Empty(store.Sync(_gallery)); // not put back

        store.Install(HandlerGallery.List(_gallery).Single(h => h.Slug == "pdf"));
        Assert.True(store.IsInstalled("pdf"));
        Assert.Empty(store.Sync(_gallery)); // nothing new in the gallery
    }

    [Fact]
    public void A_retired_viewer_is_uninstalled_at_start()
    {
        var store = new HandlerStore(_installed);
        store.Sync(_gallery);
        Directory.CreateDirectory(Path.Combine(_installed, "react"));
        File.WriteAllText(Path.Combine(_installed, "react", "meta.json"), """{"name":"React preview","type":"viewer","extensions":[".tsx"]}""");
        Assert.Contains("react", store.Sync(_gallery));
        Assert.False(Directory.Exists(Path.Combine(_installed, "react")));
        Assert.DoesNotContain("react", store.Sync(_gallery)); // gone once
    }

    [Fact]
    public void A_newer_gallery_copy_replaces_an_installed_one_and_its_shared_files()
    {
        var store = new HandlerStore(_installed);
        store.Sync(_gallery);
        File.WriteAllText(Path.Combine(_gallery, "markdown", "index.html"), "<html>v2</html>");
        File.WriteAllText(Path.Combine(_gallery, "markdown", "extra.js"), "x");
        File.WriteAllText(Path.Combine(_gallery, HandlerGallery.Shared, "crew-handler.js"), "// v2");
        Assert.Equal(["markdown"], store.Sync(_gallery));
        Assert.Equal("<html>v2</html>", File.ReadAllText(Path.Combine(_installed, "markdown", "index.html")));
        Assert.True(File.Exists(Path.Combine(_installed, "markdown", "extra.js")));
        Assert.Equal("// v2", File.ReadAllText(Path.Combine(_installed, HandlerGallery.Shared, "crew-handler.js")));
    }

    [Theory]
    [InlineData("""{"type":"viewer","mode":"text","editor":"index.html"}""", "index.html")]
    [InlineData("""{"type":"viewer","mode":"text","editor":"editor.html"}""", "editor.html")]
    [InlineData("""{"type":"viewer","mode":"text","editor":"missing.html"}""", null)]
    [InlineData("""{"type":"viewer","mode":"text","editor":"../markdown/index.html"}""", null)]
    [InlineData("""{"type":"viewer","mode":"text","editor":"C:\\x\\editor.html"}""", null)]
    [InlineData("""{"type":"viewer","mode":"text","editor":"editor.js"}""", null)]
    [InlineData("""{"type":"viewer","mode":"text","editor":true}""", null)]
    [InlineData("""{"type":"viewer","mode":"binary","editor":"editor.html"}""", null)]
    [InlineData("""{"type":"viewer","mode":"text"}""", null)]
    public void A_viewer_names_its_editor_page_in_its_own_folder(string meta, string? editor)
    {
        Viewer("csv", meta);
        File.WriteAllText(Path.Combine(_gallery, "csv", "editor.html"), "<html></html>");
        File.WriteAllText(Path.Combine(_gallery, "csv", "editor.js"), "");
        Assert.Equal(editor, HandlerGallery.Read(Path.Combine(_gallery, "csv"))!.Editor);
    }

    [Theory]
    [InlineData("""{"type":"viewer","mode":"binary","writes":"self"}""", "self")]
    [InlineData("""{"type":"viewer","mode":"binary","writes":"sidecar"}""", "sidecar")]
    [InlineData("""{"type":"viewer","mode":"text","writes":"sidecar"}""", "sidecar")]
    [InlineData("""{"type":"viewer","mode":"binary","writes":"anything"}""", null)]
    [InlineData("""{"type":"viewer","mode":"binary","writes":true}""", null)]
    [InlineData("""{"type":"viewer","mode":"binary"}""", null)]
    public void A_viewer_declares_what_it_may_write(string meta, string? writes)
    {
        Viewer("design", meta);
        Assert.Equal(writes, HandlerGallery.Read(Path.Combine(_gallery, "design"))!.Writes);
    }

    [Fact]
    public void A_language_pack_writes_nothing()
    {
        Language("yaml", """{"name":"YAML","type":"language","extensions":[".yaml"],"writes":"self"}""");
        Assert.Null(HandlerGallery.Read(Path.Combine(_gallery, "yaml"))!.Writes);
    }

    [Fact]
    public void A_language_pack_has_no_editor()
    {
        Language("toml", """{"name":"TOML","type":"language","extensions":[".toml"],"editor":"language.json"}""");
        File.WriteAllText(Path.Combine(_gallery, "toml", "editor.html"), "<html></html>");
        Assert.Null(HandlerGallery.Read(Path.Combine(_gallery, "toml"))!.Editor);
        Language("ini", """{"name":"INI","type":"language","extensions":[".ini"],"editor":"editor.html"}""");
        File.WriteAllText(Path.Combine(_gallery, "ini", "editor.html"), "<html></html>");
        Assert.Null(HandlerGallery.Read(Path.Combine(_gallery, "ini"))!.Editor);
    }

    [Fact]
    public void Shipped_handlers_all_read_and_take_some_file()
    {
        var shipped = RepoRoot.Src("Crew.App", "HandlerGallery");
        if (!Directory.Exists(shipped)) return;
        var folders = Directory.GetDirectories(shipped).Where(d => !Path.GetFileName(d).StartsWith('_')).ToList();
        var listed = HandlerGallery.List(shipped);
        Assert.Equal(folders.Count, listed.Count);
        Assert.All(listed, h => Assert.True(h.Extensions.Count + h.Filenames.Count + h.Prefixes.Count > 0, h.Slug + " takes no file"));
        Assert.Equal("index.html", listed.Single(h => h.Slug == "env").Editor); // the .env table's Editor view
        // Only the design viewer writes: FigCraft a FigCraft document's comments inside it, a Figma file's beside it.
        var figcraft = listed.Single(h => h.Slug == "figcraft");
        Assert.Equal("self sidecar", figcraft.Writes);
        Assert.True(ViewerWrites.Allows(figcraft, ViewerWrites.Self) && ViewerWrites.Allows(figcraft, ViewerWrites.Sidecar));
        Assert.All(listed.Where(h => h.Slug != "figcraft"), h => Assert.Null(h.Writes));
        // Every design file opens as a FigCraft design; the Figma viewer is gone (and uninstalled at start).
        Assert.Equal([".figcraft", ".fig", ".figma", ".xfig"], figcraft.Extensions);
        Assert.DoesNotContain(listed, h => h.Slug == "figma");
        Assert.Contains("figma", HandlerStore.Retired);
    }

    [Fact]
    public void Pseudocode_files_get_the_shipped_pack_without_an_install()
    {
        var shipped = RepoRoot.Src("Crew.App", "HandlerGallery");
        if (!Directory.Exists(shipped)) return;
        var pack = HandlerGallery.For(HandlerGallery.List(shipped), "plans/Checkout.PSU", HandlerKinds.Language);
        Assert.Equal("pseudocode", pack?.Slug);
        Assert.True(pack!.Preinstalled, "put in at the next start, for new and existing users");
        Assert.Null(HandlerGallery.For(HandlerGallery.List(shipped), "plans/checkout.psu", HandlerKinds.Viewer));
    }

    [Fact]
    public void An_ending_of_two_parts_wins_over_the_plain_extension()
    {
        FileHandler H(string slug, params string[] exts) => new(slug, slug, "", "", "", HandlerKinds.Viewer, exts, [], []);
        var all = new[] { H("json", ".json"), H("postman", ".postman", ".postman_collection.json") };
        Assert.Equal("postman", HandlerGallery.For(all, "api/Shop.Postman_Collection.json", HandlerKinds.Viewer)?.Slug);
        Assert.Equal("postman", HandlerGallery.For(all, "api/shop.postman", HandlerKinds.Viewer)?.Slug);
        Assert.Equal("json", HandlerGallery.For(all, "api/dev.postman_environment.json", HandlerKinds.Viewer)?.Slug);
        Assert.Equal("json", HandlerGallery.For(all, "package.json", HandlerKinds.Viewer)?.Slug);
        Assert.Equal("json", HandlerGallery.For(all, ".postman_collection.json", HandlerKinds.Viewer)?.Slug); // the ending alone isn't a name
    }
}
