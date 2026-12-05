using Crew.Core.Issues;
using Crew.Core.Jira;
using Xunit;

namespace Crew.Core.Tests;

public class StatusSinceTests
{
    private static readonly DateTimeOffset Created = new(2026, 11, 1, 9, 0, 0, TimeSpan.Zero);

    private static ChangeHistory Move(int day, string from, string to, params ChangeItem[] more) =>
        new(day.ToString(), null, Created.AddDays(day), [new ChangeItem("status", null, from, null, to), .. more]);

    [Fact]
    public void Latest_move_into_the_status_wins()
    {
        var history = new[] { Move(1, "To Do", "In Progress"), Move(2, "In Progress", "In Review"), Move(4, "In Review", "In Progress") };
        var (since, from) = StatusSince.Of("In Progress", history, null, Created);
        Assert.Equal(Created.AddDays(4), since);
        Assert.Equal("In Review", from);
    }

    [Fact]
    public void Status_names_compare_without_case_and_other_fields_are_ignored()
    {
        var history = new[] { new ChangeHistory("1", null, Created.AddDays(1), [new ChangeItem("assignee", null, "A", null, "in progress")]), Move(2, "To Do", "In Progress") };
        var (since, from) = StatusSince.Of("in progress", history, null, Created);
        Assert.Equal(Created.AddDays(2), since);
        Assert.Equal("To Do", from);
    }

    [Fact]
    public void No_move_falls_back_to_the_category_change_then_creation()
    {
        var changed = Created.AddDays(3);
        Assert.Equal((changed, (string?)null), StatusSince.Of("To Do", [], changed, Created));
        Assert.Equal((Created, (string?)null), StatusSince.Of("To Do", [Move(1, "Backlog", "Selected")], null, Created));
    }
}
