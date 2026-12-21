using Crew.Core.Handlers;

namespace Crew.Core.Tests;

public sealed class ViewerWritesTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "crew-viewer-writes-" + Guid.NewGuid().ToString("N"));

    public ViewerWritesTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); }
        catch (IOException) { }
    }

    [Theory]
    [InlineData(".comments.json", true)]
    [InlineData(".notes", true)]
    [InlineData(".crew_comments-v1.json", true)]
    [InlineData("comments.json", false)] // no dot: it would change the file's own name
    [InlineData(".", false)]
    [InlineData("..", false)]
    [InlineData("./x", false)]
    [InlineData(".a/../b", false)]
    [InlineData(".a\\b", false)]
    [InlineData(".a..b", false)]
    [InlineData(".Comments.json", false)]
    [InlineData(".a:b", false)]
    [InlineData(".json ", false)]
    [InlineData(".aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa", false)] // 41 characters
    [InlineData(null, false)]
    public void A_sidecar_suffix_is_dots_and_plain_words(string? suffix, bool ok)
    {
        Assert.Equal(ok, ViewerWrites.IsSidecarSuffix(suffix));
        var full = Path.Combine(_dir, "plan.fig");
        Assert.Equal(ok ? full + suffix : null, ViewerWrites.SidecarOf(full, suffix));
    }

    [Fact]
    public void A_sidecar_stays_beside_its_file()
    {
        var full = Path.Combine(_dir, "designs", "plan.fig");
        var side = ViewerWrites.SidecarOf(full, ".comments.json")!;
        Assert.Equal(Path.GetDirectoryName(full), Path.GetDirectoryName(side));
        Assert.Equal("plan.fig.comments.json", Path.GetFileName(side));
    }

    [Theory]
    [InlineData("Button@2x.png", "Button@2x.png")]
    [InlineData("Card / Hover.svg", "Hover.svg")]
    [InlineData("..\\..\\evil.png", "evil.png")]
    [InlineData("a:b*c?.png", "a-b-c-.png")]
    [InlineData("name. ", "name")]
    [InlineData("", "export")]
    [InlineData("...", "export")]
    [InlineData(null, "export")]
    public void An_export_name_is_a_plain_file_name(string? name, string expected) => Assert.Equal(expected, ViewerWrites.SafeName(name));

    [Fact]
    public void Writes_whole_and_leaves_nothing_beside_it()
    {
        var full = Path.Combine(_dir, "small.figcraft");
        File.WriteAllBytes(full, [1, 2, 3]);
        ViewerWrites.WriteAtomic(full, [9, 8, 7, 6]);
        Assert.Equal(new byte[] { 9, 8, 7, 6 }, File.ReadAllBytes(full));
        Assert.Equal(["small.figcraft"], Directory.GetFiles(_dir).Select(Path.GetFileName));

        var side = ViewerWrites.SidecarOf(Path.Combine(_dir, "plan.fig"), ".comments.json")!;
        ViewerWrites.WriteAtomic(side, "{\"a\":\"é\"}\n");
        Assert.Equal("{\"a\":\"é\"}\n", File.ReadAllText(side));
        Assert.NotEqual(0xEF, File.ReadAllBytes(side)[0]); // no BOM
    }

    [Fact]
    public void A_folder_that_isnt_there_is_refused()
    {
        Assert.Throws<DirectoryNotFoundException>(() => ViewerWrites.WriteAtomic(Path.Combine(_dir, "gone", "x.fig"), [1]));
        Assert.Empty(Directory.GetFiles(_dir));
    }

    [Fact]
    public void Too_big_is_refused_with_why()
    {
        Assert.Null(ViewerWrites.Refuse(10));
        Assert.Null(ViewerWrites.Refuse(ViewerWrites.MaxBytes));
        Assert.NotNull(ViewerWrites.Refuse(ViewerWrites.MaxBytes + 1));
    }

    [Fact]
    public void A_timing_line_is_one_short_line()
    {
        Assert.Equal("design open a.fig: 12 ms", ViewerWrites.Line("design open a.fig:\n 12 ms "));
        Assert.Equal(300, ViewerWrites.Line(new string('x', 400)).Length);
        Assert.Equal("", ViewerWrites.Line(null));
    }

    private static FileHandler Handler(string? writes, string kind = HandlerKinds.Viewer) =>
        new("x", "X", "", "", "", kind, [".x"], [], [], Binary: true, Writes: writes);

    [Theory]
    [InlineData("self", "self")]
    [InlineData("sidecar", "sidecar")]
    [InlineData(null, null)]
    [InlineData("", null)]
    [InlineData("Self", null)] // only the exact words
    [InlineData("both", null)]
    [InlineData("self,sidecar", null)]
    [InlineData("export", null)]
    public void A_meta_declares_self_or_sidecar_or_nothing(string? declared, string? kind) =>
        Assert.Equal(kind, ViewerWrites.KindOf(declared));

    [Theory]
    [InlineData("self", "self", true)]
    [InlineData("self", "sidecar", false)] // FigCraft can't write files beside its own
    [InlineData("sidecar", "sidecar", true)]
    [InlineData("sidecar", "self", false)] // a .fig viewer can't replace the .fig
    [InlineData(null, "self", false)]
    [InlineData(null, "sidecar", false)]
    [InlineData("other", "self", false)]
    [InlineData("self", "other", false)]
    [InlineData("self", "Self", false)]
    public void A_viewer_writes_only_the_kind_its_meta_declares(string? writes, string kind, bool allowed)
    {
        Assert.Equal(allowed, ViewerWrites.Allows(Handler(writes), kind));
        Assert.Equal(ViewerWrites.KindOf(writes) is not null, ViewerWrites.CanWrite(Handler(writes)));
    }

    [Fact]
    public void No_viewer_or_a_language_pack_writes_nothing()
    {
        Assert.False(ViewerWrites.Allows(null, ViewerWrites.Self));
        Assert.False(ViewerWrites.CanWrite(null));
        Assert.False(ViewerWrites.Allows(Handler("self", HandlerKinds.Language), ViewerWrites.Self));
        Assert.False(ViewerWrites.CanWrite(Handler("sidecar", HandlerKinds.Language)));
    }

    [Fact]
    public void A_refusal_says_why_and_logs_who_and_where_but_not_what()
    {
        Assert.Contains("change the file", ViewerWrites.Refused(ViewerWrites.Self));
        Assert.Contains("beside", ViewerWrites.Refused(ViewerWrites.Sidecar));
        var line = ViewerWrites.RefusedLine("figma", ViewerWrites.Self, "designs/plan.fig");
        Assert.Equal("viewer: figma may not replace designs/plan.fig, refused: its meta.json doesn't declare \"writes\": \"self\"", line);
        line = ViewerWrites.RefusedLine("figcraft", ViewerWrites.Sidecar, "a\nb.figcraft");
        Assert.DoesNotContain("\n", line);
        Assert.Contains("write beside", line);
        Assert.Contains("viewer: ? may not", ViewerWrites.RefusedLine(null, "other", "x"));
    }
}
