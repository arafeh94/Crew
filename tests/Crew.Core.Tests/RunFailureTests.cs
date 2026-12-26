using Crew.Core.Git;
using Crew.Core.Runs;
using Xunit;

namespace Crew.Core.Tests;

public class RunFailureTests
{
    private const string Repo = @"C:\src\shop";

    private static readonly HashSet<string> Files =
        ["src/Cart.cs", "app/pricing.py", "web/cart.js", "tests/test_cart.py", "src/api/order.ts", "Shop/Order.cs"];

    private static bool Exists(string rel) => Files.Contains(rel);

    [Fact]
    public void Finds_the_repos_files_in_dotnet_python_and_node_traces()
    {
        const string output = """
            Unhandled exception. System.InvalidOperationException: empty cart
               at Shop.Cart.Total() in C:\src\shop\src\Cart.cs:line 42
               at System.Linq.Enumerable.Sum() in /_/src/libraries/System.Linq/src/Sum.cs:line 12
            Traceback (most recent call last):
              File "C:\src\shop\app\pricing.py", line 17, in price
              File "C:\Python312\Lib\site-packages\decimal.py", line 3, in x
            TypeError: bad
                at addItem (C:\src\shop\web\cart.js:88:13)
                at Module._compile (node:internal/modules/cjs/loader:1256:14)
                at C:\src\shop\node_modules\lib\index.js:5:1
            src/api/order.ts:7:3 - error TS2322: Type 'string' is not assignable
            Shop\Order.cs(30,5): error CS1002: ; expected
            """;
        var refs = RunFailure.Refs(output, Repo, Exists);
        Assert.Equal(
            [new StackRef("src/Cart.cs", 42), new StackRef("app/pricing.py", 17), new StackRef("web/cart.js", 88),
             new StackRef("src/api/order.ts", 7), new StackRef("Shop/Order.cs", 30)],
            refs);
    }

    [Fact]
    public void Each_file_once_at_its_first_line_and_only_files_that_are_there()
    {
        const string output = """
            tests/test_cart.py:12: AssertionError
            tests/test_cart.py:30: in helper
            tests/test_gone.py:4: AssertionError
            """;
        Assert.Equal([new StackRef("tests/test_cart.py", 12)], RunFailure.Refs(output, Repo, Exists));
    }

    [Fact]
    public void Names_the_tests_that_failed()
    {
        Assert.Equal(["Shop.Tests.CartTests.Empty_cart_costs_nothing", "Shop.Tests.CartTests.Adds"],
            RunFailure.FailedTests("""
                  Passed Shop.Tests.CartTests.Removes [3 ms]
                  Failed Shop.Tests.CartTests.Empty_cart_costs_nothing [12 ms]
                  Failed Shop.Tests.CartTests.Adds [1 ms]
                Failed!  - Failed:     2, Passed:     1
                """));
        Assert.Equal(["tests/test_cart.py::test_total", "tests/test_cart.py::test_tax"],
            RunFailure.FailedTests("FAILED tests/test_cart.py::test_total - AssertionError: 3 != 4\nFAILED tests/test_cart.py::test_tax\n"));
        Assert.Equal(["adds an item"], RunFailure.FailedTests("ok 1 - removes\nnot ok 2 - adds an item\n"));
        Assert.Equal(["adds an item"], RunFailure.FailedTests("✔ removes (0.4ms)\n✖ adds an item (1.2ms)\n✖ failing tests:\n✖ adds an item (1.2ms)\n"));
        Assert.Equal(["Cart › adds"], RunFailure.FailedTests("  ● Cart › adds\n"));
        Assert.Empty(RunFailure.FailedTests("Build FAILED.\nerror CS1002"));
    }

    [Fact]
    public void Tail_keeps_the_end_from_a_whole_line()
    {
        var output = string.Join("\r\n", Enumerable.Range(1, 100).Select(i => $"line {i}"));
        var tail = RunFailure.Tail(output, 30);
        Assert.True(tail.Length <= 30);
        Assert.StartsWith("line", tail);
        Assert.EndsWith("line 100", tail);
        Assert.Equal("short", RunFailure.Tail("short\r\n"));
    }

    [Fact]
    public void The_request_says_what_ran_what_failed_and_where()
    {
        var all = RunFailure.Request("Tests · shop", "dotnet test", 1, "boom", [new StackRef("src/Cart.cs", 42)], ["A", "B"]);
        Assert.StartsWith("2 tests fail. Fix them.", all);
        Assert.Contains("Ran: Tests · shop (dotnet test), exit code 1.", all);
        Assert.Contains("Failed: A, B", all);
        Assert.Contains("Files its output names: src/Cart.cs:42", all);
        Assert.EndsWith("```\nboom\n```".Replace("\n", Environment.NewLine), all);
        var one = RunFailure.Request("Tests · shop", "dotnet test", 1, "boom", [], ["A", "B"], test: "B");
        Assert.StartsWith("The test B fails. Fix it.", one);
        Assert.DoesNotContain("Failed: A", one);
        Assert.StartsWith("main.py failed. Fix it.", RunFailure.Request("main.py", "python main.py", 2, "x", [], []));
    }

    [Fact]
    public void A_selection_and_a_commit_go_as_a_chip_and_their_text()
    {
        var sel = AskFrom.Selection(@"src\Cart.cs", 18, 12, "return 0;", "csharp");
        Assert.Equal("Cart.cs:12–18", sel.Label);
        Assert.StartsWith("Selected in src\\Cart.cs, lines 12–18 (csharp). \"This\" means it:\n```\nreturn 0;\n```", sel.Text);
        Assert.Equal("Cart.cs:5", AskFrom.Selection("src/Cart.cs", 5, 5, "x", "plaintext").Label);
        Assert.Contains("(cut: the selection is longer)", AskFrom.Selection("a.txt", 1, 2, new string('x', AskFrom.MostSelection + 1), null).Text);

        var c = new LogCommit("6f13b17aa", [], "Dana", new DateTimeOffset(2026, 12, 1, 9, 0, 0, TimeSpan.Zero), "SHOP-12: tax on empty carts");
        var why = AskFrom.Commit(c, "SHOP-12: tax on empty carts\n\nThe tax was charged twice.", "src/Cart.cs", 42);
        Assert.Equal("6f13b17", why.Label);
        Assert.Contains("It last changed src/Cart.cs line 42. Its Jira issue: SHOP-12.", why.Text);
        Assert.Contains("The tax was charged twice.", why.Text);
        Assert.Equal("Why was Cart.cs line 42 changed in 6f13b17?", AskFrom.WhyQuestion(c, "src/Cart.cs", 42));
        Assert.Equal("Why this change (6f13b17)?", AskFrom.WhyQuestion(c));
        Assert.Equal("Q\n\n" + why.Text, AskFrom.With("Q", why));
        Assert.Equal("Q", AskFrom.With("Q", null));
    }

    [Theory]
    [InlineData("> vite --port 5174\n\nError: Port 5174 is in use\nExited\n\n[exited with code 1]\n", "Error: Port 5174 is in use")]
    [InlineData("one\ntwo\n", "two")]
    [InlineData("", "")]
    public void The_reason_is_the_last_line_naming_an_error(string output, string reason) => Assert.Equal(reason, RunFailure.Reason(output));
}
