using Crew.Core.Git;
using Xunit;

namespace Crew.Core.Tests;

public class LocalResolveTests
{
    // Its lines end in \n whatever git checked this file out with (GitHub's Windows machines: \r\n).
    private static readonly string Marked = """
        using X;
        <<<<<<< HEAD
        var tax = 0.2m;
        ||||||| base
        var tax = 0.1m;
        =======
        var tax = Rates.Tax;
        >>>>>>> dev
        int Total() => 0;
        <<<<<<< HEAD
        // mine
        =======
        // theirs
        >>>>>>> dev
        end

        """.ReplaceLineEndings("\n");

    [Fact]
    public void Reads_each_conflict_with_its_ancestor_and_the_lines_between()
    {
        var f = LocalResolve.Parse(Marked);
        Assert.Equal(2, f.Parts.Count);
        Assert.Equal(["var tax = 0.2m;"], f.Parts[0].Ours);
        Assert.Equal(["var tax = 0.1m;"], f.Parts[0].Base!);
        Assert.Equal(["var tax = Rates.Tax;"], f.Parts[0].Theirs);
        Assert.Null(f.Parts[1].Base);
        Assert.Equal([["using X;"], ["int Total() => 0;"], ["end", ""]], f.Context);
        Assert.False(f.Crlf);
        Assert.True(LocalResolve.Parse(Marked.Replace("\n", "\r\n")).Crlf);
    }

    [Fact]
    public void Finds_claudes_resolution_of_each_conflict_between_the_unchanged_lines()
    {
        var f = LocalResolve.Parse(Marked);
        var resolved = "using X;\nvar tax = Rates.Tax; // 0.2 here\nint Total() => 0;\n// mine\n// theirs\nend\n";
        Assert.Equal(["var tax = Rates.Tax; // 0.2 here", "// mine\n// theirs"], LocalResolve.ClaudeParts(f, resolved));
        // A conflict resolved to nothing.
        Assert.Equal(["var tax = 1;", ""], LocalResolve.ClaudeParts(f, "using X;\nvar tax = 1;\nint Total() => 0;\nend\n"));
        // Claude changed a line outside the conflicts: none can be placed.
        Assert.All(LocalResolve.ClaudeParts(f, "using Y;\nvar tax = 1;\nint Total() => 0;\nend\n"), Assert.Null);
    }

    [Fact]
    public void Puts_the_file_back_together_from_each_decision_in_its_line_ends()
    {
        var f = LocalResolve.Parse(Marked.Replace("\n", "\r\n"));
        var text = LocalResolve.Compose(f, [LocalResolve.Side(f.Parts[0].Theirs), ""]);
        Assert.Equal("using X;\r\nvar tax = Rates.Tax;\r\nint Total() => 0;\r\nend\r\n", text);
        Assert.Equal("using X;\r\na\r\nb\r\nint Total() => 0;\r\n// mine\r\nend\r\n", LocalResolve.Compose(f, ["a\nb\n", "// mine"]));
        Assert.Throws<ArgumentException>(() => LocalResolve.Compose(f, ["x"]));
    }

    [Fact]
    public void Reads_claudes_reasons_and_asks_for_them()
    {
        var whys = LocalResolve.Whys("Done.\n- `src/Cart.cs` #1: kept dev's rate, it replaced the constant\nsrc\\Cart.cs #2 — both comments\n");
        Assert.Equal("kept dev's rate, it replaced the constant", whys[("src/Cart.cs", 1)]);
        Assert.Equal("both comments", whys[("src/Cart.cs", 2)]);
        var op = new ResolveOp(ResolveOp.Merge, "ship", "dev", "Merging dev into ship");
        Assert.Equal(["merge", "--no-edit", "--no-ff", "dev"], op.Args);
        Assert.Equal(["cherry-pick", "abc"], (op with { Kind = ResolveOp.CherryPick, Ref = "abc" }).Args);
        Assert.Equal(["revert", "--no-edit", "-m", "1", "abc"], (op with { Kind = ResolveOp.Revert, Ref = "abc", OfMerge = true }).Args);
        Assert.Equal("dev", op.Incoming);
        Assert.Equal("abcdef1", (op with { Kind = ResolveOp.CherryPick, Ref = "abcdef1234" }).Incoming);
        var prompt = LocalResolve.Prompt(op, ["src/Cart.cs"]);
        Assert.StartsWith("Merging dev into ship conflicts in 1 file: src/Cart.cs.", prompt);
        Assert.EndsWith("<path> #<n>: <why, in a few words>", prompt);
    }
}
