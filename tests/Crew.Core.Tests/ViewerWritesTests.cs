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

    [Theory]
    [InlineData("self", "self")]
    [InlineData("sidecar", "sidecar")]
    [InlineData("self sidecar", "self sidecar")]
    [InlineData("sidecar, self", "self sidecar")]
    [InlineData("everything", null)]
    [InlineData(null, null)]
    public void A_viewer_declares_self_sidecar_or_both(string? declared, string? expected)
    {
        Assert.Equal(expected, ViewerWrites.Declared(declared));
        var viewer = new FileHandler("v", "V", "", "", _dir, HandlerKinds.Viewer, [".fig"], [], [], Writes: ViewerWrites.Declared(declared));
        Assert.Equal(expected?.Contains("self") ?? false, ViewerWrites.Allows(viewer, ViewerWrites.Self));
        Assert.Equal(expected?.Contains("sidecar") ?? false, ViewerWrites.Allows(viewer, ViewerWrites.Sidecar));
        Assert.False(ViewerWrites.Allows(viewer, "self sidecar")); // one kind per write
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

    [Fact]
    public void The_fingerprint_is_sha256_in_lower_case_hex()
    {
        Assert.Equal("ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad", ViewerWrites.Fingerprint("abc"u8));
        Assert.Equal(256L * 1024 * 1024, ViewerWrites.MaxBytes); // what base64 in one message carries (viewerbridge.js's MAX_BYTES)
    }

    [Fact]
    public void A_viewer_replaces_its_file_only_while_it_is_the_copy_it_changed()
    {
        var full = Path.Combine(_dir, "plan.figcraft");
        File.WriteAllBytes(full, [1, 2, 3]);
        var read = ViewerWrites.Fingerprint(File.ReadAllBytes(full));
        Assert.Equal(new ViewerWriteResult(true), ViewerWrites.ReplaceOwn(full, [1, 2, 3, 4], read));
        Assert.Equal([1, 2, 3, 4], File.ReadAllBytes(full));

        // FigCraft saved meanwhile: its save stays, the page hears "changed" and writes again on the new copy.
        File.WriteAllBytes(full, [9, 9]);
        var r = ViewerWrites.ReplaceOwn(full, [1, 2, 3, 4, 5], ViewerWrites.Fingerprint(new byte[] { 1, 2, 3, 4 }));
        Assert.False(r.Ok);
        Assert.Equal(ViewerWrites.Changed, r.Code);
        Assert.Equal(ViewerWrites.ChangedText, r.Error);
        Assert.Equal([9, 9], File.ReadAllBytes(full));
        Assert.True(ViewerWrites.ReplaceOwn(full, [7], ViewerWrites.Fingerprint(new byte[] { 9, 9 })).Ok);
        Assert.Single(Directory.GetFiles(_dir));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("BA7816BF8F01CFEA414140DE5DAE2223B00361A396177A9CB410FF61F20015AD")] // the page sends lower case
    [InlineData("ba7816bf")]
    public void Without_a_fingerprint_nothing_is_replaced(string? fingerprint)
    {
        var full = Path.Combine(_dir, "plan.figcraft");
        File.WriteAllBytes(full, "abc"u8.ToArray());
        var r = ViewerWrites.ReplaceOwn(full, [1], fingerprint);
        Assert.False(r.Ok);
        Assert.Equal("abc"u8.ToArray(), File.ReadAllBytes(full));
    }

    [Fact]
    public void A_file_that_went_is_not_made_again()
    {
        var r = ViewerWrites.ReplaceOwn(Path.Combine(_dir, "gone.figcraft"), [1], ViewerWrites.Fingerprint([]));
        Assert.False(r.Ok);
        Assert.Contains("isn't in the folder", r.Error);
        Assert.Empty(Directory.GetFiles(_dir));
    }

    [Fact]
    public void A_failed_write_is_an_error_for_the_page_never_ok_or_an_exception()
    {
        var full = Path.Combine(_dir, "locked.figcraft");
        File.WriteAllBytes(full, [1]);
        File.SetAttributes(full, FileAttributes.ReadOnly);
        try
        {
            var r = ViewerWrites.ReplaceOwn(full, [2], ViewerWrites.Fingerprint(new byte[] { 1 }));
            Assert.False(r.Ok);
            Assert.StartsWith("Couldn't save", r.Error);
            Assert.Equal([1], File.ReadAllBytes(full));
        }
        finally { File.SetAttributes(full, FileAttributes.Normal); }

        // Anything unexpected: only that it failed for the page, only its type in crew.log; never its message.
        var odd = ViewerWrites.Failed(new ArgumentException("secret design text"));
        Assert.Equal(new ViewerWriteResult(false, "Couldn't save.", null, "viewer: a write failed (ArgumentException)"), odd);
        var io = ViewerWrites.Failed(new IOException("The disk is full.\r\nMore detail"));
        Assert.Equal("Couldn't save: The disk is full.", io.Error);
        Assert.DoesNotContain("disk", io.Log);
    }

    [Fact]
    public void The_file_beside_is_written_whole_or_refused()
    {
        var full = Path.Combine(_dir, "plan.fig");
        Assert.True(ViewerWrites.WriteBeside(full, ".comments.json", "{}\n", ViewerWrites.NoFile).Ok);
        Assert.Equal("{}\n", File.ReadAllText(full + ".comments.json"));
        var bad = ViewerWrites.WriteBeside(full, "/../x", "{}", ViewerWrites.NoFile);
        Assert.False(bad.Ok);
        Assert.Equal("Not a file name.", bad.Error);
        var gone = ViewerWrites.WriteBeside(Path.Combine(_dir, "no", "plan.fig"), ".comments.json", "{}", ViewerWrites.NoFile);
        Assert.False(gone.Ok);
        Assert.Null(gone.Code);
        Assert.Single(Directory.GetFiles(_dir));
    }

    [Fact]
    public void The_file_beside_is_written_only_over_the_copy_the_page_read()
    {
        // T14: two comments written at once (two windows, or the file changed by git) each went over the other.
        var full = Path.Combine(_dir, "plan.fig");
        var side = full + ".comments.json";
        Assert.True(ViewerWrites.WriteBeside(full, ".comments.json", "{\"a\":1}", ViewerWrites.NoFile).Ok);

        // The page read no file, but there is one now: not written over.
        var made = ViewerWrites.WriteBeside(full, ".comments.json", "{\"b\":1}", ViewerWrites.NoFile);
        Assert.Equal((false, ViewerWrites.Changed), (made.Ok, made.Code));
        Assert.Equal("{\"a\":1}", File.ReadAllText(side));

        // The page read {"a":1}; someone wrote {"c":1} meanwhile: refused; on the copy it is now, written.
        var read = ViewerWrites.Fingerprint(File.ReadAllBytes(side));
        File.WriteAllText(side, "{\"c\":1}");
        var stale = ViewerWrites.WriteBeside(full, ".comments.json", "{\"a\":1,\"d\":1}", read);
        Assert.Equal((false, ViewerWrites.Changed, ViewerWrites.ChangedText), (stale.Ok, stale.Code, stale.Error));
        Assert.Equal("{\"c\":1}", File.ReadAllText(side));
        Assert.True(ViewerWrites.WriteBeside(full, ".comments.json", "{\"c\":1,\"d\":1}", ViewerWrites.Fingerprint(File.ReadAllBytes(side))).Ok);
        Assert.Equal("{\"c\":1,\"d\":1}", File.ReadAllText(side));

        // The page read a file that's gone since: not made again from its old copy.
        var before = ViewerWrites.Fingerprint(File.ReadAllBytes(side));
        File.Delete(side);
        Assert.Equal(ViewerWrites.Changed, ViewerWrites.WriteBeside(full, ".comments.json", "{}", before).Code);
        Assert.False(File.Exists(side));

        // No fingerprint (an older page): nothing written.
        foreach (var none in new string?[] { null, "", "nothing" })
            Assert.False(ViewerWrites.WriteBeside(full, ".comments.json", "{}", none).Ok);
        Assert.False(File.Exists(side));
        Assert.Empty(Directory.GetFiles(_dir));
    }

    [Fact]
    public void A_file_held_for_its_check_cant_be_written_replaced_or_deleted_but_can_be_read()
    {
        // T14: a FigCraft save between Crew's check and its move was lost. Crew holds the file from the check until its
        // new copy is ready, so such a save waits (or fails, and FigCraft says so) instead of being written over.
        var full = Path.Combine(_dir, "plan.figcraft");
        var other = Path.Combine(_dir, "other.figcraft");
        File.WriteAllBytes(full, [1, 2, 3]);
        File.WriteAllBytes(other, [9]);
        using (var held = ViewerWrites.Hold(full, out var fingerprint))
        {
            Assert.NotNull(held);
            Assert.Equal(ViewerWrites.Fingerprint(new byte[] { 1, 2, 3 }), fingerprint);
            Assert.ThrowsAny<IOException>(() => File.WriteAllBytes(full, [4]));
            Assert.ThrowsAny<Exception>(() => File.Move(other, full, overwrite: true)); // an app's own atomic save
            Assert.ThrowsAny<IOException>(() => File.Delete(full));
            Assert.Equal([1, 2, 3], File.ReadAllBytes(full));
        }
        File.WriteAllBytes(full, [4]); // let go: anyone may save again
        Assert.Null(ViewerWrites.Hold(Path.Combine(_dir, "none.figcraft"), out var missing));
        Assert.Equal(ViewerWrites.NoFile, missing);
    }
}
