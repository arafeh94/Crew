using Crew.Core.Widgets;

namespace Crew.Core.Tests;

public class DownloadNameTests
{
    [Fact]
    public void Keeps_a_free_name_and_numbers_a_taken_one()
    {
        var taken = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { @"C:\d\part_01.mp4", @"C:\d\part_01 (1).mp4" };
        Assert.Equal(@"C:\d\notes.txt", DownloadName.Free(@"C:\d", "notes.txt", taken.Contains));
        Assert.Equal(@"C:\d\part_01 (2).mp4", DownloadName.Free(@"C:\d", "part_01.mp4", taken.Contains));
    }

    [Fact]
    public void Never_leaves_the_folder_or_uses_bad_characters()
    {
        Assert.Equal(@"C:\d\evil.txt", DownloadName.Free(@"C:\d", @"..\..\evil.txt", _ => false));
        Assert.Equal(@"C:\d\a_b.txt", DownloadName.Free(@"C:\d", "a:b.txt", _ => false));
        Assert.Equal(@"C:\d\download", DownloadName.Free(@"C:\d", "  ", _ => false));
    }

    [Theory]
    [InlineData("CON", "_CON")]
    [InlineData("con.txt", "_con.txt")]
    [InlineData("NUL.tar.gz", "_NUL.tar.gz")]
    [InlineData("aux", "_aux")]
    [InlineData("PRN.log", "_PRN.log")]
    [InlineData("COM1.csv", "_COM1.csv")]
    [InlineData("lpt9", "_lpt9")]
    [InlineData("CON .txt", "_CON .txt")]
    [InlineData("console.txt", "console.txt")]
    [InlineData("COM10.txt", "COM10.txt")]
    [InlineData("my-con.txt", "my-con.txt")]
    public void Prefixes_windows_device_names(string name, string expected) =>
        Assert.Equal(@"C:\d\" + expected, DownloadName.Free(@"C:\d", name, _ => false));

    [Fact]
    public void A_prefixed_device_name_is_still_numbered_when_taken() =>
        Assert.Equal(@"C:\d\_CON (1).txt", DownloadName.Free(@"C:\d", "CON.txt", p => p == @"C:\d\_CON.txt"));
}
