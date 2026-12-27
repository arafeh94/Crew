using System.Text;
using System.Text.Json.Nodes;
using Crew.Core.Git;
using Crew.Core.Phone;
using Crew.Core.Widgets;

namespace Crew.Core.Tests;

public sealed class PhoneFileTests : IDisposable
{
    private const string Web = @"C:\work\shop_web", Tools = @"C:\work\shop_tools";
    private static readonly DateTimeOffset T0 = new(2026, 12, 27, 9, 0, 0, TimeSpan.Zero);
    private readonly string _dir = Directory.CreateTempSubdirectory("crew-phone-files").FullName;
    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private static PhoneFileIndex Index(params string[] files) => new([(Web, "shop_web", files)]);

    [Theory]
    [InlineData("see `src/price.js:12`.", "src/price.js:12", "src/price.js", 12)]
    [InlineData("see `src/price.js:12-20`.", "src/price.js:12-20", "src/price.js", 12)]
    [InlineData("[the price](src/price.js#L7)", "src/price.js#L7", "src/price.js", 7)]
    [InlineData("I changed src/price.js:4, and that's it", "src/price.js:4", "src/price.js", 4)]
    [InlineData("It's in src/price.js.", "src/price.js", "src/price.js", null)]
    [InlineData("**src\\price.js**", "src\\price.js", "src/price.js", null)]
    [InlineData("`my notes/a plan.md`", "my notes/a plan.md", "my notes/a plan.md", null)]
    [InlineData("`Dockerfile`", "Dockerfile", "Dockerfile", null)]
    public void A_file_is_read_as_it_is_written(string text, string said, string path, int? line) => Assert.Contains(new PhoneMention(said, path, line), PhoneFileList.Mentions(text));

    [Theory]
    [InlineData("https://example.com/src/price.js"), InlineData("[x](https://example.com/a.js)"), InlineData("`../other/a.js`"), InlineData("mail me@example.com")]
    public void An_address_isnt_a_file(string text) => Assert.DoesNotContain(PhoneFileList.Mentions(text), m => Index("src/price.js", "other/a.js", "a.js", "example.com").Find(m.Path) is not null);

    [Fact]
    public void A_name_that_fits_two_files_is_none_of_them_unless_its_folder_says()
    {
        var index = Index("README.md", "docs/README.md", "src/price.js", "a/util.js", "b/util.js");
        Assert.Null(index.Find("README.md"));
        Assert.Null(index.Find("util.js"));
        Assert.Equal((Web, "docs/README.md"), index.Find("docs/README.md"));
        Assert.Equal((Web, "src/price.js"), index.Find("price.js"));
        Assert.Equal((Web, "src/price.js"), index.Find(@"C:\work\shop_web\src\price.js"));
        Assert.Null(index.Find(@"C:\work\other\src\price.js"));
        Assert.Null(index.Find("lib/price.js"));
    }

    [Fact]
    public void A_linked_projects_file_is_found_with_its_repository()
    {
        var index = new PhoneFileIndex([(Web, "shop_web", ["src/app.js"]), (Tools, "shop_tools", ["src/app.js", "run.py"])]);
        Assert.Null(index.Find("src/app.js"));
        Assert.Equal((Tools, "src/app.js"), index.Find("shop_tools/src/app.js"));
        Assert.Equal((Tools, "run.py"), index.Find("run.py"));
    }

    [Fact]
    public void A_file_git_doesnt_list_counts_by_its_path_only()
    {
        var index = new PhoneFileIndex([(Web, "shop_web", ["src/a.js"])], (_, f) => f == "out/shot.png");
        Assert.Equal((Web, "out/shot.png"), index.Find("out/shot.png"));
        Assert.Null(index.Find("shot.png"));
    }

    private static PhoneFileSource Source(PhoneFileIndex index, Func<string, IReadOnlyList<PhoneFile>?>? commit = null, params string[] repos) =>
        new(Web, (repos.Length > 0 ? repos : [Web]).ToDictionary(r => r, r => Path.GetFileName(r)), t => PhoneText.Safe(t, null, Web), commit ?? (_ => null), _ => null, index.Find, (r, f) => $"f-{Path.GetFileName(r)}-{f.Replace('/', '_').Replace('.', '_')}", (_, _) => 10);

    private static GitThread Thread(params ChatTurn[] turns) => GitThread.New("main", T0) with { Id = "t1", Turns = turns };

