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
}
