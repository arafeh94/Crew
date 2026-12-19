using Crew.Core.Updates;

namespace Crew.Core.Tests;

public sealed class LayoutRecoveryTests : IDisposable
{
    private static readonly DateTimeOffset Now = new(2026, 12, 19, 6, 16, 0, TimeSpan.Zero);
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "crew-layout-" + Guid.NewGuid().ToString("N"));

    public LayoutRecoveryTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch (IOException) { }
    }

    [Fact]
    public void Decide_Restarts_WhenNothingRunsAndItNeverRestartedForThis() =>
        Assert.Equal(LayoutRecovery.Step.Restart, LayoutRecovery.Decide(0, null, Now));

    [Fact]
    public void Decide_Asks_WhileTerminalsRun_SinceARestartEndsThem() =>
        Assert.Equal(LayoutRecovery.Step.Ask, LayoutRecovery.Decide(1, null, Now));

    [Fact]
    public void Decide_Asks_RightAfterARestartForThis_SoACycleAtStartCantLoop() =>
        Assert.Equal(LayoutRecovery.Step.Ask, LayoutRecovery.Decide(0, Now.AddMinutes(-2), Now));

    [Fact]
    public void Decide_Restarts_OnceTheGapHasPassed() =>
        Assert.Equal(LayoutRecovery.Step.Restart, LayoutRecovery.Decide(0, Now - LayoutRecovery.Gap, Now));

    [Fact]
    public void Decide_Restarts_WhenTheLastRestartIsInTheFuture_TheClockMovedBack() =>
        Assert.Equal(LayoutRecovery.Step.Restart, LayoutRecovery.Decide(0, Now.AddHours(3), Now));

    [Fact]
    public void LayoutCycle_IsWinUisHResult() => Assert.Equal(unchecked((int)0x802B0014), LayoutRecovery.LayoutCycle);

    [Fact]
    public void Restarting_IsRemembered_AndItsNoticeIsTakenOnce()
    {
        var r = new LayoutRecovery(_dir);
        Assert.Null(r.LastRestart);
        Assert.False(r.TakeNotice());

        r.Restarting(Now);

        var again = new LayoutRecovery(_dir); // the new Crew
        Assert.Equal(Now, again.LastRestart);
        Assert.True(again.TakeNotice());
        Assert.False(again.TakeNotice());
        Assert.Equal(Now, again.LastRestart); // still known, for the gap
    }

    [Fact]
    public void LastRestart_IsNull_WhenTheNoteIsUnreadable()
    {
        File.WriteAllText(Path.Combine(_dir, "layout-restart.txt"), "not a date\n");
        var r = new LayoutRecovery(_dir);
        Assert.Null(r.LastRestart);
        Assert.False(r.TakeNotice());
    }
}
