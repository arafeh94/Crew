using System.Text;
using Crew.Core.Git;

namespace Crew.Core.Tests;

/// <summary>The Git tab's Files: the folder's files with their git status, a file's text to show, folders that stay open.</summary>
public class RepoFilesTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "crew-files-" + Guid.NewGuid().ToString("N")[..8]);
    private readonly ProcessGitRunner _git = new();

    public RepoFilesTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        try
        {
            foreach (var f in Directory.EnumerateFiles(_root, "*", SearchOption.AllDirectories)) File.SetAttributes(f, FileAttributes.Normal);
            Directory.Delete(_root, true);
        }
        catch (IOException) { }
    }

    [Fact]
    public void Each_file_once_with_its_letter_and_a_rename_by_its_new_path()
    {
        var listed = "README.md\0src/app.cs\0src/app.cs\0src/new.cs\0notes.txt\0src/gone.cs\0src/moved.cs\0clash.cs\0";
        var status = " M src/app.cs\0?? notes.txt\0A  src/new.cs\0 D src/gone.cs\0R  src/moved.cs\0src/old.cs\0UU clash.cs\0";
        Assert.Equal(
        [
            new("README.md", ""), new("src/app.cs", "M"), new("src/new.cs", "A"), new("notes.txt", "A"),
            new("src/gone.cs", "D"), new("src/moved.cs", "R"), new("clash.cs", "C"),
        ], RepoFiles.Parse(listed, status));
    }

    [Theory]
    [InlineData("AM", "A")] // new, then edited: still new
    [InlineData("RM", "R")]
    [InlineData("MM", "M")]
    [InlineData("AD", "D")] // added, then deleted from the folder
    [InlineData(" T", "M")]
    [InlineData("AA", "C")]
    public void A_letter_says_what_the_folder_has_now(string xy, string letter) =>
        Assert.Equal(letter, RepoFiles.Parse("f.cs\0", xy + " f.cs\0").Single().Status);

    [Fact]
    public void Text_shows_and_a_binary_big_or_missing_file_gets_a_note()
    {
        var text = Path.Combine(_root, "a.cs");
        File.WriteAllText(text, "class A { } // é\n", new UTF8Encoding(true)); // with a BOM: it isn't part of the text
        Assert.Equal(("class A { } // é\n", null), RepoFiles.ReadForView(text));

        var binary = Path.Combine(_root, "logo.png");
        File.WriteAllBytes(binary, [0x89, 0x50, 0x4E, 0x47, 0x00, 0x01]);
        Assert.Equal((null, "A binary file: not shown here."), RepoFiles.ReadForView(binary));

        var big = Path.Combine(_root, "big.log");
        File.WriteAllText(big, new string('x', (int)RepoFiles.MaxShown + 1));
        var (none, note) = RepoFiles.ReadForView(big);
        Assert.Null(none);
        Assert.StartsWith("Too big to show here (2 MB)", note);

        Assert.Null(RepoFiles.ReadForView(Path.Combine(_root, "gone.cs")).Text);
    }

    [Fact]
    public void Folders_fold_by_path_so_the_ones_opened_stay_open()
    {
        var tree = new FileTree<string>(["app/modules/a.cs", "app/main.cs", "docs/x.md", "top.cs"], f => f);
        var open = new HashSet<string> { "app" };
        tree.Fold(path => !open.Contains(path));
        var rows = tree.Rows().Select(r => r switch
        {
            FileTree<string>.FolderRow d => d.Node.Path + (d.Node.Closed ? " +" : "/"),
            FileTree<string>.FileRow f => f.File,
            _ => "?",
        });
        Assert.Equal(["app/", "app/modules +", "app/main.cs", "docs +", "top.cs"], rows);
    }

    [Fact]
    public async Task The_folder_as_git_sees_it_tracked_new_and_changed_but_not_ignored()
    {
        Task<string> Git(params string[] args) => _git.RunAsync(_root, args, CancellationToken.None);
        await Git("init", "-q", "-b", "main");
        await File.WriteAllTextAsync(Path.Combine(_root, ".gitignore"), "bin/\n");
        Directory.CreateDirectory(Path.Combine(_root, "src"));
        await File.WriteAllTextAsync(Path.Combine(_root, "src", "app.cs"), "one\n");
        await File.WriteAllTextAsync(Path.Combine(_root, "src", "old.cs"), "old\n");
        await Git("add", ".");
        await Git("-c", "user.name=Sam", "-c", "user.email=s@e.com", "commit", "-q", "-m", "initial");
        await File.WriteAllTextAsync(Path.Combine(_root, "src", "app.cs"), "two\n");
        await Git("mv", "src/old.cs", "src/renamed.cs");
        Directory.CreateDirectory(Path.Combine(_root, "bin"));
        await File.WriteAllTextAsync(Path.Combine(_root, "bin", "out.dll"), "x");
        Directory.CreateDirectory(Path.Combine(_root, "docs", "new"));
        await File.WriteAllTextAsync(Path.Combine(_root, "docs", "new", "plan.md"), "plan\n");

        var files = await new GitWorkbench(_git).FilesOnDiskAsync(_root, CancellationToken.None);

        Assert.Equal(
        [
            new(".gitignore", ""), new("docs/new/plan.md", "A"), new("src/app.cs", "M"), new("src/renamed.cs", "R"),
        ], files.OrderBy(f => f.Path, StringComparer.Ordinal));
    }
}
