using Crew.Core.Widgets;
using Xunit;

namespace Crew.Core.Tests;

public class FolderServeTests
{
    [Theory]
    [InlineData("bytes=0-", 10_000_000, 0, FolderServe.Chunk - 1)]
    [InlineData("bytes=100-199", 1000, 100, 199)]
    [InlineData("bytes=900-5000", 1000, 900, 999)]
    [InlineData("bytes=-100", 1000, 900, 999)]
    [InlineData("bytes=0-0", 1000, 0, 0)]
    public void Range_is_parsed_and_capped(string header, long length, long start, long end)
    {
        var r = FolderServe.Range(header, length, out var bad);
        Assert.False(bad);
        Assert.Equal((start, end), r);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("items=0-10")]
    [InlineData("bytes=abc")]
    public void No_usable_range_means_the_whole_file(string? header)
    {
        Assert.Null(FolderServe.Range(header, 1000, out var bad));
        Assert.False(bad);
    }

    [Fact]
    public void A_range_past_the_end_is_unsatisfiable()
    {
        Assert.Null(FolderServe.Range("bytes=2000-", 1000, out var bad));
        Assert.True(bad);
    }

    [Fact]
    public void Resolve_stays_inside_the_folder()
    {
        var root = Directory.CreateTempSubdirectory("crew-serve").FullName;
        try
        {
            Directory.CreateDirectory(Path.Combine(root, "sub dir"));
            File.WriteAllText(Path.Combine(root, "sub dir", "a b.mp3"), "x");
            File.WriteAllText(Path.Combine(Path.GetDirectoryName(root)!, "outside.txt"), "x");
            Assert.Equal(Path.Combine(root, "sub dir", "a b.mp3"), FolderServe.Resolve(root, "/sub%20dir/a%20b.mp3"));
            Assert.Null(FolderServe.Resolve(root, "/..%2Foutside.txt"));
            Assert.Null(FolderServe.Resolve(root, "/../outside.txt"));
            Assert.Null(FolderServe.Resolve(root, "/missing.mp3"));
            Assert.Null(FolderServe.Resolve(root, "/"));
        }
        finally { Directory.Delete(root, true); File.Delete(Path.Combine(Path.GetDirectoryName(root)!, "outside.txt")); }
    }

    [Fact]
    public void Audio_types()
    {
        Assert.Equal("audio/mpeg", FolderServe.ContentType("x/Kahf.MP3"));
        Assert.Equal("audio/flac", FolderServe.ContentType("a.flac"));
        Assert.Equal("application/octet-stream", FolderServe.ContentType("a.xyz"));
    }
}
