using System.Globalization;
using Crew.Core.Git;

namespace Crew.Core.Tests;

/// <summary>The Files tab's changes to a folder: names, new, rename, move, copy, undo, .gitignore; never outside the repo.</summary>
public class RepoFileOpsTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "crew-ops-" + Guid.NewGuid().ToString("N")[..8]);
    private readonly string _repo;
    private readonly List<string> _removed = [];

    public RepoFileOpsTests()
    {
        _repo = Path.Combine(_root, "repo");
        Directory.CreateDirectory(Path.Combine(_repo, "docs"));
        File.WriteAllText(Path.Combine(_repo, "docs", "a.md"), "a");
        File.WriteAllText(Path.Combine(_repo, "top.txt"), "t");
    }

    public void Dispose()
    {
        try { Directory.Delete(_root, true); }
        catch (IOException) { }
    }

    private string F(string rel) => RepoFileOps.Full(_repo, rel);

    private void Remove(string full)
    {
        _removed.Add(full);
        if (Directory.Exists(full)) Directory.Delete(full, true);
        else File.Delete(full);
    }

    [Theory]
    [InlineData("notes.md", null)]
    [InlineData("src/app/main.cs", null)]
    [InlineData(".env.local", null)]
    [InlineData("", "Type a name.")]
    [InlineData("a//b", "Two slashes in a row.")]
    [InlineData("../out.txt", "No . or .. parts.")]
    [InlineData("a:b", "No < > : \" | ? * or \\ in a name.")]
    [InlineData("con.txt", "Windows keeps the name con.")]
    [InlineData("name.", "A name can't end in a dot or space.")]
    [InlineData("/abs", "Start with a name, not /.")]
    public void Names_are_checked_part_by_part(string typed, string? problem) => Assert.Equal(problem, RepoFileOps.NameProblem(typed));

    [Fact]
    public void Paths_in_the_repo_go_both_ways_and_outside_is_null()
    {
        Assert.Equal("docs/a.md", RepoFileOps.Rel(_repo, F("docs/a.md")));
        Assert.Equal("", RepoFileOps.Rel(_repo, _repo + Path.DirectorySeparatorChar));
        Assert.Null(RepoFileOps.Rel(_repo, Path.Combine(_root, "other.txt")));
        Assert.Null(RepoFileOps.Rel(_repo, _repo + "-sibling"));
        Assert.Equal(("docs", "a.md", "docs/b.md"), (RepoFileOps.Parent("docs/a.md"), RepoFileOps.NameOf("docs/a.md"), RepoFileOps.Join("docs", "b.md")));
        Assert.True(RepoFileOps.Within("docs/x/y.md", "docs"));
        Assert.False(RepoFileOps.Within("docs2/y.md", "docs"));
    }

    [Fact]
    public void A_new_file_makes_its_folders_and_refuses_a_taken_name_or_climbing_out()
    {
        var made = RepoFileOps.NewFile(_repo, "src/app/main.cs");
        Assert.True(File.Exists(F("src/app/main.cs")));
        Assert.Equal(new FileChange(null, F("src/app/main.cs")), made);
        Assert.Throws<IOException>(() => RepoFileOps.NewFile(_repo, "top.txt"));
        Assert.Throws<InvalidOperationException>(() => RepoFileOps.NewFile(_repo, "../escape.txt"));
        RepoFileOps.NewFolder(_repo, "assets/img");
        Assert.True(Directory.Exists(F("assets/img")));
    }

    [Fact]
    public void Rename_in_place_a_change_of_case_too_and_undo_puts_it_back()
    {
        var change = RepoFileOps.Rename(_repo, "docs/a.md", "b.md");
        Assert.True(File.Exists(F("docs/b.md")));
        RepoFileOps.Undo(change, Remove);
        Assert.True(File.Exists(F("docs/a.md")));

        RepoFileOps.Rename(_repo, "docs/a.md", "A.md");
        Assert.Equal(["A.md"], Directory.GetFiles(F("docs")).Select(Path.GetFileName));
        Assert.Throws<IOException>(() => RepoFileOps.Rename(_repo, "top.txt", "docs"));
        Assert.Throws<ArgumentException>(() => RepoFileOps.Rename(_repo, "top.txt", "x/y.txt"));
    }

    [Fact]
    public void Move_into_a_folder_asks_before_replacing_and_never_into_itself()
    {
        Assert.Null(RepoFileOps.Move(_repo, F("docs/a.md"), "docs")); // already there
        var moved = RepoFileOps.Move(_repo, F("top.txt"), "docs")!;
        Assert.True(File.Exists(F("docs/top.txt")));
        Assert.False(File.Exists(F("top.txt")));

        File.WriteAllText(F("top.txt"), "new");
        Assert.Throws<IOException>(() => RepoFileOps.Move(_repo, F("top.txt"), "docs"));
        RepoFileOps.Move(_repo, F("top.txt"), "docs", replace: true, remove: Remove);
        Assert.Equal("new", File.ReadAllText(F("docs/top.txt")));
        Assert.Equal([F("docs/top.txt")], _removed);

        RepoFileOps.NewFolder(_repo, "docs/inner");
        Assert.Throws<InvalidOperationException>(() => RepoFileOps.Move(_repo, F("docs"), "docs/inner"));
        Assert.Equal(F("docs/top.txt"), moved.To);
    }

    [Fact]
    public void A_paste_from_outside_comes_in_and_a_cut_one_goes_back_on_undo()
    {
        var outside = Path.Combine(_root, "outside.txt");
        File.WriteAllText(outside, "o");
        var cut = RepoFileOps.Move(_repo, outside, "docs")!;
        Assert.False(File.Exists(outside));
        RepoFileOps.Undo(cut, Remove);
        Assert.True(File.Exists(outside));
        Assert.False(File.Exists(F("docs/outside.txt")));
    }

    private static readonly DateTime At = new(2026, 12, 21, 14, 32, 5);

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("/")]
    public void A_new_file_with_no_name_is_named_after_the_time(string typed)
    {
        var name = RepoFileOps.NewFileName(typed, At, _ => false);
        Assert.Equal("2026-12-21_14-32-05.txt", name);
        Assert.Null(RepoFileOps.NameProblem(name)); // nothing Windows refuses (no ':')
    }

    [Fact]
    public void A_time_name_taken_gets_2_then_3_before_the_extension()
    {
        var taken = new HashSet<string> { "2026-12-21_14-32-05.txt", "2026-12-21_14-32-05-2.txt" };
        Assert.Equal("2026-12-21_14-32-05-3.txt", RepoFileOps.NewFileName("", At, taken.Contains));
        Assert.Equal("New folder", RepoFileOps.NewFolderName(_ => false));
        Assert.Equal("New folder (3)", RepoFileOps.NewFolderName(new HashSet<string> { "New folder", "New folder (2)" }.Contains));

        // In a folder on disk, as Files asks: the name of a folder counts too.
        File.WriteAllText(F("docs/2026-12-21_14-32-05.txt"), "");
        bool There(string n) => File.Exists(F("docs/" + n)) || Directory.Exists(F("docs/" + n));
        Assert.Equal("2026-12-21_14-32-05-2.txt", RepoFileOps.NewFileName("", At, There));
        Directory.CreateDirectory(F("docs/2026-12-21_14-32-05-2.txt"));
        Assert.Equal("2026-12-21_14-32-05-3.txt", RepoFileOps.NewFileName("", At, There));
        Assert.Equal("2026-12-21_14-32-05.txt", RepoFileOps.NewFileName("", At, n => File.Exists(F(n)))); // another folder: free
    }

    [Theory]
    [InlineData("notes", "notes")] // no extension added: as typed
    [InlineData("  notes.md ", "notes.md")]
    [InlineData("src/app/main.cs", "src/app/main.cs")]
    [InlineData("Makefile", "Makefile")]
    public void A_typed_name_is_kept_as_typed(string typed, string made) =>
        Assert.Equal(made, RepoFileOps.NewFileName(typed, At, _ => true)); // a typed name that's taken is refused when it's made, not renamed

    [Theory]
    [InlineData("th-TH")] // the Buddhist era: 2026 is 2569
    [InlineData("fi-FI")] // times with '.'
    [InlineData("ar-SA")]
    public void The_time_name_is_the_same_in_every_culture(string culture)
    {
        var was = CultureInfo.CurrentCulture;
        CultureInfo.CurrentCulture = new CultureInfo(culture);
        try { Assert.Equal("2026-12-21_14-32-05.txt", RepoFileOps.NewFileName("", At, _ => false)); }
        finally { CultureInfo.CurrentCulture = was; }
    }

    [Fact]
    public void Copy_names_a_taken_name_copy_then_copy_2_and_folders_copy_whole()
    {
        Assert.Equal(F("docs/a copy.md"), RepoFileOps.Copy(_repo, F("docs/a.md"), "docs").To);
        Assert.Equal(F("docs/a copy 2.md"), RepoFileOps.Copy(_repo, F("docs/a.md"), "docs").To);
        Assert.Equal(F("docs/top.txt"), RepoFileOps.Copy(_repo, F("top.txt"), "docs").To); // a free name stays as it is
        var folder = RepoFileOps.Copy(_repo, F("docs"), "");
        Assert.Equal(F("docs copy"), folder.To);
        Assert.True(File.Exists(F("docs copy/a.md")));
        Assert.Throws<InvalidOperationException>(() => RepoFileOps.Copy(_repo, F("docs"), "docs/sub"));
        RepoFileOps.Undo(folder, Remove);
        Assert.False(Directory.Exists(F("docs copy")));
        File.WriteAllText(F("Makefile"), "all:");
        Assert.Equal(("Makefile copy", "free.txt"), (RepoFileOps.FreeName(_repo, "Makefile"), RepoFileOps.FreeName(_repo, "free.txt")));
    }

    [Fact]
    public void Gitignore_gets_anchored_lines_once_and_keeps_its_line_endings()
    {
        File.WriteAllText(F(".gitignore"), "bin/\r\nobj/");
        Assert.Equal(2, RepoFileOps.AddToGitignore(_repo, [("docs/a.md", false), ("build", true)]));
        Assert.Equal(0, RepoFileOps.AddToGitignore(_repo, [("docs/a.md", false)]));
        Assert.Equal("bin/\r\nobj/\r\n/docs/a.md\r\n/build/\r\n", File.ReadAllText(F(".gitignore")));

        File.Delete(F(".gitignore"));
        RepoFileOps.AddToGitignore(_repo, [("notes.txt", false)]);
        Assert.Equal("/notes.txt\n", File.ReadAllText(F(".gitignore")));
    }
}
