using Crew.Core.Git;

namespace Crew.Core.Tests;

public class FileTreeTests
{
    private static string Show(FileTree<string> t) => string.Join("\n", t.Rows().Select(r => new string(' ', r.Depth) + r switch
    {
        FileTree<string>.FolderRow d => d.Name + (d.Node.Closed ? " +" : "/"),
        FileTree<string>.FileRow f => f.Name,
        _ => "?",
    }));

    [Fact]
    public void Folders_come_first_and_a_chain_of_them_is_one_line()
    {
        var tree = new FileTree<string>(["app/main.py", "app/modules/federation/service.py", "README.md", "app/db/models.py", "app/modules/federation/Models.py"], f => f);
        Assert.Equal("app/\n db/\n  models.py\n modules/federation/\n  Models.py\n  service.py\n main.py\nREADME.md", Show(tree));
        Assert.Equal(["app/db/models.py", "app/modules/federation/Models.py", "app/modules/federation/service.py", "app/main.py", "README.md"], tree.Files());
    }

    [Fact]
    public void A_folded_folder_hides_its_insides_but_not_from_next_file()
    {
        var tree = new FileTree<string>(["a/b/one.cs", "a/b/c/two.cs", "three.cs"], f => f);
        tree.Rows().OfType<FileTree<string>.FolderRow>().First().Node.Closed = true;
        Assert.Equal("a/b +\nthree.cs", Show(tree));
        Assert.Equal(["a/b/c/two.cs", "a/b/one.cs", "three.cs"], tree.Files());
    }

    [Fact]
    public void Files_without_folders_are_a_plain_list() =>
        Assert.Equal("a.cs\nb.cs", Show(new FileTree<string>(["b.cs", "a.cs"], f => f)));
    [Fact]
    public void What_a_folded_folder_holds_is_its_lines_once_opened_one_level()
    {
        var tree = new FileTree<string>(["app/main.py", "app/db/models.py", "app/modules/federation/service.py", "README.md"], f => f);
        tree.Fold(_ => true);
        var app = (FileTree<string>.FolderRow)tree.Rows()[0];

        var inside = tree.Inside(app);

        app.Node.Closed = false;
        var opened = tree.Rows().Skip(1).Take(inside.Count).ToList();
        Assert.Equal(opened, inside); // the same lines, depth and names: the rows built ahead are the ones shown
        Assert.Equal(["db", "modules/federation", "main.py"], inside.Select(r => r is FileTree<string>.FolderRow d ? d.Name : ((FileTree<string>.FileRow)r).Name));
    }
}
