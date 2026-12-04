using Crew.Core.Issues;
using Crew.Core.Jira;

namespace Crew.Core.Tests;

public class WorkflowQaTests
{
    private static Transition T(string to, string? cat = null) => new("id-" + to, "To " + to, to, cat);

    [Fact]
    public void After_a_merge_the_task_moves_to_its_QA_status()
    {
        var moves = new[] { T("In Progress"), T("Done", "done"), T("Ready For QA") };
        Assert.Equal("Ready For QA", Workflow.ToQa("In Review", moves)!.ToStatus);
        Assert.Equal("QA", Workflow.ToQa("In Progress", [T("Testing"), T("QA")])!.ToStatus); // a QA status before Testing
    }

    [Fact]
    public void No_move_when_in_QA_or_later_or_none_offered()
    {
        Assert.Null(Workflow.ToQa("Ready For QA", [T("QA")]));
        Assert.Null(Workflow.ToQa("Done", [T("Ready For QA")]));
        Assert.Null(Workflow.ToQa("In Review", [T("Done", "done"), T("Quality gate")])); // "qa" inside a word isn't QA
    }
}