    [Fact]
    public void An_answer_has_the_files_it_made_changed_and_named()
    {
        var t = Thread(new(ChatTurn.User, "do it", T0),
            new(ChatTurn.Claude, @"Made `logo.png` and changed `C:\work\shop_web\src\price.js:3`. See README.md and `.env.production`.", T0),
            new("change", "c1", T0, Plan: ["One", "", "main", "h1", "committed"]),
            new("change", "c2", T0, Plan: ["Two", "", "main", "h2", "undone"]));
        var source = Source(Index("logo.png", "src/price.js", "README.md", ".env.production", "src/gone.js", "src/late.js"), h => h == "h1"
            ? [new("g-1", "logo.png", 0, 0, "A"), new("g-2", "src/price.js", 5, 2), new("g-3", "src/gone.js", 0, 9, "D"), new("g-4", ".env.production", 1, 0, "A")] : [new("g-5", "src/late.js", 1, 1)]);
        var files = PhoneFileList.OfTurn(t, 1, source);
        Assert.Equal([("logo.png", "made"), ("src/price.js", "changed"), ("README.md", "named")], files.Select(f => (f.Path, f.How)));
        Assert.Equal((null, null, "g-1"), (files[0].Added, files[0].Removed, files[0].Diff));
        Assert.Equal((5, 2), (files[1].Added, files[1].Removed));

        var record = PhoneMap.Turns(t, source.Safe, source.Commit, _ => null, i => PhoneFileList.OfTurn(t, i, source))[1];
        var price = record.Data["files"]![1]!;
        var said = (string)price["says"]![0]!["text"]!;
        Assert.Equal(@"src\price.js:3", said);
        Assert.Contains(said, (string)record.Data["text"]!);
        Assert.Equal(3, (int)price["says"]![0]!["line"]!);
        Assert.Equal(("src", "code"), ((string)price["folder"]!, (string)price["kind"]!));
        Assert.DoesNotContain(@"C:\", record.ToText());
        Assert.DoesNotContain("env", record.Data["files"]!.ToJsonString());
    }

    [Fact]
    public void An_answer_that_changed_files_without_a_commit_has_them_too()
    {
        var t = Thread(new(ChatTurn.User, "do it", T0), new ChatTurn(ChatTurn.Claude, "Done.", T0) { Touched = ["src/price.js"] });
        Assert.Equal([("src/price.js", "changed")], PhoneFileList.OfTurn(t, 1, Source(Index("src/price.js"))).Select(f => (f.Path, f.How)));
    }

    [Fact]
    public void Two_files_are_never_given_the_same_words()
    {
        var index = new PhoneFileIndex([(Web, "shop_web", ["src/app.js"]), (Tools, "shop_tools", ["src/app.js"])]);
        // Both paths of this PC are "app.js" on the phone.
        var t = Thread(new ChatTurn(ChatTurn.Claude, @"`C:\work\shop_tools\src\app.js` and `shop_web/src/app.js`", T0), new("touched", "Changed", T0, Plan: [Tools + "|src/app.js"]));
        var files = PhoneFileList.OfTurn(t, 0, Source(index, null, Web, Tools));
        Assert.Equal(["shop_tools/src", "shop_web/src"], files.Select(f => f.Folder));
        Assert.Equal(["app.js", "shop_web/src/app.js"], files.SelectMany(f => f.Says).Select(s => s.Said));

        var same = PhoneFileList.Said("`a` `b`", "x x", _ => "x", p => (Web, p));
        Assert.Empty(same);
    }

    [Fact]
    public void A_threads_files_are_each_there_once_the_newest_first()
    {
        PhoneTurnFile F(string path, string how) => new("f-" + path.Replace('.', '_'), Web, path, "", how, 1, null, null, null, [new(path, path, null)]);
        var record = PhoneFileList.Thread("t1", [[F("a.js", "made"), F("n.js", "named")], [F("b.js", "changed"), F("a.js", "changed")]], T0);
        Assert.Equal([("b.js", "changed"), ("a.js", "made")], record.Data["files"]!.AsArray().Select(f => ((string)f!["name"]!, (string)f["how"]!)));
        Assert.DoesNotContain("says", record.ToText());
        Assert.False((bool)record.Data["more"]!);
    }

    [Theory]
    [InlineData("a.figcraft", "design"), InlineData("a.SVG", "picture"), InlineData("README.md", "markdown"), InlineData("Dockerfile", "code"), InlineData("x.zip", "other")]
    public void Each_file_has_a_kind(string path, string kind) => Assert.Equal(kind, PhoneFileList.KindOf(path));

    [Fact]
    public void A_long_file_is_the_whole_lines_around_the_one_asked_for()
    {
        var text = string.Join('\n', Enumerable.Range(1, 1000).Select(n => $"line {n} é"));
        Assert.Equal(new(text, 1, false), PhoneFileList.PieceOf(text, 5, 1_000_000));
        var piece = PhoneFileList.PieceOf(text, 600, 2000);
        var lines = piece.Text.Split('\n');
        Assert.True(piece.Cut);
        Assert.Equal($"line {piece.From} é", lines[0]);
        Assert.Contains("line 600 é", lines);
        Assert.InRange(Encoding.UTF8.GetByteCount(piece.Text), 1500, 2000);
        Assert.Equal(1, PhoneFileList.PieceOf(text, null, 2000).From);
        Assert.EndsWith("line 1000 é", PhoneFileList.PieceOf(text, 99_999, 2000).Text);
        Assert.InRange(PhoneFileList.PieceOf(new string('é', 5000), null, 2000).Text.Length, 1, 1000);
    }

    [Fact]
    public void Only_a_file_really_inside_the_project_is_opened()
    {
        var (repo, outside) = (Path.Combine(_dir, "repo"), Path.Combine(_dir, "repo-other"));
        Directory.CreateDirectory(Path.Combine(repo, "src"));
        Directory.CreateDirectory(Path.Combine(repo, ".git"));
        Directory.CreateDirectory(outside);
        File.WriteAllText(Path.Combine(repo, "src", "a.js"), "hello");
        File.WriteAllText(Path.Combine(repo, ".git", "config"), "x");
        File.WriteAllText(Path.Combine(repo, ".env"), "x");
        File.WriteAllText(Path.Combine(outside, "b.js"), "x");
        // A junction needs no rights, unlike a symbolic link.
        using (var p = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("cmd.exe", $"/c mklink /J \"{Path.Combine(repo, "away")}\" \"{outside}\" & mklink /J \"{Path.Combine(repo, "near")}\" \"{Path.Combine(repo, "src")}\"") { CreateNoWindow = true, RedirectStandardOutput = true })!) p.WaitForExit();
        Assert.True(File.Exists(Path.Combine(repo, "away", "b.js")));

        string? Says(string rel) { var (file, error) = PhoneFileAccess.Open(repo, rel); file?.Dispose(); return error; }
        Assert.Null(Says("src/a.js"));
        Assert.Null(Says("near/a.js"));
        foreach (var rel in (string[])["away/b.js", "../repo-other/b.js", "src/../../repo-other/b.js", Path.Combine(outside, "b.js"), ".git/config", "src/none.js", "src/a.js:x", "NUL"]) Assert.Equal(PhoneFileAccess.Gone, Says(rel));
        Assert.Equal(PhoneFileAccess.Secret, Says(".env"));
        Directory.Delete(Path.Combine(repo, "away"));
        Directory.Delete(Path.Combine(repo, "near"));
    }

