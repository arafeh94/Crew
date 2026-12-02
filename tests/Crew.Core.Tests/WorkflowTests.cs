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
