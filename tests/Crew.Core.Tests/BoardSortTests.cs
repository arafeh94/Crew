using Crew.Core.Board;
using Crew.Core.Jira;
using Xunit;

namespace Crew.Core.Tests;

public class BoardSortTests
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 5, 9, 0, 0, TimeSpan.Zero);

    private static JiraIssue I(string key, string status, string? priority, int updatedHoursAgo, int inStatusHours, string? category = null) =>
        new(key, key, status, null, priority, T0.AddHours(-updatedHoursAgo), T0.AddHours(-inStatusHours), 0, 0, StatusCategory: category);

    private static readonly JiraIssue[] Issues =
    [
        I("P-9", "In Review", "Low", updatedHoursAgo: 5, inStatusHours: 50, "indeterminate"),
        I("P-12", "To Do", "Highest", updatedHoursAgo: 1, inStatusHours: 2, "new"),
        I("P-3", "In Progress", null, updatedHoursAgo: 3, inStatusHours: 200, "indeterminate"),
        I("P-10", "In Progress", "Medium", updatedHoursAgo: 2, inStatusHours: 10, "indeterminate"),
    ];

    private static string[] Keys(string? sort) => BoardSort.Apply(Issues, sort).Select(i => i.Key).ToArray();

    [Fact]
    public void Default_is_last_update_newest_first()
    {
        Assert.Equal(["P-12", "P-10", "P-3", "P-9"], Keys(null));
        Assert.Equal(Keys(null), Keys("nonsense"));
        Assert.Equal(BoardSort.Updated, BoardSort.Of(null));
    }

    [Fact]
    public void Priority_puts_the_most_urgent_first_and_none_last() =>
        Assert.Equal(["P-12", "P-10", "P-9", "P-3"], Keys(BoardSort.Priority));

    [Fact]
    public void Status_follows_the_workflow() =>
        Assert.Equal(["P-12", "P-10", "P-3", "P-9"], Keys(BoardSort.Status));

    [Fact]
    public void Time_in_status_puts_the_stuck_first() =>
        Assert.Equal(["P-3", "P-9", "P-10", "P-12"], Keys(BoardSort.InStatus));

    [Fact]
    public void Newest_compares_key_numbers_not_text() =>
        Assert.Equal(["P-12", "P-10", "P-9", "P-3"], Keys(BoardSort.Newest));
}