    [Fact]
    public void Text_is_read_whatever_its_letters_and_what_isnt_text_is_not()
    {
        Assert.Equal("é", PhoneFileAccess.TextOf([0xEF, 0xBB, 0xBF, 0xC3, 0xA9]));
        Assert.Equal("é", PhoneFileAccess.TextOf([0xE9]));
        Assert.Equal("a", PhoneFileAccess.TextOf([0xFF, 0xFE, 0x61, 0]));
        Assert.Null(PhoneFileAccess.TextOf([1, 0, 2]));
    }

    [Fact]
    public void A_request_for_a_file_is_checked()
    {
        static (PhoneCommand?, string?) Open(string json) => PhoneCommands.Read("r1", "open", JsonNode.Parse(json)!.AsObject());
        Assert.Equal(new PhoneCommand.Open("file", "f-1/3", null, 12, 1_766_000_000_000), Open("""{"t":"file","k":"f-1/3","line":12,"have":1766000000000}""").Item1);
        Assert.Equal(new PhoneCommand.Open("files", "t1", null), Open("""{"t":"files","k":"t1"}""").Item1);
        foreach (var bad in (string[])["""{"t":"file","k":"src/a.js"}""", """{"t":"file","k":"../a"}""", """{"t":"file","k":"f-1/0"}""", """{"t":"file","k":"f-1/full"}""", """{"t":"file","k":"f-1","line":0}""", """{"t":"file","k":"f-1","line":"x"}"""])
            Assert.NotNull(Open(bad).Item2);
        Assert.Equal("f-1", ((PhoneCommand.AskSend)PhoneCommands.Read("r1", "ask.send", JsonNode.Parse("""{"threadId":"t1","text":"why","file":"f-1"}""")!.AsObject()).Command!).File);
    }

    [Fact]
    public void A_turn_too_big_for_an_item_loses_its_last_files_first_and_a_page_is_never_cut()
    {
        var files = Enumerable.Range(0, 100).Select(n => (JsonNode)PhoneRecord.Object(("ref", "f-" + n), ("name", new string('n', 200))));
        var fit = JsonNode.Parse(PhoneTrim.Fit(PhoneRecord.Of("turn", "t/1", ("text", "words"), ("files", files)), 5000)!)!["d"]!;
        Assert.Equal("words", (string)fit["text"]!);
        Assert.Equal("f-0", (string)fit["files"]![0]!["ref"]!);
        Assert.Null(PhoneTrim.Fit(PhoneRecord.Of("file", "f", ("data", new string('A', 5000))), 2000));
    }
}
