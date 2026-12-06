using Crew.Core.Issues;
using Crew.Core.Jira;

namespace Crew.Core.Tests;

public class WorkflowTests
{
    private static Transition T(string to, string? cat = "indeterminate") => new("id-" + to, "Go " + to, to, cat);

    [Fact]
    public void Forward_puts_the_next_stage_first_and_skips_back_and_blocked()
    {
        var moves = new[] { T("To Do", "new"), T("Done", "done"), T("Blocked"), T("In Review"), T("QA") };
        Assert.Equal(new[] { "In Review", "QA", "Done" }, Workflow.Forward("In Progress", moves).Select(t => t.ToStatus));
    }

    [Fact]
    public void Every_picker_offers_every_move_forward_first_then_back_then_the_rest()
    {
        // In DEV QA: nothing ahead but QA; the board's ⏩ offered only "back to In Progress", the Status tile all of them.
        var moves = new[] { T("In DEV QA"), T("Cancelled", "done"), T("Paused"), T("In QA"), T("In Progress") };
        // In QA is the same stage as In DEV QA (QA), so not ahead: back to work first, then the rest in Jira's order.
        Assert.Equal(new[] { "In Progress", "Cancelled", "Paused", "In QA" }, Workflow.Moves("In DEV QA", moves).Select(t => t.ToStatus));
        Assert.Equal(new[] { "In Review", "QA", "Done", "To Do", "Blocked" },
            Workflow.Moves("In Progress", [T("To Do", "new"), T("Done", "done"), T("Blocked"), T("In Review"), T("QA"), T("QA")]).Select(t => t.ToStatus));
    }

    [Fact]
    public void Paused_is_never_the_next_step()
    {
        var moves = new[] { T("Paused"), T("In DEV QA"), T("In Progress"), T("Cancelled", "done") };
        Assert.Equal(new[] { "In DEV QA", "In Progress", "Paused", "Cancelled" }, Workflow.Moves("In Review", moves).Select(t => t.ToStatus));
    }

    [Fact]
    public void From_to_do_the_next_is_in_progress()
    {
        var moves = new[] { T("Done", "done"), T("In Progress"), T("Selected for Development", "new") };
        Assert.Equal("In Progress", Workflow.Forward("To Do", moves)[0].ToStatus);
    }

    [Fact]
    public void Back_from_review_is_in_progress()
    {
        var moves = new[] { T("To Do", "new"), T("Blocked"), T("In Progress"), T("Ready For QA"), T("Done", "done") };
        Assert.Equal("In Progress", Workflow.Back("In Review", moves)?.ToStatus);
    }

    [Fact]
    public void No_back_from_in_progress_to_do_or_done()
    {
        var moves = new[] { T("To Do", "new"), T("In Progress"), T("In Review") };
        Assert.Null(Workflow.Back("In Progress", moves));
        Assert.Null(Workflow.Back("To Do", moves));
        Assert.Null(Workflow.Back("Done", moves));
        Assert.Null(Workflow.Back("In Review", [T("Done", "done")]));
    }

    [Fact]
    public void Nothing_forward_from_done() =>
        Assert.Empty(Workflow.Forward("Done", [T("To Do", "new"), T("In Progress")]));
}
