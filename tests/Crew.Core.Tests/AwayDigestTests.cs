using Crew.Core.Changes;

namespace Crew.Core.Tests;

public class AwayDigestTests
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 4, 3, 0, 0, TimeSpan.Zero);
    private static readonly TimeSpan Away = TimeSpan.FromMinutes(30);

    [Fact]
    public void AtThePc_ShowsAsUsual()
    {
        var d = new AwayDigest();
        Assert.Null(d.Add("Sara started PROJ-1", 1, TimeSpan.FromMinutes(2), T0));
    }

    [Fact]
    public void Away_AddsUpIntoOne()
    {
        var d = new AwayDigest();
        d.Add("Sara started PROJ-1", 1, Away, T0);
        d.Add("7 team updates", 7, Away + TimeSpan.FromMinutes(15), T0.AddMinutes(15));
        var (title, body) = d.Add("Fred replied on PROJ-2", 1, Away + TimeSpan.FromMinutes(30), T0.AddMinutes(30))!.Value;
        Assert.Equal("9 notifications while you were away", title);
        Assert.Equal("Fred replied on PROJ-2\n7 team updates\nSara started PROJ-1", body);
    }

    [Fact]
    public void Body_KeepsTheNewestThree()
    {
        var d = new AwayDigest();
        (string Title, string Body)? last = null;
        for (var i = 1; i <= 5; i++) last = d.Add($"n{i}", 1, Away + TimeSpan.FromMinutes(i), T0.AddMinutes(i));
        Assert.Equal("5 notifications while you were away", last!.Value.Title);
        Assert.Equal("n5\nn4\nn3", last.Value.Body);
    }

    [Fact]
    public void One_IsSingular()
    {
        var d = new AwayDigest();
        Assert.Equal("1 notification while you were away", d.Add("x", 1, Away, T0)!.Value.Title);
    }

    [Fact]
    public void BackAtThePc_StartsAgain()
    {
        var d = new AwayDigest();
        d.Add("a", 1, Away, T0);
        Assert.Null(d.Add("b", 1, TimeSpan.FromSeconds(10), T0.AddHours(1)));      // back: shown on its own
        var next = d.Add("c", 1, Away, T0.AddHours(3));                              // away again: a new count
        Assert.Equal("1 notification while you were away", next!.Value.Title);
    }

    [Fact]
    public void NewAwayPeriod_WithoutANotificationBetween_StartsAgain()
    {
        var d = new AwayDigest();
        d.Add("a", 1, Away, T0);                                                     // away since 02:30
        var next = d.Add("b", 1, Away, T0.AddHours(5));                              // away since 07:30: you came and went
        Assert.Equal("1 notification while you were away", next!.Value.Title);
        Assert.Equal("b", next.Value.Body);
    }
}
