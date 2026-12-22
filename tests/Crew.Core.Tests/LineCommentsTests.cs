using Crew.Core.Git;

namespace Crew.Core.Tests;

public class LineCommentsTests
{
    private static LineComment On(string path, int start, int end, string code, string text, bool old = false, string commit = "a91c2e4") =>
        new(commit + "ffff", commit, path, old, start, end, code, text);

    [Fact]
    public void One_comment_reads_as_a_request_with_its_code()
    {
        var prompt = LineComments.Prompt([On("src/FileRouter.cs", 43, 43, "=> $\"files-{school.Id}\";", " Name it after the slug ")]);
        Assert.Equal("A comment on the code (commit a91c2e4):\n\nsrc/FileRouter.cs line 43:\n```\n=> $\"files-{school.Id}\";\n```\nName it after the slug", prompt);
    }

    [Fact]
    public void Several_are_numbered_and_say_their_side_and_commit()
    {
        var prompt = LineComments.Prompt([
            On("a.cs", 12, 19, "x", "One"),
            On("b.cs", 3, 3, "y", "Two", old: true, commit: "6f13b17"),
        ]);
        Assert.StartsWith("2 comments on the code:\n\n1. a.cs lines 12\u201319 in a91c2e4:\n", prompt);
        Assert.Contains("2. b.cs line 3 (as it was before the commit) in 6f13b17:\n```\ny\n```\nTwo", prompt);
        Assert.Equal("", LineComments.Prompt([]));
    }

    [Fact]
    public void Quoted_lines_are_cut_and_fences_kept_apart()
    {
        var text = string.Join("\r\n", Enumerable.Range(1, 100).Select(i => "line " + i));
        Assert.Equal("line 2\nline 3", LineComments.Lines(text, 2, 3));
        Assert.Equal(LineComments.MostLines, LineComments.Lines(text, 1, 100).Split('\n').Length);
        Assert.Equal("line 100", LineComments.Lines(text, 100, 120));
        Assert.Contains("```\n`\u200B``\n```", LineComments.Prompt([On("r.md", 1, 1, "```", "Fix")])); // the code's fence can't close ours
        Assert.Equal("FileRouter.cs:12\u201319", On("src/FileRouter.cs", 12, 19, "", "").Where);
    }
}
