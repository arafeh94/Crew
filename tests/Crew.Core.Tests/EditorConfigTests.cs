using System.Text;
using Crew.Core.Git;
using Xunit;

namespace Crew.Core.Tests;

/// <summary>The code editor's file rules from .editorconfig: which files, which sections, which values win.</summary>
public class EditorConfigTests
{
    private const string Repo = @"C:\work\app";

    private static EditorRules For(string rel, params (string Dir, string Text)[] files) =>
        EditorConfig.For(Repo, rel, path =>
            files.FirstOrDefault(f => Path.Combine(f.Dir, EditorConfig.FileName).Equals(path, StringComparison.OrdinalIgnoreCase)).Text);

    [Fact]
    public void Sections_match_by_name_anywhere_and_the_later_one_wins()
    {
        const string text = "root = true\n\n[*]\nindent_style = space\nindent_size = 4\ninsert_final_newline = true\n\n[*.{js,ts}]\nindent_size = 2\n\n[Makefile]\nindent_style = tab\n";

        var py = For(@"src\deep\a.py", (Repo, text));
        Assert.Equal(new EditorRules(IndentStyle: "space", IndentSize: 4, TabWidth: 4, InsertFinalNewline: true), py);
        Assert.Equal(2, For("web/app.ts", (Repo, text)).IndentSize);
        Assert.Equal("tab", For("tools/Makefile", (Repo, text)).IndentStyle);
    }

    [Fact]
    public void The_nearer_file_wins_and_root_stops_the_walk_up()
    {
        var outer = (@"C:\work", "[*]\ncharset = latin1\nend_of_line = crlf\n");
        var top = (Repo, "root = true\n[*]\nend_of_line = lf\ntrim_trailing_whitespace = true\n");
        var inner = (Path.Combine(Repo, "web"), "[*]\nend_of_line = crlf\nmax_line_length = 100\n");

        var r = For("web/a.js", outer, top, inner);

        Assert.Equal("crlf", r.EndOfLine);
        Assert.Equal(100, r.MaxLineLength);
        Assert.True(r.TrimTrailingWhitespace);
        Assert.Null(r.Charset); // above the root: not read
        Assert.Equal("latin1", For("a.js", outer, (Repo, "[*]\nindent_size = 2\n")).Charset); // no root: read on up
    }

    [Fact]
    public void Paths_with_a_slash_are_from_the_file_s_folder()
    {
        const string text = "[lib/**.py]\nindent_size = 2\n[/docs/*.md]\ntrim_trailing_whitespace = false\n";

        Assert.Equal(2, For("lib/a/b.py", (Repo, text)).IndentSize);
        Assert.Null(For("src/lib/b.py", (Repo, text)).IndentSize);
        Assert.False(For("docs/readme.md", (Repo, text)).TrimTrailingWhitespace);
        Assert.Null(For("docs/sub/readme.md", (Repo, text)).TrimTrailingWhitespace);
    }

    [Fact]
    public void Globs_take_classes_ranges_and_alternatives()
    {
        Assert.True(EditorConfig.Matches("*.{js,py}", "a/b.py"));
        Assert.False(EditorConfig.Matches("*.{js,py}", "a/b.pyc"));
        Assert.True(EditorConfig.Matches("file[0-9].txt", "file7.txt"));
        Assert.False(EditorConfig.Matches("file[!0-9].txt", "file7.txt"));
        Assert.True(EditorConfig.Matches("v{1..3}.cfg", "v2.cfg"));
        Assert.False(EditorConfig.Matches("v{1..3}.cfg", "v4.cfg"));
        Assert.True(EditorConfig.Matches("**/test_*.py", "test_a.py"));
        Assert.True(EditorConfig.Matches("src/**/x.c", "src/a/b/x.c"));
        Assert.False(EditorConfig.Matches("*.c", "a.c/d.h"));
        Assert.True(EditorConfig.Matches("{single}.txt", "{single}.txt"));
    }

    [Fact]
    public void Unset_tab_sizes_and_unknown_values()
    {
        const string text = "[*]\nindent_style = tab\ntab_width = 8\nindent_size = tab\nmax_line_length = off\ncharset = ebcdic\n[*.py]\ntab_width = unset\nindent_style = sideways ; a comment\n";

        var c = For("a.c", (Repo, text));
        Assert.Equal(("tab", 8, 8), (c.IndentStyle, c.IndentSize, c.TabWidth));
        Assert.Null(c.MaxLineLength);
        Assert.Null(c.Charset);
        var py = For("a.py", (Repo, text));
        Assert.Null(py.IndentStyle);
        Assert.Null(py.TabWidth);
        Assert.True(For("a.txt").IsEmpty);
    }

    [Fact]
    public void A_header_with_a_comment_after_it_starts_its_section()
    {
        // The review's: [*.md] # docs wasn't a header, so its properties went to [*.py] and *.md got nothing.
        const string text = "[*.py]\nindent_size = 4\n[*.md] # docs\ntrim_trailing_whitespace = false\nindent_size = 2\n";

        var py = For("a.py", (Repo, text));
        Assert.Equal(4, py.IndentSize);
        Assert.Null(py.TrimTrailingWhitespace);
        var md = For("a.md", (Repo, text));
        Assert.Equal(2, md.IndentSize);
        Assert.False(md.TrimTrailingWhitespace);
        Assert.Equal(8, For("x.c", (Repo, "[*.[ch]] ; C\r\ntab_width = 8\r\n")).TabWidth);
        Assert.Equal(3, For("a.js", (Repo, "[a] # [b]\nindent_size = 1\n[*.js]\nindent_size = 3\n")).IndentSize);
    }

    [Fact]
    public void A_line_that_starts_like_a_header_but_isn_t_one_takes_no_file()
    {
        const string text = "[*]\nindent_size = 4\n[*.md\nindent_size = 2\n[a#b]\nindent_size = 6\n";

        Assert.Equal(4, For("a.md", (Repo, text)).IndentSize); // nothing leaks into [*] above
        Assert.Equal(4, For("a#b", (Repo, text)).IndentSize);
        Assert.Equal(5, For("a.md", (Repo, text + "[*.md]\nindent_size = 5\n")).IndentSize); // the next good header counts
    }

    [Fact]
    public void Charsets_become_the_encodings_a_new_file_is_saved_in()
    {
        Assert.Equal(Encoding.UTF8.GetPreamble(), EditorConfig.EncodingOf("utf-8-bom")!.GetPreamble());
        Assert.Empty(EditorConfig.EncodingOf("utf-8")!.GetPreamble());
        Assert.Equal(new byte[] { 0xFE, 0xFF }, EditorConfig.EncodingOf("utf-16be")!.GetPreamble());
        Assert.Null(EditorConfig.EncodingOf(null));
    }
}
