using Crew.Core.Text;

namespace Crew.Core.Tests;

/// <summary>Renaming in place: what's picked when the box opens, and when a typed name renames.</summary>
public class InPlaceNameTests
{
    [Theory]
    [InlineData("main.py", true, 4)]
    [InlineData("archive.tar.gz", true, 11)]
    [InlineData(".env", true, 4)]
    [InlineData(".env.local", true, 4)]
    [InlineData("Makefile", true, 8)]
    [InlineData("src.old", false, 7)]
    [InlineData("My saved filter", false, 15)]
    public void The_name_before_its_extension_is_picked_the_whole_name_for_folders_and_dotfiles(string name, bool keepExtension, int length) =>
        Assert.Equal((0, length), InPlaceName.Pick(name, keepExtension));

    [Theory]
    [InlineData("hi.py", "hello.py", "hello.py")]
    [InlineData("hi.py", "  hello.py  ", "hello.py")]
    [InlineData("readme.md", "README.md", "README.md")]
    [InlineData("hi.py", "hi.py", null)]
    [InlineData("hi.py", " hi.py ", null)]
    [InlineData("hi.py", "", null)]
    [InlineData("hi.py", "   ", null)]
    public void Empty_or_the_same_name_leaves_it_and_a_change_of_case_renames(string was, string typed, string? to) =>
        Assert.Equal(to, InPlaceName.Typed(was, typed));
}
