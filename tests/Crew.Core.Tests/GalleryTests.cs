using Crew.Core.Widgets;

namespace Crew.Core.Tests;

public sealed class GalleryTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "crew-gallery-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_root)) Directory.Delete(_root, true);
    }

    private void File_(string relative, string text = "x")
    {
        var path = Path.Combine(_root, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
    }

    [Fact]
    public void Gallery_lists_folders_with_an_index_and_reads_meta()
    {
        File_("music/index.html");
        File_("music/meta.json", """{"name":"Music","icon":"","description":"Play your folders"}""");
        File_("clock/index.html");
        File_("notes/readme.txt");

        var items = Gallery.List(_root);
        Assert.Equal(["clock", "Music"], items.Select(i => i.Name));
        var music = items.Single(i => i.Slug == "music");
        Assert.Equal("", music.Icon);
        Assert.Equal("Play your folders", music.Description);
        Assert.Equal(Path.Combine(_root, "music"), music.Dir);
        Assert.Equal(WidgetStore.DefaultIcon, items.Single(i => i.Slug == "clock").Icon);
    }

    [Fact]
    public void Gallery_reads_a_theme_colour_for_the_card_and_ignores_anything_else()
    {
        File_("chat/index.html");
        File_("chat/meta.json", """{"name":"Chat","color":" Info "}""");
        File_("odd/index.html");
        File_("odd/meta.json", """{"name":"Odd","color":"#ff0000"}""");
        File_("plain/index.html");
        File_("plain/meta.json", """{"name":"Plain"}""");
        File_("bad/index.html");
        File_("bad/meta.json", "{ not json");

        var items = Gallery.List(_root).ToDictionary(i => i.Slug, i => i.Color);
        Assert.Equal("info", items["chat"]);
        Assert.Null(items["odd"]);
        Assert.Null(items["plain"]);
        Assert.Null(items["bad"]);
    }

    [Fact]
    public void Gallery_reads_the_widget_type_as_one_lower_case_word()
    {
        File_("hop/index.html");
        File_("hop/meta.json", """{"name":"Hop","type":" Game "}""");
        File_("odd/index.html");
        File_("odd/meta.json", """{"name":"Odd","type":"two words"}""");
        File_("num/index.html");
        File_("num/meta.json", """{"name":"Num","type":3}""");
        File_("plain/index.html");
        File_("plain/meta.json", """{"name":"Plain"}""");

        var items = Gallery.List(_root).ToDictionary(i => i.Slug, i => i.Type);
        Assert.Equal("game", items["hop"]);
        Assert.Null(items["odd"]);
        Assert.Null(items["num"]);
        Assert.Null(items["plain"]);
    }

    [Fact]
    public void Featured_widgets_take_their_place_from_featured_json()
    {
        File_("chat/index.html");
        File_("hop/index.html");
        File_("notes/index.html");
        File_("featured.json", """["hop", "gone", "chat", "hop", 3]""");

        var items = Gallery.List(_root).ToDictionary(i => i.Slug, i => i.Featured);
        Assert.Equal(0, items["hop"]);
        Assert.Equal(2, items["chat"]); // "gone" has no folder but keeps its place
        Assert.Null(items["notes"]);
        Assert.Equal(3, items.Count); // featured.json is not a widget
    }

    [Fact]
    public void No_or_a_broken_featured_json_features_nothing()
    {
        File_("chat/index.html");
        Assert.Null(Gallery.List(_root).Single().Featured);
        File_("featured.json", "{ not json");
        Assert.Null(Gallery.List(_root).Single().Featured);
        File_("featured.json", """{"chat": true}""");
        Assert.Null(Gallery.List(_root).Single().Featured);
    }

    [Fact]
    public void Uses_names_what_a_widget_calls_in_its_scripts()
    {
        File_("board/index.html", """<script>crew.ready(); crew.on('x', f)</script>""");
        File_("board/app.js", "await crew.ask(p); const r = await crew.jira ('GET', u); crew.notify(t, s);");
        File_("board/lib/more.js", "crew.clock('in'); crew.pickFolder();");
        File_("board/notes.txt", "crew.reportBug({})"); // not a script
        File_("plain/index.html", "<p>no crew here: crew.jiraless</p>");

        Assert.Equal(["jira", "ai", "teams", "files", "notify"], Gallery.Uses(Path.Combine(_root, "board")));
        Assert.Empty(Gallery.Uses(Path.Combine(_root, "plain")));
        Assert.Empty(Gallery.Uses(Path.Combine(_root, "nope")));
    }

    [Fact]
    public void Shipped_featured_widgets_all_exist()
    {
        var gallery = RepoRoot.Src("Crew.App", "WidgetGallery");
        var items = Gallery.List(gallery);
        Assert.NotEmpty(items);
        var featured = System.Text.Json.JsonSerializer.Deserialize<string[]>(File.ReadAllText(Path.Combine(gallery, Gallery.FeaturedFile)))!;
        Assert.All(featured, slug => Assert.Contains(items, i => i.Slug == slug));
    }

    [Fact]
    public void Gallery_of_a_missing_folder_is_empty() => Assert.Empty(Gallery.List(Path.Combine(_root, "nope")));

    [Fact]
    public void WidgetFiles_lists_nested_files_with_their_group_and_filters_by_extension()
    {
        File_("Lo-fi/01 Rain.mp3");
        File_("Lo-fi/cover.jpg");
        File_("Lo-fi/Deep/02 Night.FLAC");
        File_("loose.ogg", "1234");

        var all = WidgetFiles.List(_root, null);
        Assert.Equal(["Lo-fi/01 Rain.mp3", "Lo-fi/cover.jpg", "Lo-fi/Deep/02 Night.FLAC", "loose.ogg"], all.Select(f => f.Path));

        var music = WidgetFiles.List(_root, ["mp3", "flac", "ogg"]);
        Assert.Equal(["Lo-fi/01 Rain.mp3", "Lo-fi/Deep/02 Night.FLAC", "loose.ogg"], music.Select(f => f.Path));
        Assert.Equal(["Lo-fi", "Lo-fi", ""], music.Select(f => f.Folder));
        Assert.Equal("02 Night.FLAC", music[1].Name);
        Assert.Equal(4, music[2].Size);
    }

    [Fact]
    public void WidgetFiles_of_a_missing_folder_is_empty() => Assert.Empty(WidgetFiles.List(Path.Combine(_root, "gone"), null));

    [Fact]
    public void A_widgets_icon_colour_is_its_own_else_one_picked_from_its_id_the_same_every_time()
    {
        Assert.Equal("review", WidgetColors.Of("w1", "review"));
        var picked = WidgetColors.Of("w1", null);
        Assert.Contains(picked, new[] { "accent", "success", "warning", "critical", "info", "review" });
        Assert.Equal(picked, WidgetColors.Of("w1", "purple")); // not a theme colour: picked as if none
        Assert.Equal(picked, WidgetColors.Of("w1", null));
        // Different ids spread over the colours.
        Assert.True(Enumerable.Range(0, 40).Select(i => WidgetColors.Of("widget-" + i, null)).Distinct().Count() >= 4);
    }

    [Fact]
    public void An_installed_widget_keeps_its_gallery_colour()
    {
        File_("salaty/index.html");
        File_("salaty/meta.json", """{"name":"Salaty","icon":"","color":"success"}""");
        var store = new WidgetStore(Path.Combine(_root, "store"));
        var id = store.Install(Path.Combine(_root, "salaty")).Id;
        Assert.Equal("success", store.Get(id).Color);
        File.WriteAllText(Path.Combine(_root, "salaty", "meta.json"), """{"name":"Salaty","icon":"","color":"info"}""");
        Assert.Equal("info", store.Reinstall(id, Path.Combine(_root, "salaty")).Color);
    }
}
