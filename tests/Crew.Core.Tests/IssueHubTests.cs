using Crew.Core.Board;
using Crew.Core.Jira;

namespace Crew.Core.Tests;

/// <summary>One issue's change, applied to the board's copy and the issue view's copy alike: only the fields it sets.</summary>
public class IssueHubTests
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 6, 10, 0, 0, TimeSpan.Zero);
    private static readonly JiraUser Sara = new("acc-sara", "Sara");
    private static readonly JiraUser Omar = new("acc-omar", "Omar");

    private static JiraIssue Row() => new("PROJ-1", "Old title", "In Progress", Sara, "Medium", T0, T0, 0, 0,
        StatusCategory: "indeterminate", Type: "Task", EpicKey: "PROJ-9", EpicSummary: "Payments");

    private static IssueDetail Detail(IssueParent? parent) => new("PROJ-1", "Old title", "In Progress", "indeterminate", "Task",
        Sara, Omar, "Medium", T0, T0, T0, "text", [], 0, null, parent);

    [Fact]
    public void An_edit_changes_only_its_own_field_on_both_copies()
    {
        var renamed = new IssuePatch("PROJ-1") { Summary = "New title" };
        Assert.Equal(Row() with { Summary = "New title" }, renamed.ApplyTo(Row()));
        var detail = Detail(null);
        Assert.Equal(detail with { Summary = "New title" }, renamed.ApplyTo(detail));
    }

    [Fact]
    public void A_new_type_shows_on_both_copies_and_other_edits_keep_it()
    {
        var bug = new IssuePatch("PROJ-1") { Type = "Bug" };
        Assert.Equal(Row() with { Type = "Bug" }, bug.ApplyTo(Row()));
        Assert.Equal(Detail(null) with { Type = "Bug" }, bug.ApplyTo(Detail(null)));
        Assert.Equal("Bug", bug.Then(new IssuePatch("PROJ-1") { Priority = "High" }).Type);
        Assert.Equal("Task", new IssuePatch("PROJ-1") { Priority = "High" }.ApplyTo(Row()).Type);
        Assert.Equal(("Bug", "Bug"), (IssuePatch.Of(bug.ApplyTo(Row())).Type, IssuePatch.Of(bug.ApplyTo(Detail(null))).Type));
    }

    [Fact]
    public void The_due_date_is_set_and_cleared_and_left_alone_otherwise()
    {
        var due = new DateOnly(2026, 12, 11);
        Assert.Equal(due, IssuePatch.DueOn("PROJ-1", due).ApplyTo(Row()).Due);
        Assert.Equal(due, IssuePatch.DueOn("PROJ-1", due).ApplyTo(Detail(null)).Due);
        Assert.Null(IssuePatch.DueOn("PROJ-1", null).ApplyTo(Row() with { Due = due }).Due);
        Assert.Equal(due, new IssuePatch("PROJ-1") { Priority = "High" }.ApplyTo(Row() with { Due = due }).Due);
        Assert.Equal(due, IssuePatch.Of(Row() with { Due = due }).Due);
        Assert.Null(IssuePatch.DueOn("PROJ-1", due).Then(IssuePatch.DueOn("PROJ-1", null)).Due);
    }

    [Fact]
    public void Unassigning_is_a_change_and_leaving_out_the_assignee_is_not()
    {
        Assert.Null(IssuePatch.Assigned("PROJ-1", null).ApplyTo(Row()).Assignee);
        Assert.Equal(Sara, new IssuePatch("PROJ-1") { Priority = "High" }.ApplyTo(Row()).Assignee);
        Assert.Equal(Omar, IssuePatch.Assigned("PROJ-1", Omar).ApplyTo(Detail(null)).Assignee);
    }

    [Fact]
    public void A_status_brings_its_category_and_a_status_left_out_keeps_it()
    {
        var moved = new IssuePatch("PROJ-1") { Status = "Done", StatusCategory = "done", StatusChanged = T0.AddHours(1) };
        var row = moved.ApplyTo(Row());
        Assert.Equal(("Done", "done", (DateTimeOffset?)T0.AddHours(1)), (row.Status, row.StatusCategory, row.StatusCategoryChanged));
        Assert.Equal("indeterminate", new IssuePatch("PROJ-1") { StatusCategory = "done" }.ApplyTo(Row()).StatusCategory);
    }

    [Fact]
    public void The_epic_is_set_and_cleared_but_a_sub_tasks_parent_is_kept()
    {
        var set = IssuePatch.Epic("PROJ-1", "PROJ-7", "Search");
        Assert.Equal(("PROJ-7", "Search"), (set.ApplyTo(Row()).EpicKey, set.ApplyTo(Row()).EpicSummary));
        Assert.Equal(new IssueParent("PROJ-7", "Search", "Epic"), set.ApplyTo(Detail(null)).Parent);

        var cleared = IssuePatch.Epic("PROJ-1", null, null);
        Assert.Null(cleared.ApplyTo(Row()).EpicKey);
        Assert.Null(cleared.ApplyTo(Detail(new IssueParent("PROJ-9", "Payments", "Epic"))).Parent);
        var story = new IssueParent("PROJ-3", "A story", "Story");
        Assert.Equal(story, cleared.ApplyTo(Detail(story)).Parent); // the board's "no epic" doesn't drop a non-epic parent
    }

    [Fact]
    public void A_read_from_jira_carries_every_shared_field_across()
    {
        var fresh = Detail(new IssueParent("PROJ-7", "Search", "Epic")) with { Summary = "Renamed in Jira", Assignee = Omar, Status = "In Review", Priority = "High", Updated = T0.AddMinutes(5) };
        var row = IssuePatch.Of(fresh).ApplyTo(Row());
        Assert.Equal(("Renamed in Jira", "In Review", "acc-omar", "High", "PROJ-7", T0.AddMinutes(5)),
            (row.Summary, row.Status, row.Assignee?.AccountId, row.Priority, row.EpicKey, row.Updated));

        var back = IssuePatch.Of(row).ApplyTo(Detail(null));
        Assert.Equal(("Renamed in Jira", "In Review", "acc-omar", "PROJ-7"), (back.Summary, back.Status, back.Assignee?.AccountId, back.Parent?.Key));
    }

    [Fact]
    public void The_hub_hands_every_listener_the_patch_with_its_key_in_capitals()
    {
        var hub = new IssueHub();
        var seen = new List<IssuePatch>();
        hub.Changed += seen.Add;
        hub.Changed += seen.Add;
        hub.Publish(new IssuePatch(" proj-1 ") { Summary = "x" });
        Assert.Equal(2, seen.Count);
        Assert.All(seen, p => Assert.Equal("PROJ-1", p.Key));
    }
}
