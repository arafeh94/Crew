using System.Text;
using Crew.Core.Widgets;

namespace Crew.Core.Tests;

public sealed class WidgetFileStoreTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "crew-widget-files-" + Guid.NewGuid().ToString("N"));
    private readonly WidgetStore _widgets;
    private readonly WidgetFileStore _files;

    public WidgetFileStoreTests()
    {
        _widgets = new WidgetStore(_root);
        _files = new WidgetFileStore(_widgets);
    }

    public void Dispose()
    {
        if (Directory.Exists(_root)) Directory.Delete(_root, true);
    }

    [Fact]
    public void Saves_lists_reads_and_removes_a_widgets_files()
    {
        var id = _widgets.Create().Id;
        var saved = _files.Save(id, "attachments/10001/report.pdf", Encoding.UTF8.GetBytes("pdf"));
        _files.Save(id, "notes.txt", Encoding.UTF8.GetBytes("hello"));
        Assert.Equal(new StoredFile("attachments/10001/report.pdf", 3, saved.Modified), saved);
        Assert.Equal(["attachments/10001/report.pdf", "notes.txt"], _files.List(id).Select(f => f.Name));
        Assert.Equal(["attachments/10001/report.pdf"], _files.List(id, "attachments").Select(f => f.Name));
        Assert.Equal("hello", File.ReadAllText(_files.PathOf(id, "notes.txt")));
        Assert.Equal(8, _files.Size(id));

        Assert.True(_files.Remove(id, "attachments/10001/report.pdf"));
        Assert.False(Directory.Exists(Path.Combine(_files.Dir(id), "attachments"))); // empty folders go too
        Assert.False(_files.Remove(id, "attachments/10001/report.pdf"));
        Assert.Null(_files.Get(id, "attachments/10001/report.pdf"));
    }

    [Theory]
    [InlineData("../widget.json")]
    [InlineData("a/../../x.txt")]
    [InlineData("C:/Windows/win.ini")]
    [InlineData("")]
    [InlineData("a/./b")]
    [InlineData("video.mp4.part")]
    public void A_name_cant_leave_the_widgets_folder(string name)
    {
        var id = _widgets.Create().Id;
        Assert.Throws<ArgumentException>(() => _files.PathOf(id, name));
    }

    [Fact]
    public void Each_widget_sees_only_its_own_files_and_they_go_with_it()
    {
        var a = _widgets.Create().Id;
        var b = _widgets.Create().Id;
        _files.Save(a, "x.txt", [1]);
        Assert.Empty(_files.List(b));
        _widgets.Delete(a);
        Assert.Empty(_files.List(a));
    }

    [Fact]
    public async Task A_failed_download_leaves_nothing_and_a_half_written_file_isnt_listed()
    {
        var id = _widgets.Create().Id;
        await Assert.ThrowsAsync<IOException>(() => _files.SaveAsync(id, "big.mp4", async s =>
        {
            await s.WriteAsync(new byte[10]);
            Assert.Empty(_files.List(id)); // still big.mp4.part
            throw new IOException("network");
        }));
        Assert.Empty(Directory.EnumerateFiles(_files.Dir(id), "*", SearchOption.AllDirectories));

        var done = await _files.SaveAsync(id, "big.mp4", s => s.WriteAsync(new byte[10]).AsTask());
        Assert.Equal(10, done.Size);
        Assert.Equal(["big.mp4"], _files.List(id).Select(f => f.Name));
    }

    [Fact]
    public void Files_survive_a_reinstall_of_the_widgets_code()
    {
        var gallery = Path.Combine(_root, "_gallery", "notes");
        Directory.CreateDirectory(gallery);
        File.WriteAllText(Path.Combine(gallery, "index.html"), "v1");
        var id = _widgets.Install(gallery).Id;
        _files.Save(id, "keep.txt", [1, 2]);
        File.WriteAllText(Path.Combine(gallery, "index.html"), "v2");
        _widgets.Reinstall(id, gallery);
        Assert.Equal(["keep.txt"], _files.List(id).Select(f => f.Name));
    }
}
