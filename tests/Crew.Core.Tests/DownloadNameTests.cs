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
}
